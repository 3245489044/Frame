using CallCenter.Cost.Costing;
using CallCenter.Cost.Pricing;
using CallCenter.LlmGate.Api;
using CallCenter.LlmGate.Costing;
using CallCenter.LlmGate.Ledger;
using CallCenter.LlmGate.Model;
using CallCenter.LlmGate.Ports;
using CallCenter.LlmGate.Rules;

namespace CallCenter.LlmGate.Control;

/// <summary>
/// 门内核：规则裁决 + 计数器 + 待审批 + 账本 + 读模型（同时实现控制/查询端口）。
/// 确定性写入单点（计数器/账本/待审批均由本类写）。
/// </summary>
public sealed class GateCore : ILlmGateControl, ILlmGateQuery
{
    private const int RestoreRecentDays = 7;
    private readonly GateRuleTable _rules;
    private GateOptions _options;
    private readonly WindowCounters _windows = new();
    private readonly CallRingBuffer _buffer;
    private readonly PendingRegistry _pending;
    private readonly JsonlCallSink _sink;
    private readonly List<LlmCallSpan> _restoredSpans = new();
    private readonly GateCosting _costing;
    private readonly TimeProvider _time;
    private readonly string _traceId;
    private readonly string? _dataRoot;
    private readonly DateTimeOffset _startedAt;
    private readonly LlmApiRegistry _apiRegistry;
    private readonly object _apiStateSync = new();
    private readonly Dictionary<string, ApiRuntime> _apiStates = new(StringComparer.OrdinalIgnoreCase);

    private string _mode;
    private string _upstream;
    private string? _upstreamProvider;
    private string? _apiKey;
    private bool _halted;
    private string? _haltReason;
    private long _seq;
    private long _coldWriteFailures;

    public GateCore(
        GateOptions options,
        IPriceTable? prices = null,
        string? dataRoot = null,
        TimeProvider? time = null,
        JsonlCallSink? sink = null,
        LlmApiRegistry? apiRegistry = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _rules = new GateRuleTable(() => Volatile.Read(ref _options));
        _buffer = new CallRingBuffer(_options.RingSize);
        _pending = new PendingRegistry(_options.MaxPending);
        _sink = sink ?? new JsonlCallSink(dataRoot ?? _options.DataRoot);
        _dataRoot = dataRoot ?? _options.DataRoot;
        _costing = new GateCosting(prices);
        _time = time ?? TimeProvider.System;
        _startedAt = _time.GetUtcNow();
        _traceId = Guid.NewGuid().ToString("N")[..8];
        _mode = GateModes.IsValid(_options.Mode) ? _options.Mode : GateModes.Enforce;
        _upstream = NormalizeUpstream(_options.Upstream);
        _upstreamProvider = string.IsNullOrWhiteSpace(_options.UpstreamProvider) ? null : _options.UpstreamProvider.Trim();
        _apiKey = string.IsNullOrWhiteSpace(_options.UpstreamApiKey) ? null : _options.UpstreamApiKey;
        _apiRegistry = apiRegistry ?? new LlmApiRegistry(_options, dataRoot ?? _options.DataRoot);
        RestoreRecentFromSink();
    }

    public GateOptions Options => Volatile.Read(ref _options);
    public LlmApiRegistry ApiRegistry => _apiRegistry;
    public IReadOnlyList<LlmApiView> ListApis() => _apiRegistry.ListApiViews();
    public string UpsertApi(LlmApiConfig config) => _apiRegistry.UpsertApi(config);
    public string SetApiState(string apiId, string state) => _apiRegistry.SetState(apiId, state);
    public string RotateApiKey(string apiId, string apiKey) => _apiRegistry.RotateKey(apiId, apiKey);
    public LlmApiStatsView? GetApiStats(string apiId) => _apiRegistry.Snapshot.TryGetApi(apiId) is null ? null : SnapshotApiStats(apiId);
    public string Mode => Volatile.Read(ref _mode);
    public bool Halted => Volatile.Read(ref _halted);
    public string? HaltReason => _haltReason;
    public PendingRegistry Pending => _pending;
    public CallRingBuffer Buffer => _buffer;
    public GateCosting Costing => _costing;
    public long ColdWriteFailures => Interlocked.Read(ref _coldWriteFailures);
    public string Upstream => Volatile.Read(ref _upstream);
    public string? UpstreamProvider => Volatile.Read(ref _upstreamProvider);

    /// <summary>当前生效的上游 key（仅进程内注入用；禁止写入 status/账本/日志）。</summary>
    public string? UpstreamApiKey => Volatile.Read(ref _apiKey);

    /// <summary>鉴权状态（key 空/非空派生；出口只 configured/none）。</summary>
    public GateAuthState AuthState
        => string.IsNullOrWhiteSpace(Volatile.Read(ref _apiKey)) ? GateAuthState.None : GateAuthState.Configured;
    public string Listen => Options.Listen;

    /// <summary>分配调用 ID（traceId:seq，一次物理调用唯一）。</summary>
    public string NextCallId() => $"{_traceId}:{Interlocked.Increment(ref _seq)}";

