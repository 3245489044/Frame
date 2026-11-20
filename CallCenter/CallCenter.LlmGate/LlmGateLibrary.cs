using CallCenter.LlmGate.Control;
using CallCenter.LlmGate.Formatting;
using CallCenter.LlmGate.Ledger;
using CallCenter.LlmGate.Model;
using CallCenter.LlmGate.Ports;
using CallCenter.LlmGate.Rules;
using CommandFramework.Abstractions;
using Modules.Registry;
using TConfig;

namespace CallCenter.LlmGate;

/// <summary>
/// LlmGate 窗口函数库（JSON UI 唯一绑定面）。
/// 经端口取服务：同进程静态槽优先，否则回退 <c>http://127.0.0.1:8790</c> 的 /api/gate/*；
/// 未装配/连接失败一律回写友好文本，不向 UI 线程抛异常。
/// </summary>
[FunctionLibrary]
public static class LlmGateLibrary
{
    public static void RegisterAll(ITrConfigRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Register("LlmGate_Status", (Func<string>)(() => WithControl(c => c.Status())),
            "LlmGate 状态（mode/listen/upstream/halted/uptime/配置路径）");

        registry.Register("LlmGate_Stats", (Func<string>)(() => FormatStats()),
            "LlmGate 当日统计（调用/成本/未知/拒绝/待审批/丢弃）");

        registry.Register("LlmGate_Calls", (Func<string?, ListData>)(filter => Calls(filter)),
            "LlmGate 调用流水（单列文本；filter 匹配 id/会话/任务/模型/指纹）");

        registry.Register("LlmGate_Pending", (Func<ListData>)(() => Pending()),
            "LlmGate 待审批列表（单列文本）");

        registry.Register("LlmGate_Detail", (Func<string, string>)(selected => Detail(selected)),
            "LlmGate 调用详情（请求/响应/用量/成本/裁决/指纹/时间线）");

        registry.Register("LlmGate_Approve", (Func<string, ListData>)(selected =>
        {
            var callId = LlmCallFormatter.ParseCallId(selected);
            if (callId is not null)
            {
                WithControl(c =>
                {
                    c.TryApprove(callId, out _);
                    return string.Empty;
                });
            }

            return Pending();
        }), "放行选中待审批调用（DecidedBy=manual）");

        registry.Register("LlmGate_Deny", (Func<string, string?, ListData>)((selected, reason) =>
        {
            var callId = LlmCallFormatter.ParseCallId(selected);
            if (callId is not null)
            {
                WithControl(c =>
                {
                    c.TryDeny(callId, reason, out _);
                    return string.Empty;
                });
            }

            return Pending();
        }), "拒绝选中待审批调用（403 + LG_DENY_MANUAL）");

        registry.Register("LlmGate_Halt", (Func<string?, string>)(reason => WithControl(c => c.Halt(reason))),
            "kill switch：立即拦截全部请求（503）");

        registry.Register("LlmGate_Resume", (Func<string>)(() => WithControl(c => c.Resume())),
            "解除 Halt（不清账）");

        registry.Register("LlmGate_SetMode", (Func<string, string>)(mode => WithControl(c => c.SetMode(mode))),
            "切换模式（enforce/manual/off；非法值不改状态）");

        registry.Register("LlmGate_ConfigGet", (Func<string>)(() => ConfigGet()),
            "上游/鉴权配置只读视图（含 auth=configured|none；不含 key 值）");

        registry.Register("LlmGate_UpstreamGet", (Func<string>)(() => UpstreamGet()),
            "当前生效 upstream（供输入框回填）");

        registry.Register("LlmGate_ProviderGet", (Func<string>)(() => ProviderGet()),
            "当前生效 provider（供下拉框回填；未配置返回空串，由界面声明默认值兜底）");

        registry.Register("LlmGate_ConfigSet", (Func<string, string, string, string>)((upstream, apiKey, provider) =>
        {
            if (!string.IsNullOrWhiteSpace(upstream) && !GateCore.IsAbsoluteHttpUrl(upstream))
            {
                return $"已拒绝：upstream 必须为绝对 http/https URL（收到 '{upstream}'）";
            }

            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Control is not null)
            {
                try
                {
                    var message = ports.Control.SetConfig(new GateConfigUpdate(upstream, apiKey, ClearApiKey: false, provider));
                    var fingerprint = GateSecrets.Fingerprint(apiKey);
                    return fingerprint is null ? message : message + $" | keyfp={fingerprint}";
                }
                catch (Exception ex) when (IsGateUnreachable(ex))
                {
                    // gate 未运行：落到覆盖层，下次启动生效（回执明说，不冒充在线生效）。
                }
                catch (Exception ex)
                {
                    return $"已拒绝：{ex.Message}";
                }
            }

            return SaveOffline(upstream, apiKey, clearApiKey: false, provider: provider);
        }), "保存上游/key/provider（在线即时生效；gate 未运行时写入覆盖层，重启后生效；空串=不改该字段）");

