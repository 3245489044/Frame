using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CallCenter.Cost.Costing;
using CallCenter.Cost.Pricing;
using CallCenter.Cost.Usage;
using CallCenter.LlmGate.Api;
using CallCenter.LlmGate.Control;
using CallCenter.LlmGate.Costing;
using CallCenter.LlmGate.Ledger;
using CallCenter.LlmGate.Model;
using CallCenter.LlmGate.Ports;
using CallCenter.LlmGate.Rules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plate.HttpMethod.Guard;
using Plate.HttpMethod.Transport;

namespace CallCenter.LlmGate.Hosting;

/// <summary>
/// LlmGate 代理宿主：Kestrel + 控制/读模型 API + OpenAI 兼容 wire 透传（含 SSE）。
/// 判据只读结构事实（指纹/计数/token/金额/hop），不读执行者叙述。
/// </summary>
public sealed class LlmGateProxyHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly GateCore _core;
    private readonly HttpClient _http;
    private readonly IPriceTable _prices;
    private readonly RecursionHopGuard _hopGuard;
    private readonly Action<string>? _log;
    private readonly TimeProvider _time = TimeProvider.System;
    private FileSystemWatcher? _configWatcher;
    private Timer? _reloadDebounce;

    private LlmGateProxyHost(
        WebApplication app, GateCore core, IPriceTable prices, Action<string>? log)
    {
        _app = app;
        _core = core;
        _prices = prices;
        _hopGuard = new RecursionHopGuard(core.Options.MaxHop);
        // 代理需自行解压上游响应后再转发与解析：否则客户端 Accept-Encoding 触发 gzip 时，
        // token/cost 解析会得到压缩字节（历史缺陷：账本 tokenIn/tokenOut/costAmount=null）。
        _http = HttpTransportFactory.Create(new HttpTransportOptions
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        });
        _log = log;
    }

    public GateCore Core => _core;
    public string ListenUrl => _core.Listen;
    public string Upstream => _core.Upstream;

    public static async Task<LlmGateProxyHost> StartAsync(
        GateOptions options, string? pricingPath, Action<string>? log, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var prices = GatePricingLoader.Load(pricingPath ?? GateDataPaths.DefaultPricingPath(), log);
        var core = new GateCore(options, prices);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = "CallCenter.LlmGate",
            Args = Array.Empty<string>(),
        });
        builder.WebHost.UseUrls(options.Listen);
        builder.Logging.ClearProviders();

        var app = builder.Build();
        var host = new LlmGateProxyHost(app, core, prices, log);
        host.Map(app);

        await app.StartAsync(ct).ConfigureAwait(false);
        LlmGatePorts.Bind(core, core);
        host.StartConfigWatch();
        log?.Invoke($"[llm-gate] listen={options.Listen} upstream={options.Upstream} mode={options.Mode}"
            + $" auth={(string.IsNullOrWhiteSpace(options.UpstreamApiKey) ? "none" : "configured")}"
            + $" useTokens={options.UseTokens} useCostUsd={options.UseCostUsd:0.######} useKeyRequired={(options.UseKeyRequired ? "true" : "false")}"
            + (options.DailyTokens > 0 || options.DailyCostUsd > 0 ? " daily quota deprecated and ignored for enforcement" : string.Empty)
            + $" config={options.ConfigPath ?? "(默认)"} dataRoot={options.DataRoot ?? "(默认)"}");
        return host;
    }

    public Task WaitForShutdownAsync(CancellationToken ct) => _app.WaitForShutdownAsync(ct);

    public async ValueTask DisposeAsync()
    {
        _configWatcher?.Dispose();
        _configWatcher = null;
        _reloadDebounce?.Dispose();
        _reloadDebounce = null;
        _core.Pending.Clear();
        try
        {
            await _app.StopAsync().ConfigureAwait(false);
        }
        catch
        {
            // 停止阶段异常不掩盖主流程；进程退出即回收。
        }

        await _app.DisposeAsync().ConfigureAwait(false);
    }
    // ================= 路由 =================

    private void Map(WebApplication app)
    {
        app.MapGet("/api/gate/status", (HttpContext _) =>
            Results.Text(_core.Status(), "text/plain; charset=utf-8"));

        app.MapGet("/api/gate/stats", (HttpContext _) =>
            Results.Json(_core.SnapshotStats(), GateJson.Options));

        app.MapGet("/api/gate/quota", (HttpContext ctx) =>
        {
            var taskHeader = ReadHeader(ctx, "X-Llm-Task");
            var agentTaskHeader = ReadHeader(ctx, "X-Agent-Task-Key");
            var legacyRunHeader = ReadHeader(ctx, "X-Llm-Run");
            var agentRunHeader = ReadHeader(ctx, "X-Agent-Run-Id");
            var sessionHeader = ReadHeader(ctx, "X-Llm-Session") ?? ReadHeader(ctx, "X-Agent-Session-Id");
            var taskKey = taskHeader
                ?? agentTaskHeader
                ?? ctx.Request.Query["taskKey"].FirstOrDefault();
            var runId = legacyRunHeader
                ?? agentRunHeader
                ?? ctx.Request.Query["runId"].FirstOrDefault();
            var sessionId = sessionHeader
                ?? ctx.Request.Query["sessionId"].FirstOrDefault();
            var identitySource = !string.IsNullOrWhiteSpace(taskHeader) ? "taskKey"
                : !string.IsNullOrWhiteSpace(agentTaskHeader) ? "header"
                : !string.IsNullOrWhiteSpace(runId) ? "runId"
                : !string.IsNullOrWhiteSpace(sessionId) ? "sessionId"
                : null;
            return Results.Json(_core.SnapshotQuota(taskKey, sessionId, identitySource, runId), GateJson.Options);
        });

        app.MapGet("/api/gate/calls", (HttpContext ctx) =>
        {
            var filter = ctx.Request.Query["filter"].FirstOrDefault();
            var take = int.TryParse(ctx.Request.Query["take"].FirstOrDefault(), out var n) ? n : 200;
            return Results.Json(_core.SnapshotCalls(filter, take), GateJson.Options);
        });

        app.MapGet("/api/gate/pending", (HttpContext _) =>
            Results.Json(_core.SnapshotPending(), GateJson.Options));

        app.MapGet("/api/gate/detail", (HttpContext ctx) =>
        {
            var callId = ctx.Request.Query["callId"].FirstOrDefault();
            var span = _core.Find(callId ?? string.Empty);
            return span is null ? Results.NotFound() : Results.Json(span, GateJson.Options);
        });

        app.MapPost("/api/gate/approve", async (HttpContext ctx) =>
        {
            var request = await ReadJsonAsync<CallIdRequest>(ctx).ConfigureAwait(false);
            _core.TryApprove(request?.CallId ?? string.Empty, out var message);
            return Results.Text(message, "text/plain; charset=utf-8");
        });

        app.MapPost("/api/gate/deny", async (HttpContext ctx) =>
        {
            var request = await ReadJsonAsync<DenyRequest>(ctx).ConfigureAwait(false);
            _core.TryDeny(request?.CallId ?? string.Empty, request?.Reason, out var message);
            return Results.Text(message, "text/plain; charset=utf-8");
        });

        app.MapPost("/api/gate/halt", async (HttpContext ctx) =>
        {
            var request = await ReadJsonAsync<HaltRequest>(ctx).ConfigureAwait(false);
            return Results.Text(_core.Halt(request?.Reason), "text/plain; charset=utf-8");
        });

        app.MapPost("/api/gate/resume", (HttpContext _) =>
            Results.Text(_core.Resume(), "text/plain; charset=utf-8"));

        app.MapPost("/api/gate/mode", async (HttpContext ctx) =>
        {
            var request = await ReadJsonAsync<ModeRequest>(ctx).ConfigureAwait(false);
            return Results.Text(_core.SetMode(request?.Mode ?? string.Empty), "text/plain; charset=utf-8");
        });

        // 配置面（上游/key/provider）：读无 key 值；写在非回环监听下拒绝（避免暴露写密钥能力）。
        app.MapGet("/api/gate/config", (HttpContext _) =>
            Results.Json(_core.GetConfig(), GateJson.Options));

        app.MapPost("/api/gate/config", async (HttpContext ctx) =>
        {
            if (!IsLoopbackListen(_core.Listen))
            {
                return Results.Text("已拒绝：控制端点仅允许回环监听（listen 非回环时禁止写密钥）",
                    "text/plain; charset=utf-8");
            }

            var request = await ReadJsonAsync<ConfigRequest>(ctx).ConfigureAwait(false);
            var update = new GateConfigUpdate(
                request?.Upstream,
                request?.ApiKey,
                request?.ClearApiKey ?? false,
                request?.UpstreamProvider);
            return Results.Text(_core.SetConfig(update), "text/plain; charset=utf-8");
        });

        // ---- 多 API 管理面 ----
        app.MapGet("/api/gate/apis", (HttpContext _) =>
            Results.Json(_core.ApiRegistry.ListApiViews(), GateJson.Options));

        app.MapGet("/api/gate/apis/{apiId}", (HttpContext ctx) =>
        {
            var view = _core.ApiRegistry.GetApiView((string)ctx.Request.RouteValues["apiId"]!);
            return view is null ? Results.NotFound() : Results.Json(view, GateJson.Options);
        });

        app.MapGet("/api/gate/apis/{apiId}/stats", (HttpContext ctx) =>
        {
            var apiId = (string)ctx.Request.RouteValues["apiId"]!;
            if (_core.ApiRegistry.GetApiView(apiId) is null) return Results.NotFound();
            return Results.Json(_core.SnapshotApiStats(apiId), GateJson.Options);
        });

        app.MapPost("/api/gate/apis", async (HttpContext ctx) =>
        {
            if (!IsLoopbackListen(_core.Listen))
                return Results.Text("已拒绝：控制端点仅允许回环监听", "text/plain; charset=utf-8");
            var cfg = await ReadJsonAsync<LlmApiConfig>(ctx).ConfigureAwait(false);
            if (cfg is null) return Results.Text("已拒绝：请求体不是有效 API 配置", "text/plain; charset=utf-8");
            return Results.Text(_core.ApiRegistry.UpsertApi(cfg), "text/plain; charset=utf-8");
        });

        app.MapPut("/api/gate/apis/{apiId}", async (HttpContext ctx) =>
        {
            if (!IsLoopbackListen(_core.Listen))
                return Results.Text("已拒绝：控制端点仅允许回环监听", "text/plain; charset=utf-8");
            var cfg = await ReadJsonAsync<LlmApiConfig>(ctx).ConfigureAwait(false);
            if (cfg is null) return Results.Text("已拒绝：请求体不是有效 API 配置", "text/plain; charset=utf-8");
            cfg.ApiId = (string)ctx.Request.RouteValues["apiId"]!;
            return Results.Text(_core.ApiRegistry.UpsertApi(cfg), "text/plain; charset=utf-8");
        });

        app.MapPost("/api/gate/apis/{apiId}/{action}", async (HttpContext ctx) =>
        {
            if (!IsLoopbackListen(_core.Listen))
                return Results.Text("已拒绝：控制端点仅允许回环监听", "text/plain; charset=utf-8");
            var apiId = (string)ctx.Request.RouteValues["apiId"]!;
            var action = ((string)ctx.Request.RouteValues["action"]!).ToLowerInvariant();
            switch (action)
            {
                case "enable":
                    return Results.Text(_core.ApiRegistry.SetState(apiId, "enabled"), "text/plain; charset=utf-8");
                case "disable":
                    return Results.Text(_core.ApiRegistry.SetState(apiId, "disabled"), "text/plain; charset=utf-8");
                case "drain":
                    return Results.Text(_core.ApiRegistry.SetState(apiId, "draining"), "text/plain; charset=utf-8");
                case "rotate-key":
                {
                    var req = await ReadJsonAsync<RotateKeyRequest>(ctx).ConfigureAwait(false);
                    return Results.Text(_core.ApiRegistry.RotateKey(apiId, req?.ApiKey), "text/plain; charset=utf-8");
                }
                case "test":
                    return Results.Json(await TestApiAsync(apiId, ctx.RequestAborted).ConfigureAwait(false), GateJson.Options);
                default:
                    return Results.Text($"未知操作：{action}", "text/plain; charset=utf-8");
            }
        });

        app.MapGet("/api/gate/routes", (HttpContext _) =>
            Results.Json(_core.ApiRegistry.Snapshot.Routing, GateJson.Options));

        app.MapPost("/api/gate/routes", async (HttpContext ctx) =>
        {
            if (!IsLoopbackListen(_core.Listen))
                return Results.Text("已拒绝：控制端点仅允许回环监听", "text/plain; charset=utf-8");
            var req = await ReadJsonAsync<RoutesUpdateRequest>(ctx).ConfigureAwait(false);
            if (req is null) return Results.Text("已拒绝：请求体不是有效路由配置", "text/plain; charset=utf-8");
            return Results.Text(_core.ApiRegistry.UpdateRouting(
                req.DefaultRoute, req.Routes, req.CallKindDefaults, req.AllowExplicitApiHeader),
                "text/plain; charset=utf-8");
        });

        // OpenAI 兼容 wire（含任意路径）：低优先级 catch-all。
        app.Map("/{**path}", (HttpContext ctx) => HandleProxyAsync(ctx));
    }

    // ================= 配置热重载 =================

    /// <summary>
    /// 配置文件监听：可写覆盖层被任何一方写入（窗口离线保存 / 手工编辑 / 其它工具）⇒ 去抖后整份重载。
    /// 只重载运行时面（upstream/key/provider）；listen/阈值/upstreamTimeoutSec/定价表仍是启动快照。
    /// </summary>
    private void StartConfigWatch()
    {
        var path = GateDataPaths.ResolveWritableConfigPath(_core.Options.DataRoot);
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(Path.GetFileName(path)))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(dir);
            var watcher = new FileSystemWatcher(dir, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            watcher.Changed += OnConfigFileChanged;
            watcher.Created += OnConfigFileChanged;
            watcher.Renamed += OnConfigFileChanged;
            watcher.EnableRaisingEvents = true;

            _reloadDebounce = new Timer(_ => ReloadConfigFile(), state: null,
                Timeout.Infinite, Timeout.Infinite);
            _configWatcher = watcher;
            _log?.Invoke($"[llm-gate] config-watch={path}");
        }
        catch (Exception ex)
        {
            // 监听不可用不阻断代理：写入仍落盘，下次启动生效；原因可见化，不静默吞。
            _log?.Invoke($"[llm-gate] config-watch 不可用：{ex.Message}");
        }
    }

    /// <summary>写入抖动合并（编辑器/原子替换会连发多次事件）。</summary>
    private void OnConfigFileChanged(object sender, FileSystemEventArgs e)
        => _reloadDebounce?.Change(dueTime: 200, period: Timeout.Infinite);

    private void ReloadConfigFile()
    {
        var path = GateDataPaths.ResolveWritableConfigPath(_core.Options.DataRoot);
        try
        {
            var file = GateConfigFile.Load(path);
            foreach (var warning in file.Warnings)
            {
                _log?.Invoke($"[llm-gate] {warning}");
            }

            _core.ReloadConfig(file);
            var current = _core.Options;
            _log?.Invoke($"[llm-gate] config-reloaded upstream={_core.Upstream} auth={_core.AuthState.Wire()}"
                + $" useTokens={current.UseTokens} useCostUsd={current.UseCostUsd:0.######} useKeyRequired={(current.UseKeyRequired ? "true" : "false")}");
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[llm-gate] config-reload 失败：{ex.Message}");
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContext ctx)
    {
        try
        {
            return await ctx.Request.ReadFromJsonAsync<T>().ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public sealed record CallIdRequest(string? CallId);
    public sealed record DenyRequest(string? CallId, string? Reason);
    public sealed record HaltRequest(string? Reason);
    public sealed record ModeRequest(string? Mode);
    public sealed record ConfigRequest(string? Upstream, string? ApiKey, bool? ClearApiKey, string? UpstreamProvider);
    public sealed record RotateKeyRequest(string? ApiKey);
    public sealed record RoutesUpdateRequest(
        string? DefaultRoute,
        Dictionary<string, List<LlmRouteCandidate>>? Routes,
        Dictionary<string, string>? CallKindDefaults,
        bool? AllowExplicitApiHeader);

    private static bool IsLoopbackListen(string listen)
    {
        if (!Uri.TryCreate(listen, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return System.Net.IPAddress.TryParse(uri.Host, out var ip) && System.Net.IPAddress.IsLoopback(ip);
    }
    // ================= 代理主流程 =================

    private async Task HandleProxyAsync(HttpContext ctx)
    {
        var started = _time.GetUtcNow();
        var callId = _core.NextCallId();
        var initialCapture = await CaptureAsync(ctx, callId, ctx.RequestAborted).ConfigureAwait(false);

        var routeAlias = ReadHeader(ctx, "X-Llm-Route") ?? ReadHeader(ctx, "X-Agent-Route");
        var explicitApi = ReadHeader(ctx, "X-Llm-Api") ?? ReadHeader(ctx, "X-Agent-Api");
        var callKind = ReadHeader(ctx, "X-Agent-Call-Kind") ?? ReadHeader(ctx, "X-Llm-Call-Kind");
        var resolution = _core.ApiRegistry.Resolve(routeAlias, callKind, explicitApi, initialCapture.Model);
        if (!resolution.Ok)
        {
            var denied = GateRuleResult.Deny(RuleIds.Route, ReasonCodes.RouteUnresolved,
                resolution.ErrorMessage ?? resolution.ErrorCode ?? "route_unresolved");
            await WriteDeniedAsync(ctx, initialCapture with
            {
                LogicalRoute = resolution.LogicalRoute,
                RouteSource = resolution.RouteSource,
            }, denied, DecidedBy.Rule, started, ctx.RequestAborted).ConfigureAwait(false);
            return;
        }

        var candidates = resolution.Targets;
        for (var i = 0; i < candidates.Count; i++)
        {
            var target = candidates[i];
            var attemptCallId = i == 0 ? callId : _core.NextCallId();
            var capture = initialCapture with
            {
                CallId = attemptCallId,
                ApiId = target.Api.ApiId,
                LogicalRoute = target.LogicalRoute,
                RouteSource = target.RouteSource,
                Attempt = i + 1,
                FallbackFromApiId = i > 0 ? candidates[i - 1].Api.ApiId : null,
                KeyId = target.Api.KeyId,
                ModelUpstream = target.UpstreamModel,
                Model = string.IsNullOrWhiteSpace(initialCapture.Model) ? target.UpstreamModel : initialCapture.Model,
            };

            var rule = _core.Evaluate(capture);
            if (rule.IsDeny)
            {
                var apiSpecific = rule.RuleId is RuleIds.ApiDisabled or RuleIds.ApiCircuit or RuleIds.ApiRate or RuleIds.ApiQuota;
                if (apiSpecific && i < candidates.Count - 1)
                {
                    await RecordDeniedSpanAsync(capture, rule, DecidedBy.Rule, started, ctx.RequestAborted).ConfigureAwait(false);
                    continue;
                }

                await WriteDeniedAsync(ctx, capture, rule, DecidedBy.Rule, started, ctx.RequestAborted).ConfigureAwait(false);
                return;
            }

            var decidedBy = string.Equals(rule.RuleId, RuleIds.Bypass, StringComparison.Ordinal)
                ? DecidedBy.Bypass
                : DecidedBy.Rule;
            if (rule.IsHold)
            {
                var holdResolution = await _core.HoldAsync(capture, rule, ctx.RequestAborted).ConfigureAwait(false);
                if (!holdResolution.IsAllow)
                {
                    var denied = GateRuleResult.Deny(
                        RuleIds.Manual,
                        holdResolution.ReasonCode ?? ReasonCodes.DenyManual,
                        holdResolution.Reason ?? "人工拒绝");
                    await WriteDeniedAsync(ctx, capture, denied, holdResolution.DecidedBy, started, ctx.RequestAborted)
                        .ConfigureAwait(false);
                    return;
                }

                decidedBy = holdResolution.DecidedBy;
            }

            _core.EnterApi(target.Api.ApiId);
            AttemptOutcome outcome;
            try
            {
                outcome = await TryForwardAsync(ctx, capture, target, decidedBy, started, ctx.RequestAborted)
                    .ConfigureAwait(false);
            }
            finally
            {
                _core.ExitApi(target.Api.ApiId);
            }

            _core.RecordApiOutcome(target.Api.ApiId, outcome.Healthy, outcome.Error);

            if (outcome.Delivered)
            {
                return;
            }

            if (outcome.ResponseStarted)
            {
                // 流式响应已开始：不重试、不切换，连接交给上层截止策略。
                return;
            }

            if (outcome.CanFallback && i < candidates.Count - 1)
            {
                _log?.Invoke($"[llm-gate] fallback callId={capture.CallId} from={target.Api.ApiId} reason={outcome.Error ?? "upstream_failed"}");
                continue;
            }

            await WriteUpstreamFailureAsync(ctx, capture, target, outcome.Exception ?? new HttpRequestException(outcome.Error ?? "upstream_failed"), started, ctx.RequestAborted)
                .ConfigureAwait(false);
            return;
        }

        var last = candidates[^1];
        var finalCapture = initialCapture with
        {
            CallId = callId,
            ApiId = last.Api.ApiId,
            LogicalRoute = last.LogicalRoute,
            RouteSource = last.RouteSource,
            Attempt = candidates.Count,
            KeyId = last.Api.KeyId,
            ModelUpstream = last.UpstreamModel,
        };
        await WriteDeniedAsync(ctx, finalCapture,
            GateRuleResult.Deny(RuleIds.Route, ReasonCodes.RouteUnresolved, "所有 API 候选均不可用"),
            DecidedBy.Rule, started, ctx.RequestAborted).ConfigureAwait(false);
    }

    private sealed record AttemptOutcome(
        bool Delivered,
        bool Healthy,
        bool CanFallback,
        bool ResponseStarted,
        string? Error,
        Exception? Exception = null);

    private async Task RecordDeniedSpanAsync(
        CallCapture capture, GateRuleResult rule, DecidedBy decidedBy, DateTimeOffset started, CancellationToken ct)
    {
        var span = _core.BuildDeniedSpan(capture, rule, decidedBy, _time.GetUtcNow());
        await _core.RecordAsync(span, ct).ConfigureAwait(false);
    }

    private async Task<object> TestApiAsync(string apiId, CancellationToken ct)
    {
        var api = _core.ApiRegistry.Snapshot.TryGetApi(apiId);
        if (api is null) return new { ok = false, error = "api_not_found" };
        var startedAt = DateTimeOffset.UtcNow;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BuildModelListUri(api));
            if (!string.IsNullOrWhiteSpace(api.ApiKey))
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + api.ApiKey);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var sec = api.TimeoutSec > 0 ? api.TimeoutSec : Math.Max(5, _core.Options.UpstreamTimeoutSec);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, sec)));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            var latency = (long)Math.Max(0, (DateTimeOffset.UtcNow - startedAt).TotalMilliseconds);
            return new
            {
                ok = response.IsSuccessStatusCode,
                apiId,
                statusCode = (int)response.StatusCode,
                latencyMs = latency,
                protocol = api.Protocol,
                upstream = api.BaseUrl,
                state = api.State,
            };
        }
        catch (Exception ex)
        {
            var latency = (long)Math.Max(0, (DateTimeOffset.UtcNow - startedAt).TotalMilliseconds);
            return new
            {
                ok = false,
                apiId,
                error = ex.GetType().Name,
                message = ex.Message,
                latencyMs = latency,
            };
        }
    }

    private async Task WriteDeniedAsync(
        HttpContext ctx, CallCapture capture, GateRuleResult rule, DecidedBy decidedBy,
        DateTimeOffset started, CancellationToken ct)
    {
        var status = rule.HttpStatus is >= 400 ? rule.HttpStatus : 403;
        var span = _core.BuildDeniedSpan(capture, rule, decidedBy, _time.GetUtcNow());
        await _core.RecordAsync(span, ct).ConfigureAwait(false);

        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                type = "llm_gate_denied",
                code = rule.ReasonCode,
                message = rule.Message,
                call_id = capture.CallId,
                retry_after_ms = (int?)null,
            },
        }, GateJson.Options, ct).ConfigureAwait(false);
    }

    private async Task<CallCapture> CaptureAsync(HttpContext ctx, string callId, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(buffer, ct).ConfigureAwait(false);
        var bytes = buffer.ToArray();
        var body = Encoding.UTF8.GetString(bytes);
        var facts = OpenAiWireFacts.ParseRequest(body);

        var provider = ProviderForKey();
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        var priceKnown = _core.Costing.TryGetQuote(provider, facts.Model, today, out _);
        var estimated = _core.Costing.EstimateInputCost(provider, facts.Model, facts.TotalChars);

        var legacyTask = ReadHeader(ctx, "X-Llm-Task");
        var agentTask = ReadHeader(ctx, "X-Agent-Task-Key");
        var legacySession = ReadHeader(ctx, "X-Llm-Session");
        var agentSession = ReadHeader(ctx, "X-Agent-Session-Id");
        var sessionId = legacySession ?? agentSession;
        var taskKey = legacyTask ?? agentTask;
        var runId = ReadHeader(ctx, "X-Llm-Run") ?? ReadHeader(ctx, "X-Agent-Run-Id");
        var caller = ReadHeader(ctx, "X-Llm-Caller") ?? ReadHeader(ctx, "X-Agent-Caller");
        var callKind = ReadHeader(ctx, "X-Agent-Call-Kind") ?? ReadHeader(ctx, "X-Llm-Call-Kind");
        var identitySource = !string.IsNullOrWhiteSpace(legacyTask) ? "taskKey"
            : !string.IsNullOrWhiteSpace(agentTask) ? "header"
            : !string.IsNullOrWhiteSpace(runId) ? "runId"
            : !string.IsNullOrWhiteSpace(sessionId) ? "sessionId"
            : "clientId-fallback";
        return new CallCapture(
            CallId: callId,
            Endpoint: ctx.Request.Path.Value ?? "/",
            Method: ctx.Request.Method,
            Model: facts.Model,
            Stream: facts.Stream,
            Hop: ReadHop(ctx),
            ClientId: ReadClientId(ctx),
            SessionId: sessionId,
            TaskKey: taskKey,
            RoundId: ReadHeader(ctx, "X-Llm-Round") ?? ReadHeader(ctx, "X-Agent-Round"),
            Caller: caller,
            MessageCount: facts.MessageCount,
            RoleHistogram: facts.RoleHistogram,
            SystemChars: facts.SystemChars,
            UserChars: facts.UserChars,
            HistoryChars: facts.HistoryChars,
            ToolCount: facts.ToolCount,
            ToolNamesHash: facts.ToolNamesHash,
            RequestBytes: bytes.Length,
            RequestFingerprint: CallCenter.LlmGate.Fingerprint.RequestFingerprint.Compute(body),
            RequestBody: body,
            TotalChars: facts.TotalChars,
            EstimatedCostUsd: estimated,
            PriceKnown: priceKnown,
            RunId: runId,
            IdentitySource: identitySource,
            CallKind: callKind,
            MaxInputCharsPerCall: ReadIntHeader(ctx, "X-Agent-Max-Input-Chars", "X-Llm-Max-Input-Chars"),
            MaxRunTokens: ReadLongHeader(ctx, "X-Agent-Max-Run-Tokens", "X-Llm-Max-Run-Tokens"),
            MaxRunCostUsd: ReadDecimalHeader(ctx, "X-Agent-Max-Run-Cost-Usd", "X-Llm-Max-Run-Cost-Usd"),
            HoldCostUsd: ReadDecimalHeader(ctx, "X-Agent-Hold-Cost-Usd", "X-Llm-Hold-Cost-Usd"),
            HoldTimeoutMs: ReadIntHeader(ctx, "X-Agent-Hold-Timeout-Ms", "X-Llm-Hold-Timeout-Ms"),
            HoldUnknownModel: ReadBoolHeader(ctx, "X-Agent-Hold-Unknown-Model", "X-Llm-Hold-Unknown-Model"),
            HoldMode: ReadHeader(ctx, "X-Agent-Hold-Mode") ?? ReadHeader(ctx, "X-Llm-Hold-Mode"));
    }

    private int ReadHop(HttpContext ctx)
        => int.TryParse(ReadHeader(ctx, _hopGuard.HeaderName), out var hop) && hop >= 0 ? hop : 0;

    private static string ReadClientId(HttpContext ctx)
    {
        var caller = ReadHeader(ctx, "X-Llm-Caller") ?? ReadHeader(ctx, "X-Agent-Caller");
        if (!string.IsNullOrWhiteSpace(caller))
        {
            return caller!;
        }

        var userAgent = ctx.Request.Headers["User-Agent"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return "unknown";
        }

        var trimmed = userAgent!.Trim();
        var space = trimmed.IndexOf(' ');
        if (space > 0)
        {
            trimmed = trimmed[..space];
        }

        return trimmed.Length <= 60 ? trimmed : trimmed[..60];
    }

    private static string? ReadHeader(HttpContext ctx, string name)
    {
        var value = ctx.Request.Headers[name].FirstOrDefault();
        return string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
    }

    private static int? ReadIntHeader(HttpContext ctx, params string[] names)
    {
        foreach (var name in names)
        {
            var raw = ReadHeader(ctx, name);
            if (raw is null) continue;
            if (int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value))
                return value;
        }
        return null;
    }

    private static long? ReadLongHeader(HttpContext ctx, params string[] names)
    {
        foreach (var name in names)
        {
            var raw = ReadHeader(ctx, name);
            if (raw is null) continue;
            if (long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value))
                return value;
        }
        return null;
    }

    private static decimal? ReadDecimalHeader(HttpContext ctx, params string[] names)
    {
        foreach (var name in names)
        {
            var raw = ReadHeader(ctx, name);
            if (raw is null) continue;
            if (decimal.TryParse(raw, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value))
                return value;
        }
        return null;
    }

    private static bool? ReadBoolHeader(HttpContext ctx, params string[] names)
    {
        foreach (var name in names)
        {
            var raw = ReadHeader(ctx, name);
            if (raw is null) continue;
            if (raw is "1" || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (raw is "0" || string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return null;
    }

    private string ProviderForKey()
    {
        var configured = _core.UpstreamProvider;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured!;
        }

        var host = Uri.TryCreate(_core.Upstream, UriKind.Absolute, out var uri) ? uri.Host : string.Empty;
        return host.Contains("deepseek", StringComparison.OrdinalIgnoreCase) ? "DeepSeek" : "OpenAI";
    }
    // ================= 转发 =================

    private async Task<AttemptOutcome> TryForwardAsync(
        HttpContext ctx, CallCapture capture, LlmCallTarget target, DecidedBy decidedBy,
        DateTimeOffset started, CancellationToken ct)
    {
        var api = target.Api;
        var targetUri = BuildUpstreamUri(api, ctx.Request.Path, ctx.Request.QueryString);
        using var request = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), targetUri);
        var body = BuildUpstreamBody(capture.RequestBody, target.UpstreamModel);
        if (!string.IsNullOrEmpty(body))
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        CopyRequestHeaders(ctx, request);
        if (!string.IsNullOrWhiteSpace(api.ApiKey))
        {
            request.Headers.Remove("Authorization");
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + api.ApiKey);
        }

        request.Headers.Remove(_hopGuard.HeaderName);
        request.Headers.TryAddWithoutValidation(_hopGuard.HeaderName, _hopGuard.BuildHeaderValue(capture.Hop + 1));

        HttpResponseMessage? response = null;
        var responseStarted = false;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var timeoutSec = api.TimeoutSec > 0 ? api.TimeoutSec : _core.Options.UpstreamTimeoutSec;
        if (timeoutSec > 0)
        {
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
        }

        var sendToken = timeoutCts.Token;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, sendToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            var isSse = capture.Stream || mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase);

            // 429/5xx：若尚未向客户端写任何字节，允许读取错误体并切换下一候选 API。
            if (ShouldFallbackStatus(status))
            {
                var errorBody = await response.Content.ReadAsStringAsync(sendToken).ConfigureAwait(false);
                var facts = OpenAiWireFacts.ParseResponse(errorBody);
                await RecordResponseSpanAsync(ctx, capture, target, response, facts, errorBody, decidedBy, started, sendToken)
                    .ConfigureAwait(false);
                return new AttemptOutcome(false, false, true, false,
                    $"upstream_http_{status}", new HttpRequestException($"upstream HTTP {status}"));
            }

            ctx.Response.StatusCode = status;
            CopyResponseHeaders(response, ctx);

            OpenAiResponseFacts finalFacts;
            string? responseBody = null;
            if (isSse)
            {
                responseStarted = true;
                var sse = new SseFacts();
                await using var stream = await response.Content.ReadAsStreamAsync(sendToken).ConfigureAwait(false);
                await SseTee.PumpAsync(stream, ctx.Response.Body, sse.Feed, sendToken).ConfigureAwait(false);
                finalFacts = sse.ToFacts();
            }
            else
            {
                var bytes = await response.Content.ReadAsByteArrayAsync(sendToken).ConfigureAwait(false);
                responseStarted = true;
                await ctx.Response.Body.WriteAsync(bytes, sendToken).ConfigureAwait(false);
                responseBody = Encoding.UTF8.GetString(bytes);
                finalFacts = OpenAiWireFacts.ParseResponse(responseBody);
            }

            await RecordResponseSpanAsync(ctx, capture, target, response, finalFacts, responseBody, decidedBy, started, sendToken)
                .ConfigureAwait(false);
            return new AttemptOutcome(true, status < 400, false, responseStarted, status >= 400 ? $"http_{status}" : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var cancelledByTimeout = ex is OperationCanceledException or TaskCanceledException or TimeoutException;
            var fallback = !responseStarted && !ctx.Response.HasStarted;
            if (fallback)
            {
                await RecordUpstreamFailureSpanAsync(ctx, capture, target, ex, started, ct).ConfigureAwait(false);
            }
            return new AttemptOutcome(false, false, fallback, responseStarted || ctx.Response.HasStarted,
                cancelledByTimeout ? "upstream_timeout" : ex.Message, ex);
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static bool ShouldFallbackStatus(int status)
        => status == 429 || status >= 500;

    private static void CopyResponseHeaders(HttpResponseMessage response, HttpContext ctx)
    {
        foreach (var header in response.Headers)
        {
            if (!IsHopByHop(header.Key) && !string.Equals(header.Key, "Content-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Headers[header.Key] = header.Value.ToArray();
            }
        }

        foreach (var header in response.Content.Headers)
        {
            if (!IsHopByHop(header.Key)
                && !string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(header.Key, "Content-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Headers[header.Key] = header.Value.ToArray();
            }
        }
    }

    private static string BuildUpstreamBody(string body, string upstreamModel)
    {
        if (string.IsNullOrWhiteSpace(body)) return body;
        try
        {
            if (JsonNode.Parse(body) is JsonObject obj)
            {
                if (!string.IsNullOrWhiteSpace(upstreamModel))
                    obj["model"] = upstreamModel;
                return obj.ToJsonString();
            }
        }
        catch (JsonException)
        {
            // 非 JSON 请求体原样透传。
        }
        return body;
    }

    private static Uri BuildUpstreamUri(LlmApiDescriptor api, PathString requestPath, QueryString query)
    {
        var baseUri = new Uri(api.BaseUrl.TrimEnd('/') + "/");
        var incoming = requestPath.HasValue ? requestPath.Value! : "/";
        var prefix = string.IsNullOrWhiteSpace(api.PathPrefix) ? string.Empty : "/" + api.PathPrefix!.Trim('/');
        var basePath = baseUri.AbsolutePath.TrimEnd('/');
        var combinedPath = string.IsNullOrEmpty(basePath)
            ? prefix + incoming
            : incoming.StartsWith(basePath + "/", StringComparison.OrdinalIgnoreCase)
                ? incoming
                : basePath + prefix + incoming;
        if (!combinedPath.StartsWith('/')) combinedPath = "/" + combinedPath;
        combinedPath = combinedPath.Replace("//", "/");
        var builder = new UriBuilder(baseUri)
        {
            Path = combinedPath,
            Query = query.HasValue ? query.Value!.TrimStart('?') : string.Empty,
        };
        return builder.Uri;
    }

    private static Uri BuildModelListUri(LlmApiDescriptor api)
    {
        var baseUri = new Uri(api.BaseUrl.TrimEnd('/') + "/");
        var basePath = baseUri.AbsolutePath.TrimEnd('/');
        var path = basePath.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? basePath + "/models"
            : basePath + "/v1/models";
        return new UriBuilder(baseUri) { Path = path.Replace("//", "/"), Query = string.Empty }.Uri;
    }

    private static void CopyRequestHeaders(HttpContext ctx, HttpRequestMessage request)
    {
        foreach (var header in ctx.Request.Headers)
        {
            if (IsHopByHop(header.Key)
                || string.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Accept-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
        }
    }

    private static bool IsHopByHop(string name)
        => name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Proxy-Authenticate", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)
           || name.Equals("TE", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Trailer", StringComparison.OrdinalIgnoreCase);
    private async Task RecordResponseSpanAsync(
        HttpContext ctx, CallCapture capture, LlmCallTarget target, HttpResponseMessage response,
        OpenAiResponseFacts facts, string? responseBody, DecidedBy decidedBy, DateTimeOffset started,
        CancellationToken ct)
    {
        var api = target.Api;
        var provider = api.ProviderFamily;
        var model = capture.Model ?? facts.Model;
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        PriceQuote? quote = _core.Costing.TryGetQuote(provider, model, today, out var found) ? found : null;

        var usage = LlmUsage.UnknownUsage;
        if (facts.Usage is not null && _core.Costing.TryNormalizeUsage(provider, facts.Usage, out var normalized))
        {
            usage = normalized;
        }
        else if (facts.Usage is not null)
        {
            // 网关统一 OpenAI 兼容入口：上游缺供应商专用缓存字段时，退回标准 prompt/completion 口径，
            // 避免多 API 接入后配额/成本因 provider 映射不完整全部 Unknown。
            long? prompt = null, completion = null, cacheRead = null, cacheWrite = null;
            if (facts.Usage.TryGetValue("prompt_tokens", out var pv)) prompt = pv;
            if (facts.Usage.TryGetValue("completion_tokens", out var cv)) completion = cv;
            if (facts.Usage.TryGetValue("cached_tokens", out var rv)) cacheRead = rv;
            if (facts.Usage.TryGetValue("cache_creation_input_tokens", out var wv)) cacheWrite = wv;
            if (prompt.HasValue && completion.HasValue)
            {
                var cached = cacheRead ?? 0;
                usage = LlmUsage.ProviderReported(
                    Math.Max(0, prompt.Value - cached), cached, cacheWrite ?? 0, completion.Value,
                    CallCenter.Cost.Usage.UsageShape.InclusiveCached);
            }
        }

        var cost = _core.Costing.Price(provider, model, usage);
        var ended = _time.GetUtcNow();
        var status = (int)response.StatusCode;

        string? errorType = null;
        string? errorCode = null;
        if (status >= 400 && !string.IsNullOrWhiteSpace(responseBody))
        {
            try
            {
                using var doc = JsonDocument.Parse(responseBody);
                if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                {
                    errorType = OpenAiJson.ReadString(error, "type");
                    errorCode = OpenAiJson.ReadString(error, "code");
                }
            }
            catch (JsonException)
            {
                // 错误体非 JSON：保留状态码即可，不伪造分类。
            }
        }

        var span = new LlmCallSpan
        {
            CallId = capture.CallId,
            TraceId = capture.CallId.Split(':')[0],
            StartedAt = started,
            EndedAt = ended,
            DurationMs = (long)Math.Max(0, (ended - started).TotalMilliseconds),
            Endpoint = capture.Endpoint,
            UpstreamBaseUrl = api.BaseUrl,
            Provider = provider,
            ModelRequest = capture.Model,
            ModelResponse = facts.Model,
            Stream = capture.Stream,
            Hop = capture.Hop,
            ClientId = capture.ClientId,
            SessionId = capture.SessionId,
            TaskKey = capture.TaskKey,
            RoundId = capture.RoundId,
            RunId = capture.RunId,
            Caller = capture.Caller,
            CallKind = capture.CallKind,
            IdentitySource = capture.EffectiveIdentitySource,
            ApiId = capture.ApiId,
            LogicalRoute = capture.LogicalRoute,
            RouteSource = capture.RouteSource,
            Attempt = capture.Attempt,
            FallbackFromApiId = capture.FallbackFromApiId,
            KeyId = capture.KeyId,
            ModelUpstream = target.UpstreamModel,
            MessageCount = capture.MessageCount,
            RoleHistogram = capture.RoleHistogram,
            SystemChars = capture.SystemChars,
            UserChars = capture.UserChars,
            HistoryChars = capture.HistoryChars,
            ToolCount = capture.ToolCount,
            ToolNamesHash = capture.ToolNamesHash,
            RequestBytes = capture.RequestBytes,
            RequestFingerprint = capture.RequestFingerprint,
            StatusCode = status,
            FinishReason = facts.FinishReason,
            ContentChars = facts.ContentChars,
            ToolCallCount = facts.ToolCallCount,
            ErrorType = errorType,
            ErrorCode = errorCode,
            TokenIn = usage.PromptTotal,
            TokenOut = usage.Output,
            CacheRead = usage.CacheRead,
            CacheWrite = usage.CacheWrite,
            PriceQuote = quote,
            CostAmount = cost.Amount,
            CostCurrency = cost.Currency,
            CostBreakdown = cost.Breakdown,
            CostSource = cost.Source,
            Decision = GateDecision.Allow,
            DecidedBy = decidedBy,
            DecidedAt = ended,
            RequestBodySampled = _core.Options.StoreBody,
            RequestPreview = _core.Options.StoreBody ? Truncate(capture.RequestBody, _core.Options.PreviewChars) : null,
            ResponsePreview = _core.Options.StoreBody ? Truncate(responseBody, _core.Options.PreviewChars) : null,
        };

        await _core.RecordAsync(span, ct).ConfigureAwait(false);
    }

    private async Task RecordUpstreamFailureSpanAsync(
        HttpContext ctx, CallCapture capture, LlmCallTarget target, Exception ex, DateTimeOffset started, CancellationToken ct)
    {
        var isTimeout = ex is TaskCanceledException or TimeoutException or OperationCanceledException;
        var code = isTimeout ? ReasonCodes.UpstreamTimeout : ReasonCodes.UpstreamError;
        var status = isTimeout ? 504 : 502;
        var ended = _time.GetUtcNow();
        var api = target.Api;
        var span = new LlmCallSpan
        {
            CallId = capture.CallId,
            TraceId = capture.CallId.Split(':')[0],
            StartedAt = started,
            EndedAt = ended,
            DurationMs = (long)Math.Max(0, (ended - started).TotalMilliseconds),
            Endpoint = capture.Endpoint,
            UpstreamBaseUrl = api.BaseUrl,
            Provider = api.ProviderFamily,
            ModelRequest = capture.Model,
            ModelResponse = null,
            Stream = capture.Stream,
            Hop = capture.Hop,
            ClientId = capture.ClientId,
            SessionId = capture.SessionId,
            TaskKey = capture.TaskKey,
            RoundId = capture.RoundId,
            RunId = capture.RunId,
            Caller = capture.Caller,
            CallKind = capture.CallKind,
            IdentitySource = capture.EffectiveIdentitySource,
            ApiId = capture.ApiId,
            LogicalRoute = capture.LogicalRoute,
            RouteSource = capture.RouteSource,
            Attempt = capture.Attempt,
            FallbackFromApiId = capture.FallbackFromApiId,
            KeyId = capture.KeyId,
            ModelUpstream = target.UpstreamModel,
            MessageCount = capture.MessageCount,
            RoleHistogram = capture.RoleHistogram,
            SystemChars = capture.SystemChars,
            UserChars = capture.UserChars,
            HistoryChars = capture.HistoryChars,
            ToolCount = capture.ToolCount,
            ToolNamesHash = capture.ToolNamesHash,
            RequestBytes = capture.RequestBytes,
            RequestFingerprint = capture.RequestFingerprint,
            StatusCode = status,
            ErrorType = "llm_gate_upstream",
            ErrorCode = code,
            CostAmount = null,
            CostCurrency = "USD",
            CostSource = CostSource.Unknown,
            Decision = GateDecision.Allow,
            DecidedBy = DecidedBy.Rule,
            DecidedAt = ended,
        };
        await _core.RecordAsync(span, ct).ConfigureAwait(false);
    }

    private async Task WriteUpstreamFailureAsync(
        HttpContext ctx, CallCapture capture, LlmCallTarget target, Exception ex, DateTimeOffset started, CancellationToken ct)
    {
        var isTimeout = ex is TaskCanceledException or TimeoutException or OperationCanceledException;
        var code = isTimeout ? ReasonCodes.UpstreamTimeout : ReasonCodes.UpstreamError;
        var status = isTimeout ? 504 : 502;
        _log?.Invoke($"[llm-gate] 上游失败 callId={capture.CallId} api={target.Api.ApiId} code={code}: {ex.Message}");
        await RecordUpstreamFailureSpanAsync(ctx, capture, target, ex, started, ct).ConfigureAwait(false);

        if (ctx.Response.HasStarted)
        {
            return;
        }

        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                type = "llm_gate_upstream",
                code,
                message = ex.Message,
                call_id = capture.CallId,
                api_id = target.Api.ApiId,
                retry_after_ms = (int?)null,
            },
        }, GateJson.Options, ct).ConfigureAwait(false);
    }

    private static string? Truncate(string? text, int chars)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var limit = Math.Max(16, chars);
        return text!.Length <= limit ? text : text[..limit];
    }

    /// <summary>SSE 末帧 usage / finish / 内容字符的旁路累计。</summary>
    private sealed class SseFacts
    {
        private IReadOnlyDictionary<string, long?>? _usage;
        private string? _model;
        private string? _finish;
        private int _contentChars;
        private int _toolCalls;

        public void Feed(string payload)
        {
            try
            {
                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement;

                var usage = OpenAiJson.ReadUsage(root);
                if (usage is not null)
                {
                    _usage = usage;
                }

                var model = OpenAiJson.ReadString(root, "model");
                if (!string.IsNullOrWhiteSpace(model))
                {
                    _model = model;
                }

                if (!root.TryGetProperty("choices", out var choices)
                    || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                {
                    return;
                }

                var choice = choices[0];
                var finish = OpenAiJson.ReadString(choice, "finish_reason");
                if (!string.IsNullOrWhiteSpace(finish))
                {
                    _finish = finish;
                }

                if (choice.TryGetProperty("delta", out var delta))
                {
                    _contentChars += OpenAiJson.ReadContentText(delta).Length;
                    if (delta.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                    {
                        _toolCalls = Math.Max(_toolCalls, toolCalls.GetArrayLength());
                    }
                }
            }
            catch (JsonException)
            {
                // 非 JSON 的 data 行（保活/注释）直接忽略。
            }
        }

        public OpenAiResponseFacts ToFacts() => new(_model, _finish, _contentChars, _toolCalls, _usage);
    }

}