    /// <summary>调用前裁决（计数在裁决后写入：拒绝也计入，循环/速率持续可识别）。</summary>
    public GateRuleResult Evaluate(CallCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        var now = _time.GetUtcNow();

        if (Halted)
        {
            _windows.Add(capture.RequestFingerprint, capture.SessionKey, now);
            return GateRuleResult.Deny(RuleIds.Halt, ReasonCodes.Halted,
                $"LlmGate 已 Halt：{_haltReason ?? "未提供原因"}");
        }

        if (string.Equals(Mode, GateModes.Off, StringComparison.Ordinal))
        {
            _windows.Add(capture.RequestFingerprint, capture.SessionKey, now);
            return GateRuleResult.Allow(RuleIds.Bypass, "off 模式：只记录不拦截");
        }

        if (string.Equals(Mode, GateModes.Manual, StringComparison.Ordinal))
        {
            _windows.Add(capture.RequestFingerprint, capture.SessionKey, now);
            return GateRuleResult.Hold(RuleIds.Manual, ReasonCodes.HoldManual, "manual 模式：全部请求转人工");
        }

        var (fingerprintCount, sessionCalls) = _windows.Snapshot(
            capture.RequestFingerprint, capture.SessionKey, now, Options.LoopWindowSec);
        _windows.Add(capture.RequestFingerprint, capture.SessionKey, now);

        var (sessionCost, useCost, useTokens, runCost, runTokens, unknownCosts) = CollectCosts(capture);
        var ctx = new GateContext(
            capture.CallId,
            capture.RequestFingerprint,
            capture.Hop,
            capture.SessionKey,
            capture.UseKeyResolved,
            capture.ClientId,
            fingerprintCount,
            sessionCalls,
            sessionCost,
            useCost,
            capture.EstimatedCostUsd,
            capture.PriceKnown,
            Halted: false,
            UnknownCostCount: unknownCosts,
            UseTokens: useTokens,
            UseIdentityMissing: !capture.HasUseIdentity,
            TotalChars: capture.TotalChars,
            MaxInputCharsPerCall: capture.MaxInputCharsPerCall,
            MaxRunTokens: capture.MaxRunTokens,
            MaxRunCostUsd: capture.MaxRunCostUsd,
            HoldCostUsd: capture.HoldCostUsd,
            HoldUnknownModel: capture.HoldUnknownModel,
            RunCostUsd: runCost,
            RunTokens: runTokens);

        var globalRule = _rules.Evaluate(ctx);
        if (globalRule.IsDeny) return globalRule;
        var apiRule = EvaluateApiConstraints(capture, now);
        if (apiRule is not null) return apiRule;
        return globalRule;
    }
    /// <summary>API 级限额/熔断/状态裁决：只对设置了 ApiId 的已路由调用生效。</summary>
    private GateRuleResult? EvaluateApiConstraints(CallCapture capture, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(capture.ApiId)) return null;
        var api = _apiRegistry.Snapshot.TryGetApi(capture.ApiId);
        if (api is null)
            return GateRuleResult.Deny(RuleIds.Route, ReasonCodes.RouteUnresolved,
                $"API '{capture.ApiId}' 未在注册表中找到");

        if (!api.Enabled)
            return GateRuleResult.Deny(RuleIds.ApiDisabled, ReasonCodes.ApiDisabled,
                $"API '{api.ApiId}' 当前状态={api.State}，拒绝新请求");

        ApiRuntime runtime;
        lock (_apiStateSync)
        {
            if (!_apiStates.TryGetValue(api.ApiId, out runtime!))
            {
                runtime = new ApiRuntime();
                _apiStates[api.ApiId] = runtime;
            }
        }

        lock (runtime.Sync)
        {
            if (runtime.OpenUntil is { } openUntil)
            {
                if (now < openUntil)
                {
                    return GateRuleResult.Deny(RuleIds.ApiCircuit, ReasonCodes.ApiCircuitOpen,
                        $"API '{api.ApiId}' 熔断中：{runtime.CircuitReason ?? "连续失败"}；恢复时间 {openUntil:O}");
                }
                runtime.OpenUntil = null;
                runtime.CircuitReason = null;
                runtime.ConsecutiveFailures = 0;
            }

            runtime.CallTimes.Enqueue(now);
            while (runtime.CallTimes.Count > 0 && now - runtime.CallTimes.Peek() > TimeSpan.FromMinutes(1))
                runtime.CallTimes.Dequeue();
            if (api.Rpm > 0 && runtime.CallTimes.Count > api.Rpm)
            {
                return GateRuleResult.Deny(RuleIds.ApiRate, ReasonCodes.ApiRateLimited,
                    $"API '{api.ApiId}' 每分钟调用数 {runtime.CallTimes.Count} > {api.Rpm}");
            }

            if (api.MaxConcurrency > 0 && runtime.InFlight >= api.MaxConcurrency)
            {
                return GateRuleResult.Deny(RuleIds.ApiRate, ReasonCodes.ApiRateLimited,
                    $"API '{api.ApiId}' 并发上限 {api.MaxConcurrency} 已满");
            }
        }