        registry.Register("LlmGate_ConfigClearKey", (Func<string>)(() =>
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Control is not null)
            {
                try
                {
                    return ports.Control.SetConfig(new GateConfigUpdate(ClearApiKey: true));
                }
                catch (Exception ex) when (IsGateUnreachable(ex))
                {
                    // gate 未运行：落到覆盖层，下次启动生效。
                }
                catch (Exception ex)
                {
                    return $"已拒绝：{ex.Message}";
                }
            }

            return SaveOffline(upstream: null, apiKey: null, clearApiKey: true, provider: null);
        }), "清除上游 key（在线即时生效；gate 未运行时写入覆盖层；此后按客户端 Authorization 透传）");
    }

    // ---- 实现 ----

    /// <summary>gate 连接级失败（未启动/不可达）判据：无 HTTP 状态码、底层 Socket 错误或请求超时。
    /// 有状态码的失败（403/500）属 gate 明确拒绝，不得改写成「已保存」。超时视为不可达：
    /// <see cref="LlmGateHttpPorts"/> 只用固定超时、不接调用方令牌，故此处 TaskCanceled 只可能来自超时。</summary>
    private static bool IsGateUnreachable(Exception ex)
        => ex is HttpRequestException { StatusCode: null }
           || ex is TaskCanceledException
           || ex is System.Net.Sockets.SocketException
           || ex.InnerException is System.Net.Sockets.SocketException;

    /// <summary>gate 未运行时的配置视图：读生效声明文件（覆盖层优先，回退仓库默认），标注 source=file。</summary>
    private static string ConfigFromFile(string note)
    {
        var path = GateDataPaths.ResolveConfigPath();
        var config = GateConfigFile.Load(path);
        var auth = string.IsNullOrWhiteSpace(config.UpstreamApiKey) ? "none" : "configured";
        var fingerprint = GateSecrets.Fingerprint(config.UpstreamApiKey) ?? "未知";
        return $"source=file | upstream={config.Upstream} | auth={auth} | keyfp={fingerprint}"
            + $" | provider={config.UpstreamProvider ?? "(按主机推断)"}"
            + $" | config={path}"
            + $" | dataRoot={config.DataRoot ?? "(默认)"}"
            + $" | upstreamTimeoutSec={config.UpstreamTimeoutSec}"
            + $" | note={note}";
    }

    /// <summary>离线保存：写原语仍是 <see cref="GateConfigFile.SavePartial"/>（与 gate 在线路径同源，不新增存储）。</summary>
    private static string SaveOffline(string? upstream, string? apiKey, bool clearApiKey, string? provider)
    {
        var path = GateDataPaths.ResolveWritableConfigPath();
        try
        {
            var config = GateConfigFile.SavePartial(path, upstream, apiKey, clearApiKey, provider);
            var auth = string.IsNullOrWhiteSpace(config.UpstreamApiKey) ? "none" : "configured";
            var fingerprint = GateSecrets.Fingerprint(config.UpstreamApiKey) ?? "未知";
            return $"已保存（gate 未运行，重启 gate 后生效） | config={path} | auth={auth} | keyfp={fingerprint} | upstream={config.Upstream}";
        }
        catch (Exception ex)
        {
            return $"写入失败：{ex.Message}";
        }
    }

    private static string ConfigGet()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Control is null)
            {
                return ports.Message ?? NotBound();
            }

            var view = ports.Control.GetConfig();
            return $"source=gate | upstream={view.Upstream} | auth={view.AuthState.Wire()}"
                + $" | keyfp={view.KeyFingerprint ?? "未知"}"
                + $" | provider={view.UpstreamProvider ?? "(按主机推断)"}"
                + $" | config={view.ConfigPath ?? "(默认)"}"
                + $" | dataRoot={view.DataRoot ?? "(默认)"}"
                + $" | upstreamTimeoutSec={view.UpstreamTimeoutSec}";
        }
        catch (Exception ex) when (IsGateUnreachable(ex))
        {
            return ConfigFromFile("gate 未运行（以下为下次启动生效值）");
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    private static string UpstreamGet()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            return ports.Control is null
                ? ports.Message ?? NotBound()
                : ports.Control.GetConfig().Upstream;
        }
        catch (Exception ex) when (IsGateUnreachable(ex))
        {
            return GateConfigFile.Load(GateDataPaths.ResolveConfigPath()).Upstream;
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    /// <summary>已配置 provider；未配置返回空串（不落默认值——默认值唯一真源在 UI 声明，避免两处漂移）。</summary>
    private static string ProviderGet()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            return ports.Control is null
                ? ports.Message ?? NotBound()
                : ports.Control.GetConfig().UpstreamProvider ?? string.Empty;
        }
        catch (Exception ex) when (IsGateUnreachable(ex))
        {
            return GateConfigFile.Load(GateDataPaths.ResolveConfigPath()).UpstreamProvider ?? string.Empty;
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    private static string FormatStats()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            return ports.Query is null
                ? ports.Message ?? NotBound()
                : LlmCallFormatter.FormatStats(ports.Query.SnapshotStats());
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    private static ListData Calls(string? filter)
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Query is null)
            {
                return ListData.From(new[] { ports.Message ?? NotBound() });
            }

            var spans = ports.Query.SnapshotCalls(filter, 500);
            return spans.Count == 0
                ? ListData.From(new[] { "（无调用记录）" })
                : ListData.From(spans.Select(LlmCallFormatter.FormatCallLine));
        }
        catch (Exception ex)
        {
            return ListData.From(new[] { NotBound(ex) });
        }
    }

    private static ListData Pending()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Query is null)
            {
                return ListData.From(new[] { ports.Message ?? NotBound() });
            }

            var pending = ports.Query.SnapshotPending();
            return pending.Count == 0
                ? ListData.From(new[] { "（无待审批）" })
                : ListData.From(pending.Select(LlmCallFormatter.FormatPendingLine));
        }
        catch (Exception ex)
        {
            return ListData.From(new[] { NotBound(ex) });
        }
    }

    private static string Detail(string? selected)
    {
        var callId = LlmCallFormatter.ParseCallId(selected);
        if (callId is null)
        {
            return "未选择调用";
        }

        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Query is null)
            {
                return ports.Message ?? NotBound();
            }

            var span = ports.Query.Find(callId);
            return span is null ? $"未找到调用：{callId}" : LlmCallFormatter.FormatDetail(span);
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    private static string WithControl(Func<ILlmGateControl, string> action)
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            return ports.Control is null
                ? ports.Message ?? NotBound()
                : action(ports.Control);
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    private static string NotBound(Exception? ex = null)
        => ex is null
            ? $"LlmGate 未装配（无法连接 {LlmGatePorts.RemoteUrl}）"
            : $"LlmGate 未装配（{ex.Message}）";
}