        long taskTokens = 0;
        decimal taskCost = 0m;
        bool hasTaskTokens = false, hasTaskCost = false;
        var minuteTokens = 0L;
        bool hasMinuteTokens = false;
        foreach (var span in AllSpans())
        {
            if (!string.Equals(span.ApiId, api.ApiId, StringComparison.OrdinalIgnoreCase)) continue;
            if (span.Decision != GateDecision.Allow) continue;
            if (span.TokenIn.HasValue && span.TokenOut.HasValue)
            {
                var tokens = span.TokenIn.Value + span.TokenOut.Value;
                var spanUse = CallCapture.ResolveUseKey(span.TaskKey, span.RunId, span.SessionId, span.ClientId);
                if (string.Equals(spanUse, capture.UseKeyResolved, StringComparison.Ordinal))
                {
                    taskTokens += tokens;
                    hasTaskTokens = true;
                }

                if (now - span.StartedAt <= TimeSpan.FromMinutes(1))
                {
                    minuteTokens += tokens;
                    hasMinuteTokens = true;
                }
            }

            if (span.CostAmount.HasValue && span.CostSource != CostSource.Unknown)
            {
                var spanUse = CallCapture.ResolveUseKey(span.TaskKey, span.RunId, span.SessionId, span.ClientId);
                if (string.Equals(spanUse, capture.UseKeyResolved, StringComparison.Ordinal))
                {
                    taskCost += span.CostAmount.Value;
                    hasTaskCost = true;
                }
            }
        }

        if (api.Tpm > 0 && hasMinuteTokens && minuteTokens > api.Tpm)
            return GateRuleResult.Deny(RuleIds.ApiRate, ReasonCodes.ApiRateLimited,
                $"API '{api.ApiId}' 每分钟 token {minuteTokens:N0} > {api.Tpm:N0}");
        if (api.UseTokens > 0 && hasTaskTokens && taskTokens > api.UseTokens)
            return GateRuleResult.Deny(RuleIds.ApiQuota, ReasonCodes.ApiQuotaExceeded,
                $"API '{api.ApiId}' 本次使用 token {taskTokens:N0} > {api.UseTokens:N0}");
        if (api.UseCostUsd is > 0 && hasTaskCost && taskCost > api.UseCostUsd.Value)
            return GateRuleResult.Deny(RuleIds.ApiQuota, ReasonCodes.ApiQuotaExceeded,
                $"API '{api.ApiId}' 本次使用成本 {taskCost:0.######} > {api.UseCostUsd.Value:0.000000}");
        return null;
    }

    public void EnterApi(string? apiId)
    {
        if (string.IsNullOrWhiteSpace(apiId)) return;
        lock (_apiStateSync)
        {
            if (!_apiStates.TryGetValue(apiId!, out var runtime))
            {
                runtime = new ApiRuntime();
                _apiStates[apiId!] = runtime;
            }
            lock (runtime.Sync) runtime.InFlight++;
        }
    }

    public void ExitApi(string? apiId)
    {
        if (string.IsNullOrWhiteSpace(apiId)) return;
        lock (_apiStateSync)
        {
            if (!_apiStates.TryGetValue(apiId!, out var runtime)) return;
            lock (runtime.Sync) runtime.InFlight = Math.Max(0, runtime.InFlight - 1);
        }
    }

    public void RecordApiOutcome(string? apiId, bool success, string? error = null)
    {
        if (string.IsNullOrWhiteSpace(apiId)) return;
        var api = _apiRegistry.Snapshot.TryGetApi(apiId);
        if (api is null) return;
        lock (_apiStateSync)
        {
            if (!_apiStates.TryGetValue(apiId!, out var runtime))
            {
                runtime = new ApiRuntime();
                _apiStates[apiId!] = runtime;
            }
            lock (runtime.Sync)
            {
                if (success)
                {
                    runtime.ConsecutiveFailures = 0;
                    runtime.OpenUntil = null;
                    runtime.CircuitReason = null;
                    runtime.LastError = null;
                }
                else
                {
                    runtime.ConsecutiveFailures++;
                    runtime.LastError = error;
                    if (runtime.ConsecutiveFailures >= api.FailureThreshold)
                    {
                        runtime.OpenUntil = _time.GetUtcNow().AddSeconds(api.CooldownSec);
                        runtime.CircuitReason = error ?? "continuous_failures";
                    }
                }
            }
        }
    }

    public LlmApiStatsView SnapshotApiStats(string apiId)
    {
        var api = _apiRegistry.Snapshot.TryGetApi(apiId);
        var today = _time.GetLocalNow().Date;
        var spans = AllSpans()
            .Where(s => s.StartedAt.ToLocalTime().Date == today
                        && string.Equals(s.ApiId, apiId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var success = spans.Count(s => s.Decision == GateDecision.Allow && s.StatusCode is >= 200 and < 300);
        var failure = spans.Count(s => s.Decision == GateDecision.Allow && s.StatusCode >= 400);
        var denied = spans.Count(s => s.Decision == GateDecision.Deny);
        long? tokens = null;
        decimal? costs = null;
        foreach (var span in spans)
        {
            if (span.Decision != GateDecision.Allow) continue;
            if (span.TokenIn.HasValue && span.TokenOut.HasValue)
                tokens = (tokens ?? 0) + span.TokenIn.Value + span.TokenOut.Value;
            if (span.CostAmount.HasValue && span.CostSource != CostSource.Unknown)
                costs = (costs ?? 0) + span.CostAmount.Value;
        }
        var latencies = spans.Select(s => s.DurationMs).OrderBy(x => x).ToList();
        long? avg = latencies.Count == 0 ? null : (long)latencies.Average();
        long? p50 = latencies.Count == 0 ? null : latencies[(int)Math.Floor((latencies.Count - 1) * 0.50)];
        long? p95 = latencies.Count == 0 ? null : latencies[(int)Math.Floor((latencies.Count - 1) * 0.95)];
        ApiRuntime? runtime = null;
        lock (_apiStateSync)
        {
            _apiStates.TryGetValue(apiId, out runtime);
        }
        var circuitOpen = false;
        var reason = (string?)null;
        var consecutive = 0;
        if (runtime is not null)
        {
            lock (runtime.Sync)
            {
                circuitOpen = runtime.OpenUntil.HasValue && runtime.OpenUntil.Value > _time.GetUtcNow();
                reason = runtime.CircuitReason;
                consecutive = runtime.ConsecutiveFailures;
            }
        }
        var lastError = spans.LastOrDefault(s => !string.IsNullOrWhiteSpace(s.ErrorCode))?.ErrorCode;
        return new LlmApiStatsView(
            apiId,
            api?.State ?? "unknown",
            spans.Count,
            success,
            failure,
            denied,
            tokens,
            costs,
            avg,
            p50,
            p95,
            circuitOpen,
            reason,
            consecutive,
            GateSecrets.Fingerprint(api?.ApiKey),
            spans.LastOrDefault()?.RouteSource,
            lastError);
    }

    /// <summary>挂起等待人工裁决（超时默认拒绝）。</summary>
    public async Task<PendingResolution> HoldAsync(CallCapture capture, GateRuleResult rule, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(rule);
        if (string.Equals(capture.HoldMode, "fail-fast", StringComparison.OrdinalIgnoreCase))
        {
            return new PendingResolution(
                GateDecision.Deny, DecidedBy.Rule, ReasonCodes.DenyTimeout,
                "预算/审批策略 fail-fast：直接拒绝（未等待人工）");
        }

        var entry = new PendingEntry
        {
            CallId = capture.CallId,
            StartedAt = _time.GetUtcNow(),
            ClientId = capture.ClientId,
            SessionId = capture.SessionId,
            TaskKey = capture.TaskKey,
            Model = capture.Model,
            EstimatedCostUsd = capture.EstimatedCostUsd,
            RuleId = rule.RuleId,
            ReasonCode = rule.ReasonCode ?? ReasonCodes.HoldCost,
            Fingerprint = capture.RequestFingerprint,
        };

        if (!_pending.TryAdd(entry))
        {
            return new PendingResolution(
                GateDecision.Deny, DecidedBy.Rule, ReasonCodes.DenyPendingOverflow,
                $"待审批队列已满（{_pending.MaxPending}）");
        }

        var timeoutMs = _options.HoldTimeoutMs;
        if (capture.HoldTimeoutMs is int requestedTimeout && requestedTimeout > 0)
            timeoutMs = timeoutMs > 0 ? Math.Min(timeoutMs, requestedTimeout) : requestedTimeout;
        var delay = Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs)), _time);
        var winner = await Task.WhenAny(entry.Completion.Task, delay).ConfigureAwait(false);
        if (winner != entry.Completion.Task)
        {
            _pending.TryResolve(capture.CallId, GateDecision.Deny, DecidedBy.Timeout,
                ReasonCodes.DenyTimeout, "人工审批超时（默认拒绝）");
        }

        return await entry.Completion.Task.ConfigureAwait(false);
    }

    /// <summary>写入一条调用账本（热缓冲 + 冷 JSONL）。</summary>
    public async ValueTask RecordAsync(LlmCallSpan span, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(span);
        _buffer.Add(span);
        try
        {
            await _sink.AppendCallAsync(span, ct).ConfigureAwait(false);
        }
        catch
        {
            // 冷存失败不阻断 wire；计数可见（Status 输出 coldWriteFailures）。
            Interlocked.Increment(ref _coldWriteFailures);
        }
    }

    /// <summary>构造一条拒绝账本（未转发）。</summary>
    public LlmCallSpan BuildDeniedSpan(CallCapture capture, GateRuleResult rule, DecidedBy decidedBy, DateTimeOffset at)
        => new()
        {
            CallId = capture.CallId,
            TraceId = capture.CallId.Split(':')[0],
            StartedAt = at,
            EndedAt = at,
            DurationMs = 0,
            Endpoint = capture.Endpoint,
            UpstreamBaseUrl = Upstream,
            ModelRequest = capture.Model,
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
            ModelUpstream = capture.ModelUpstream,
            MessageCount = capture.MessageCount,
            RoleHistogram = capture.RoleHistogram,
            SystemChars = capture.SystemChars,
            UserChars = capture.UserChars,
            HistoryChars = capture.HistoryChars,
            ToolCount = capture.ToolCount,
            ToolNamesHash = capture.ToolNamesHash,
            RequestBytes = capture.RequestBytes,
            RequestFingerprint = capture.RequestFingerprint,
            StatusCode = rule.HttpStatus,
            ErrorType = "llm_gate_denied",
            ErrorCode = rule.ReasonCode,
            CostAmount = null,
            CostCurrency = "USD",
            CostSource = CostSource.Unknown,
            Decision = GateDecision.Deny,
            ReasonCode = rule.ReasonCode,
            RuleId = rule.RuleId,
            DecidedBy = decidedBy,
            DecidedAt = at,
            RequestBodySampled = _options.StoreBody,
            RequestPreview = _options.StoreBody ? Preview(capture.RequestBody) : null,
        };
    // ================= 控制面 =================

    public string Status()
    {
        var uptime = _time.GetUtcNow() - _startedAt;
        var halted = Halted ? $"是（{_haltReason ?? "未提供原因"}）" : "否";
        return $"mode={Mode} | listen={_options.Listen} | upstream={Upstream} | halted={halted}"
            + $" | uptime={uptime:hh\\:mm\\:ss} | config={_options.ConfigPath ?? "(默认)"}"
            + $" | dataRoot={_options.DataRoot ?? "(默认)"}"
            + $" | auth={AuthState.Wire()}"
            + $" | coldWriteFailures={ColdWriteFailures}";
    }

    /// <summary>配置只读视图（含 key 原文，供本机界面回填；Status/账本/日志不含 key）。</summary>
    public GateConfigView GetConfig()
        => new(Upstream, UpstreamProvider, AuthState, _options.ConfigPath, _dataRoot, _options.UpstreamTimeoutSec,
            GateSecrets.Fingerprint(UpstreamApiKey), UpstreamApiKey);

    /// <summary>保存并热应用配置（先校验/写盘，成功后才改运行时面；失败不改变运行时面）。</summary>
    public string SetConfig(GateConfigUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (update.Upstream is not null && !IsAbsoluteHttpUrl(update.Upstream))
        {
            return $"已拒绝：upstream 必须为绝对 http/https URL（收到 '{update.Upstream}'）";
        }

        var path = GateDataPaths.ResolveWritableConfigPath(_dataRoot);
        try
        {
            GateConfigFile.SavePartial(path, update.Upstream, update.ApiKey, update.ClearApiKey, update.UpstreamProvider);
        }
        catch (Exception ex)
        {
            return $"写入失败：{ex.Message}";
        }

        ApplyConfig(update);
        return $"已保存 | config={path} | auth={AuthState.Wire()} | upstream={Upstream}";
    }

    /// <summary>运行时面单写入口（阈值/端口仍取启动值：改动需重启）。</summary>
    public void ApplyConfig(GateConfigUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        ApplyRuntime(update.Upstream, update.UpstreamProvider, update.ApiKey, update.ClearApiKey, replaceMissing: false);
        _apiRegistry.UpdateLegacy(Upstream, UpstreamProvider, UpstreamApiKey);
    }

    /// <summary>
    /// 整份声明重载（配置文件变更时）：文件是唯一真源 ⇒ 字段被删即清除（key/provider 移除后立刻失效）。
    /// 额度/速率/阈值进入可替换 GateOptions 快照并即时生效；listen/upstreamTimeoutSec/ringSize/maxPending/
    /// storeBody/previewChars/定价表仍是启动快照。
    /// </summary>
    public void ReloadConfig(GateConfigFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var current = Options;
        var reloaded = file.ToOptions(
            current.ConfigPath ?? string.Empty,
            modeOverride: current.Mode,
            listenOverride: current.Listen,
            upstreamOverride: file.Upstream,
            dataRootOverride: current.DataRoot);
        reloaded = reloaded with
        {
            Listen = current.Listen,
            UpstreamTimeoutSec = current.UpstreamTimeoutSec,
            RingSize = current.RingSize,
            MaxPending = current.MaxPending,
            StoreBody = current.StoreBody,
            PreviewChars = current.PreviewChars,
            ConfigPath = current.ConfigPath,
            DataRoot = current.DataRoot,
            Mode = current.Mode,
        };
        ApplyRuntime(file.Upstream, file.UpstreamProvider, file.EffectiveApiKey, clearApiKey: false, replaceMissing: true);
        reloaded = reloaded with
        {
            Upstream = Upstream,
            UpstreamProvider = UpstreamProvider,
            UpstreamApiKey = UpstreamApiKey,
        };
        Volatile.Write(ref _options, reloaded);
        _apiRegistry.UpdateLegacy(Upstream, UpstreamProvider, UpstreamApiKey);
    }

    private void ApplyRuntime(
        string? upstream, string? provider, string? apiKey, bool clearApiKey, bool replaceMissing)
    {
        if (!string.IsNullOrWhiteSpace(upstream))
        {
            Volatile.Write(ref _upstream, NormalizeUpstream(upstream));
        }

        if (replaceMissing || !string.IsNullOrWhiteSpace(provider))
        {
            Volatile.Write(ref _upstreamProvider, string.IsNullOrWhiteSpace(provider) ? null : provider.Trim());
        }

        if (clearApiKey)
        {
            Volatile.Write(ref _apiKey, null);
        }
        else if (!string.IsNullOrWhiteSpace(apiKey))
        {
            Volatile.Write(ref _apiKey, apiKey);
        }
        else if (replaceMissing)
        {
            Volatile.Write(ref _apiKey, null);
        }
    }

    private static string NormalizeUpstream(string upstream)
    {
        var text = upstream.Trim();
        return text.EndsWith('/') ? text.TrimEnd('/') : text;
    }

    /// <summary>绝对 http/https URL 判据（结构事实：scheme + host 非空）。</summary>
    internal static bool IsAbsoluteHttpUrl(string? value)
        => Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
           && !string.IsNullOrWhiteSpace(uri.Host);

    public string SetMode(string mode)
    {
        if (!GateModes.IsValid(mode))
        {
            return $"非法模式：{mode}（可用 enforce/manual/off）";
        }

        Volatile.Write(ref _mode, mode);
        return $"模式已切换：{mode}";
    }

    public string Halt(string? reason)
    {
        var text = string.IsNullOrWhiteSpace(reason) ? "未提供原因" : reason!.Trim();
        var already = Halted;
        Volatile.Write(ref _halted, true);
        _haltReason = text;
        if (!already)
        {
            _ = AppendEventSafeAsync(new GateEvent("GateHalted", _time.GetUtcNow(), text, Mode));
        }

        return $"已 Halt：{text}";
    }

    public string Resume()
    {
        var wasHalted = Halted;
        Volatile.Write(ref _halted, false);
        _haltReason = null;
        if (wasHalted)
        {
            _ = AppendEventSafeAsync(new GateEvent("GateResumed", _time.GetUtcNow(), null, Mode));
        }

        return "已 Resume（不清账）";
    }

    public bool TryApprove(string callId, out string message)
    {
        if (_pending.Get(callId) is null)
        {
            message = $"未找到待审批调用：{callId}";
            return false;
        }

        _pending.TryResolve(callId, GateDecision.Allow, DecidedBy.Manual, null, "人工放行");
        message = $"已放行：{callId}";
        return true;
    }

    public bool TryDeny(string callId, string? reason, out string message)
    {
        if (_pending.Get(callId) is null)
        {
            message = $"未找到待审批调用：{callId}";
            return false;
        }

        var text = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim();
        _pending.TryResolve(callId, GateDecision.Deny, DecidedBy.Manual, ReasonCodes.DenyManual, text);
        message = $"已拒绝：{callId}" + (text is null ? string.Empty : $"（{text}）");
        return true;
    }
    // ================= 读面 =================

    /// <summary>
    /// 配额快照：每次使用（useKey）额度为唯一阻断依据；今日 token/成本仅观测展示。
    /// 无 task/run/session 上下文时 UseTokensUsed/UseTokensRemaining 为 null（不伪装成全局可用额度）。
    /// </summary>
    public GateQuotaView SnapshotQuota(string? taskKey = null, string? sessionId = null, string? identitySource = null, string? runId = null)
    {
        var options = Options;
        var stats = SnapshotStats();
        var today = _time.GetLocalNow().Date;
        var spans = AllSpans();
        var unknownCallIds = new List<string>();
        var hasUseContext = !string.IsNullOrWhiteSpace(taskKey)
                            || !string.IsNullOrWhiteSpace(runId)
                            || !string.IsNullOrWhiteSpace(sessionId);
        var useKey = !string.IsNullOrWhiteSpace(taskKey) ? taskKey!.Trim()
            : !string.IsNullOrWhiteSpace(runId) ? runId!.Trim()
            : !string.IsNullOrWhiteSpace(sessionId) ? sessionId!.Trim() : null;
        long tokenTotal = 0;
        var hasUseTokens = false;
        decimal costTotal = 0;
        var hasUseCost = false;
        foreach (var span in spans)
        {
            if (span.Decision == GateDecision.Allow
                && span.StartedAt.ToLocalTime().Date == today
                && (!span.CostAmount.HasValue || span.CostSource == CostSource.Unknown)
                && !string.IsNullOrWhiteSpace(span.CallId)
                && unknownCallIds.Count < 200)
            {
                unknownCallIds.Add(span.CallId);
            }

            if (!hasUseContext || span.Decision != GateDecision.Allow) continue;
            var spanUse = CallCapture.ResolveUseKey(span.TaskKey, span.RunId, span.SessionId, span.ClientId);
            if (!string.Equals(spanUse, useKey, StringComparison.Ordinal)) continue;
            if (span.TokenIn.HasValue && span.TokenOut.HasValue)
            {
                tokenTotal += span.TokenIn.Value + span.TokenOut.Value;
                hasUseTokens = true;
            }

            if (span.CostAmount.HasValue && span.CostSource != CostSource.Unknown)
            {
                costTotal += span.CostAmount.Value;
                hasUseCost = true;
            }
        }

        long? useTokensUsed = hasUseContext ? (hasUseTokens ? tokenTotal : 0L) : null;
        decimal? useCostUsed = hasUseContext ? (hasUseCost ? costTotal : 0m) : null;
        var useTokensRemaining = useTokensUsed.HasValue && options.UseTokens > 0
            ? Math.Max(0L, options.UseTokens - useTokensUsed.Value)
            : (long?)null;
        var useCostRemaining = useCostUsed.HasValue && options.UseCostUsd > 0
            ? Math.Max(0m, options.UseCostUsd - useCostUsed.Value)
            : (decimal?)null;
        var resolvedSource = !hasUseContext
            ? null
            : !string.IsNullOrWhiteSpace(identitySource)
                ? identitySource
                : !string.IsNullOrWhiteSpace(taskKey) ? "taskKey"
                : !string.IsNullOrWhiteSpace(runId) ? "runId"
                : !string.IsNullOrWhiteSpace(sessionId) ? "sessionId" : null;

        var todayTokensUsed = stats.Tokens;
        var todayCostsUsed = stats.Costs;
        var remainingDailyTokens = options.DailyTokens > 0
            ? Math.Max(0L, options.DailyTokens - (todayTokensUsed ?? 0L))
            : 0L;
        var remainingDailyCost = options.DailyCostUsd > 0
            ? Math.Max(0m, options.DailyCostUsd - (todayCostsUsed ?? 0m))
            : 0m;
        return new GateQuotaView(
            Day: stats.Day,
            Mode: Mode,
            Halted: Halted,
            HaltReason: HaltReason,
            CallsPerMinute: options.CallsPerMinute,
            DailyTokensLimit: options.DailyTokens,
            DailyTokensUsed: todayTokensUsed,
            RemainingDailyTokens: remainingDailyTokens,
            DailyCostUsdLimit: options.DailyCostUsd,
            DailyCostUsdUsed: todayCostsUsed,
            RemainingDailyCostUsd: remainingDailyCost,
            SessionCostUsdLimit: options.SessionCostUsd,
            TaskCostUsdLimit: options.UseCostUsd,
            Pending: stats.Pending,
            UnknownCosts: stats.UnknownCosts,
            TaskTokensLimit: options.UseTokens,
            TaskTokensUsed: useTokensUsed,
            Auth: AuthState.Wire(),
            Upstream: Upstream,
            UnknownCostCallIds: unknownCallIds,
            IdentitySource: resolvedSource,
            TaskKey: taskKey,
            TaskTokensRemaining: useTokensRemaining,
            TaskCostUsdUsed: useCostUsed,
            TaskCostUsdRemaining: useCostRemaining,
            RunId: runId,
            UseTokensLimit: options.UseTokens,
            UseTokensUsed: useTokensUsed,
            UseTokensRemaining: useTokensRemaining,
            UseCostUsdLimit: options.UseCostUsd,
            UseCostUsdUsed: useCostUsed,
            UseCostUsdRemaining: useCostRemaining,
            TodayTokensUsed: todayTokensUsed,
            TodayCostUsdUsed: todayCostsUsed,
            UseKeyRequired: options.UseKeyRequired);
    }

    public GateStats SnapshotStats()
    {
        var today = _time.GetLocalNow().Date;
        var spans = AllSpans()
            .Where(s => s.StartedAt.ToLocalTime().Date == today)
            .ToList();

        var success = spans.Count(s => s.Decision == GateDecision.Allow && s.StatusCode is >= 200 and < 300);
        var failure = spans.Count(s => s.Decision == GateDecision.Allow && s.StatusCode >= 400);
        var denied = spans.Count(s => s.Decision == GateDecision.Deny);

        long tokenTotal = 0;
        var hasTokens = false;
        decimal costTotal = 0;
        var hasCosts = false;
        var unknown = 0;
        foreach (var span in spans)
        {
            if (span.Decision == GateDecision.Allow && span.TokenIn.HasValue && span.TokenOut.HasValue)
            {
                tokenTotal += span.TokenIn.Value + span.TokenOut.Value;
                hasTokens = true;
            }

            if (span.Decision == GateDecision.Allow && span.CostAmount.HasValue && span.CostSource != CostSource.Unknown)
            {
                costTotal += span.CostAmount.Value;
                hasCosts = true;
            }
            else if (span.Decision == GateDecision.Allow)
            {
                unknown++;
            }
        }

        var top = spans
            .Where(s => !string.IsNullOrEmpty(s.RequestFingerprint))
            .GroupBy(s => s.RequestFingerprint, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();

        var byCallKind = spans
            .GroupBy(s => string.IsNullOrWhiteSpace(s.CallKind) ? "unknown" : s.CallKind!, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    long kindTokens = 0;
                    var hasKindTokens = false;
                    decimal kindCost = 0;
                    var hasKindCost = false;
                    var kindUnknown = 0;
                    foreach (var span in g)
                    {
                        if (span.Decision == GateDecision.Allow && span.TokenIn.HasValue && span.TokenOut.HasValue)
                        {
                            kindTokens += span.TokenIn.Value + span.TokenOut.Value;
                            hasKindTokens = true;
                        }
                        if (span.Decision == GateDecision.Allow && span.CostAmount.HasValue && span.CostSource != CostSource.Unknown)
                        {
                            kindCost += span.CostAmount.Value;
                            hasKindCost = true;
                        }
                        else if (span.Decision == GateDecision.Allow)
                        {
                            kindUnknown++;
                        }
                    }
                    return new GateCallKindStat(g.Count(), hasKindTokens ? kindTokens : null,
                        hasKindCost ? kindCost : null, kindUnknown);
                },
                StringComparer.Ordinal);

        return new GateStats(
            Day: today.ToString("yyyy-MM-dd"),
            Calls: spans.Count,
            Success: success,
            Failure: failure,
            Denied: denied,
            Pending: _pending.Count,
            Tokens: hasTokens ? tokenTotal : null,
            Costs: hasCosts ? costTotal : null,
            UnknownCosts: unknown,
            Dropped: _buffer.Dropped,
            TopFingerprint: top is null ? null : top.Key,
            TopFingerprintCount: top?.Count() ?? 0)
        {
            ByCallKind = byCallKind,
        };
    }

    public IReadOnlyList<LlmCallSpan> SnapshotCalls(string? filter, int take)
    {
        IEnumerable<LlmCallSpan> query = AllSpans().Reverse();
        if (!string.IsNullOrWhiteSpace(filter))
        {
            var needle = filter.Trim();
            query = query.Where(s => Matches(s, needle));
        }

        return query.Take(take <= 0 ? 200 : take).ToList();
    }

    public IReadOnlyList<PendingView> SnapshotPending()
        => _pending.Snapshot().Select(p => p.ToView()).ToList();

    public LlmCallSpan? Find(string callId)
    {
        var hot = _buffer.Find(callId);
        if (hot is not null) return hot;
        return _restoredSpans.FirstOrDefault(s => string.Equals(s.CallId, callId, StringComparison.Ordinal));
    }

    // ================= 内部 =================

    private IReadOnlyList<LlmCallSpan> AllSpans()
    {
        var hot = _buffer.Snapshot();
        if (_restoredSpans.Count == 0)
        {
            return hot;
        }

        var all = new List<LlmCallSpan>(_restoredSpans.Count + hot.Count);
        all.AddRange(_restoredSpans);
        all.AddRange(hot);
        return all;
    }

    private void RestoreRecentFromSink()
    {
        try
        {
            var now = _time.GetLocalNow();
            foreach (var span in _sink.ReadRecentCalls(now, RestoreRecentDays))
            {
                _restoredSpans.Add(span);
            }
        }
        catch
        {
            // 恢复失败不阻断 gate 启动；冷写失败/统计仍可见。
        }
    }

    private (decimal? Session, decimal? UseCost, long? UseTokens, decimal? RunCost, long? RunTokens, int Unknown) CollectCosts(CallCapture capture)
    {
        var today = _time.GetLocalNow().Date;
        decimal session = 0m, useCost = 0m, runCost = 0m;
        long useTokens = 0L, runTokens = 0L;
        var hasSession = !string.IsNullOrWhiteSpace(capture.SessionId);
        var hasRun = !string.IsNullOrWhiteSpace(capture.RunId);
        var hasUseTokens = false;
        var hasUseCost = false;
        var hasRunCost = false;
        var hasRunTokens = false;
        var unknown = 0;

        foreach (var span in AllSpans())
        {
            if (span.Decision != GateDecision.Allow)
            {
                continue;
            }

            var spanDate = span.StartedAt.ToLocalTime().Date;
            if (span.CostAmount.HasValue && span.CostSource != CostSource.Unknown)
            {
                var amount = span.CostAmount.Value;
                if (hasSession && string.Equals(span.SessionId, capture.SessionId, StringComparison.Ordinal))
                {
                    session += amount;
                }

                var spanUse = CallCapture.ResolveUseKey(span.TaskKey, span.RunId, span.SessionId, span.ClientId);
                if (string.Equals(spanUse, capture.UseKeyResolved, StringComparison.Ordinal))
                {
                    useCost += amount;
                    hasUseCost = true;
                }

                if (hasRun && string.Equals(span.RunId, capture.RunId, StringComparison.Ordinal))
                {
                    runCost += amount;
                    hasRunCost = true;
                }
            }
            else if (spanDate == today)
            {
                unknown++;
            }

            if (span.TokenIn.HasValue && span.TokenOut.HasValue)
            {
                var spanUse = CallCapture.ResolveUseKey(span.TaskKey, span.RunId, span.SessionId, span.ClientId);
                if (string.Equals(spanUse, capture.UseKeyResolved, StringComparison.Ordinal))
                {
                    useTokens += span.TokenIn.Value + span.TokenOut.Value;
                    hasUseTokens = true;
                }

                if (hasRun && string.Equals(span.RunId, capture.RunId, StringComparison.Ordinal))
                {
                    runTokens += span.TokenIn.Value + span.TokenOut.Value;
                    hasRunTokens = true;
                }
            }
        }

        return (hasSession ? session : null,
            hasUseCost ? useCost : 0m,
            hasUseTokens ? useTokens : null,
            hasRunCost ? runCost : 0m,
            hasRunTokens ? runTokens : null,
            unknown);
    }

    private static bool Matches(LlmCallSpan span, string needle)
    {
        static bool Has(string? value, string term)
            => !string.IsNullOrEmpty(value) && value!.Contains(term, StringComparison.OrdinalIgnoreCase);

        return Has(span.CallId, needle)
            || Has(span.SessionId, needle)
            || Has(span.TaskKey, needle)
            || Has(span.ClientId, needle)
            || Has(span.Caller, needle)
            || Has(span.CallKind, needle)
            || Has(span.ModelRequest, needle)
            || Has(span.ModelResponse, needle)
            || Has(span.RequestFingerprint, needle)
            || Has(span.RuleId, needle)
            || Has(span.ReasonCode, needle);
    }

    private string? Preview(string body)
    {
        if (!_options.StoreBody || string.IsNullOrEmpty(body))
        {
            return null;
        }

        var limit = Math.Max(16, _options.PreviewChars);
        return body.Length <= limit ? body : body[..limit];
    }

    private sealed class ApiRuntime
    {
        public object Sync { get; } = new();
        public Queue<DateTimeOffset> CallTimes { get; } = new();
        public int ConsecutiveFailures { get; set; }
        public DateTimeOffset? OpenUntil { get; set; }
        public string? CircuitReason { get; set; }
        public string? LastError { get; set; }
        public int InFlight { get; set; }
    }

    private async Task AppendEventSafeAsync(GateEvent evt)
    {
        try
        {
            await _sink.AppendEventAsync(evt).ConfigureAwait(false);
        }
        catch
        {
            Interlocked.Increment(ref _coldWriteFailures);
        }
    }
}
