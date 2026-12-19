using CallCenter.LlmGate.Control;
using CallCenter.LlmGate.Formatting;
using CallCenter.LlmGate.Ledger;
using CallCenter.LlmGate.Api;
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
/// <para>
/// 全部注册为 <c>Func&lt;Task&lt;...&gt;&gt;</c> 异步委托：跨进程 HTTP 端口在网络往返期间会让出线程，
/// 不再让 ECS 分发线程（UI 线程）同步等待 2s（P0：LlmGate 同步 HTTP 冻结 UI）。
/// 同进程 GateCore 的异步面默认实现是 <c>Task.FromResult</c>，语义与耗时不变。
/// </para>
/// </summary>
[FunctionLibrary]
public static class LlmGateLibrary
{
    public static void RegisterAll(ITrConfigRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Register("LlmGate_Status", (Func<Task<string>>)(() => WithControlAsync(c => c.StatusAsync())),
            "LlmGate 状态（mode/listen/upstream/halted/uptime/配置路径）");

        registry.Register("LlmGate_Stats", (Func<Task<string>>)(FormatStatsAsync),
            "LlmGate 当日统计（调用/成本/未知/拒绝/待审批/丢弃）");

        registry.Register("LlmGate_Calls", (Func<string?, Task<ListData>>)(CallsAsync),
            "LlmGate 调用流水（单列文本；filter 匹配 id/会话/任务/模型/指纹）");

        registry.Register("LlmGate_Pending", (Func<Task<ListData>>)(PendingAsync),
            "LlmGate 待审批列表（单列文本）");

        registry.Register("LlmGate_Detail", (Func<string, Task<string>>)(DetailAsync),
            "LlmGate 调用详情（请求/响应/用量/成本/裁决/指纹/时间线）");

        registry.Register("LlmGate_Approve", (Func<string, Task<ListData>>)(async selected =>
        {
            var callId = LlmCallFormatter.ParseCallId(selected);
            if (callId is not null)
            {
                await WithControlAsync(async c =>
                {
                    await c.TryApproveAsync(callId).ConfigureAwait(false);
                    return string.Empty;
                }).ConfigureAwait(false);
            }

            return await PendingAsync().ConfigureAwait(false);
        }), "放行选中待审批调用（DecidedBy=manual）");

        registry.Register("LlmGate_Deny", (Func<string, string?, Task<ListData>>)(async (selected, reason) =>
        {
            var callId = LlmCallFormatter.ParseCallId(selected);
            if (callId is not null)
            {
                await WithControlAsync(async c =>
                {
                    await c.TryDenyAsync(callId, reason).ConfigureAwait(false);
                    return string.Empty;
                }).ConfigureAwait(false);
            }

            return await PendingAsync().ConfigureAwait(false);
        }), "拒绝选中待审批调用（403 + LG_DENY_MANUAL）");

        registry.Register("LlmGate_Halt", (Func<string?, Task<string>>)(reason => WithControlAsync(c => c.HaltAsync(reason))),
            "kill switch：立即拦截全部请求（503）");

        registry.Register("LlmGate_Resume", (Func<Task<string>>)(() => WithControlAsync(c => c.ResumeAsync())),
            "解除 Halt（不清账）");

        registry.Register("LlmGate_SetMode", (Func<string, Task<string>>)(mode => WithControlAsync(c => c.SetModeAsync(mode))),
            "切换模式（enforce/manual/off；非法值不改状态）");

        registry.Register("LlmGate_ConfigGet", (Func<Task<string>>)(ConfigGetAsync),
            "上游/鉴权配置只读视图（含 auth=configured|none；不含 key 值）");

        registry.Register("LlmGate_UpstreamGet", (Func<Task<string>>)(UpstreamGetAsync),
            "当前生效 upstream（供输入框回填）");

        registry.Register("LlmGate_ApiKeyGet", (Func<Task<string>>)(ApiKeyGetAsync),
            "已存上游 key 原文（开窗回填输入框；gate 未运行时读生效声明文件）");

        registry.Register("LlmGate_ProviderGet", (Func<Task<string>>)(ProviderGetAsync),
            "当前生效 provider（供下拉框回填；未配置返回空串，由界面声明默认值兜底）");

        registry.Register("LlmGate_ConfigSet",
            (Func<string, string, string, Task<string>>)((upstream, apiKey, provider) =>
                ConfigSetAsync(upstream, apiKey, provider)),
            "保存上游/key/provider（在线即时生效；gate 未运行时写入覆盖层，重启后生效；空串=不改该字段）");

        registry.Register("LlmGate_ConfigRows", (Func<TableData>)(ConfigRows),
            "已存 key 表格行（#id | provider | upstream | apiKey | 生效；单列结构化表格，直接写 listview）");

        registry.Register("LlmGate_ConfigActivate", (Func<string?, TableData>)(ConfigActivate),
            "把选中的 key 设为生效（写 gate.json，gate 热重载生效）");

        registry.Register("LlmGate_ConfigDelete", (Func<string?, TableData>)(ConfigDelete),
            "删除选中的 key（写 gate.json；删的是生效项则 auth=none，不自动改选）");

        registry.Register("LlmGate_ConfigClearKey", (Func<Task<string>>)(ConfigClearKeyAsync),
            "删除上游 key（成功返回空串 ⇒ 界面输入框一并清空；gate 未运行时写覆盖层；失败返回原因）");

        registry.Register("LlmGate_Apis", (Func<Task<ListData>>)(ApisAsync),
            "多 API 列表（apiId/state/provider/baseUrl/keyFingerprint/priority）");

        registry.Register("LlmGate_ApiStats", (Func<string, Task<string>>)(ApiStatsAsync),
            "单 API 当日统计与健康（calls/tokens/costs/latency/circuit）");

        registry.Register("LlmGate_ApiSetState", (Func<string, string, Task<string>>)((apiId, state) =>
                WithControlAsync(c => Task.FromResult(c.SetApiState(apiId, state)))),
            "单 API 状态切换（enabled/disabled/draining）");

        registry.Register("LlmGate_ApiRotateKey", (Func<string, string, Task<string>>)((apiId, apiKey) =>
                WithControlAsync(c => Task.FromResult(c.RotateApiKey(apiId, apiKey)))),
            "单 API 密钥轮换（仅传 key；返回 fingerprint，不回显原文）");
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
        var auth = string.IsNullOrWhiteSpace(config.EffectiveApiKey) ? "none" : "configured";
        var fingerprint = GateSecrets.Fingerprint(config.EffectiveApiKey) ?? "未知";
        return $"source=file | upstream={config.Upstream} | auth={auth} | apiKey={KeyText(config.EffectiveApiKey)} | keyfp={fingerprint}"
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
            var auth = string.IsNullOrWhiteSpace(config.EffectiveApiKey) ? "none" : "configured";
            var fingerprint = GateSecrets.Fingerprint(config.EffectiveApiKey) ?? "未知";
            return $"已保存（gate 未运行，重启 gate 后生效） | config={path} | auth={auth} | apiKey={KeyText(config.EffectiveApiKey)} | keyfp={fingerprint} | upstream={config.Upstream}";
        }
        catch (Exception ex)
        {
            return $"写入失败：{ex.Message}";
        }
    }

    private static async Task<string> ConfigGetAsync()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Control is null)
            {
                return ports.Message ?? NotBound();
            }

            var view = await ports.Control.GetConfigAsync().ConfigureAwait(false);
            return $"source=gate | upstream={view.Upstream} | auth={view.AuthState.Wire()}"
                + $" | apiKey={KeyText(view.ApiKey)}"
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

    private static async Task<string> ConfigSetAsync(string? upstream, string? apiKey, string? provider)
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
                var message = await ports.Control
                    .SetConfigAsync(new GateConfigUpdate(upstream, apiKey, ClearApiKey: false, provider))
                    .ConfigureAwait(false);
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
    }

    /// <summary>
    /// 删除已存 key：成功返回空串（界面绑定到输入框 ⇒ 控件被清空，与磁盘状态一致），
    /// 失败返回原因文本（可见化，不静默）。判据载体 = 写盘/应用路径既有回执前缀「已保存」。
    /// </summary>
    private static async Task<string> ConfigClearKeyAsync()
    {
        var ports = LlmGatePorts.ResolveOrRemote();
        if (ports.Control is not null)
        {
            try
            {
                var message = await ports.Control
                    .SetConfigAsync(new GateConfigUpdate(ClearApiKey: true))
                    .ConfigureAwait(false);
                return Cleared(message);
            }
            catch (Exception ex) when (IsGateUnreachable(ex))
            {
                // gate 未运行：落到覆盖层，下次启动生效。
            }
            catch (Exception ex)
            {
                return $"删除失败：{ex.Message}";
            }
        }

        return Cleared(SaveOffline(upstream: null, apiKey: null, clearApiKey: true, provider: null));
    }

    private static async Task<string> UpstreamGetAsync()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            return ports.Control is null
                ? ports.Message ?? NotBound()
                : (await ports.Control.GetConfigAsync().ConfigureAwait(false)).Upstream;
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

    /// <summary>已存 key 表格：一行一条（生效项标「生效=是」）；无 key 时给一条提示行（不空列表）。
    /// 返回 <see cref="TableData"/>（单列结构化表格）—— 经表格协议写入 listview（行数=1 也重建列表项）；
    /// 不走「单行文本 = 匹配选中项」的默认 Selection 语义，否则只有一条 key 时整表不显示。</summary>
    private static TableData ConfigRows()
    {
        var config = GateConfigFile.Load(GateDataPaths.ResolveConfigPath());
        var active = config.ActiveKeyEntry();
        var rows = config.ApiKeys
            .Select(k => FormatKeyRow(k, active is not null && string.Equals(active.Id, k.Id, StringComparison.Ordinal)))
            .ToList();

        if (config.ApiKeys.Count == 0 && active is not null)
        {
            rows.Add(FormatKeyRow(active, active: true));
        }

        if (rows.Count == 0)
        {
            rows.Add("（无已存 key：上方填 upstream/apiKey 后点「保存配置」新增一条）");
        }

        return TableData.FromRows(rows.Select(r => new[] { r }));
    }

    /// <summary>改选生效 key（遗留单值条目已是生效态，无需改选）。</summary>
    private static TableData ConfigActivate(string? selected)
    {
        var id = ParseKeyId(selected);
        if (id is null || string.Equals(id, GateConfigFile.LegacyKeyId, StringComparison.Ordinal))
        {
            return ConfigRows();
        }

        var state = GateConfigFile.Load(GateDataPaths.ResolveConfigPath());
        if (state.SetActiveKey(id))
        {
            GateConfigFile.SaveState(GateDataPaths.ResolveWritableConfigPath(), state);
        }

        return ConfigRows();
    }

    /// <summary>删除选中 key（删生效项 ⇒ 生效位清空；不自动改选，避免隐式换凭证）。</summary>
    private static TableData ConfigDelete(string? selected)
    {
        var id = ParseKeyId(selected);
        if (id is null)
        {
            return ConfigRows();
        }

        var state = GateConfigFile.Load(GateDataPaths.ResolveConfigPath());
        if (string.Equals(id, GateConfigFile.LegacyKeyId, StringComparison.Ordinal))
        {
            state.UpstreamApiKey = null;
        }
        else if (!state.RemoveKey(id))
        {
            return ConfigRows();
        }

        GateConfigFile.SaveState(GateDataPaths.ResolveWritableConfigPath(), state);
        return ConfigRows();
    }

    private static string FormatKeyRow(GateApiKeyEntry entry, bool active)
        => $"#{entry.Id} | provider={entry.Provider ?? "(未设)"} | upstream={entry.Upstream ?? "(未设)"}"
           + $" | apiKey={KeyText(entry.Key)} | 生效={(active ? "是" : "否")}";

    /// <summary>表格行 → key id（行形态 <c>#id | ...</c>；非法行返回 null，调用方不改状态）。</summary>
    private static string? ParseKeyId(string? selected)
    {
        if (string.IsNullOrWhiteSpace(selected))
        {
            return null;
        }

        var text = selected.Trim();
        if (text.Length < 2 || text[0] != '#')
        {
            return null;
        }

        var end = text.IndexOfAny(new[] { ' ', '|' }, 1);
        var id = end < 0 ? text[1..] : text[1..end];
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }

    /// <summary>已存 key 原文（供界面开窗回填；gate 未运行时读生效声明文件）。</summary>
    private static async Task<string> ApiKeyGetAsync()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            return ports.Control is null
                ? ports.Message ?? NotBound()
                : (await ports.Control.GetConfigAsync().ConfigureAwait(false)).ApiKey ?? string.Empty;
        }
        catch (Exception ex) when (IsGateUnreachable(ex))
        {
            return GateConfigFile.Load(GateDataPaths.ResolveConfigPath()).EffectiveApiKey ?? string.Empty;
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    /// <summary>已配置 provider；未配置返回空串（不落默认值——默认值唯一真源在 UI 声明，避免两处漂移）。</summary>
    private static async Task<string> ProviderGetAsync()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            return ports.Control is null
                ? ports.Message ?? NotBound()
                : (await ports.Control.GetConfigAsync().ConfigureAwait(false)).UpstreamProvider ?? string.Empty;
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

    private static async Task<string> FormatStatsAsync()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Query is null)
            {
                return ports.Message ?? NotBound();
            }

            var stats = await ports.Query.SnapshotStatsAsync().ConfigureAwait(false);
            return LlmCallFormatter.FormatStats(stats);
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    private static async Task<ListData> CallsAsync(string? filter)
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Query is null)
            {
                return ListData.From(new[] { ports.Message ?? NotBound() });
            }

            var spans = await ports.Query.SnapshotCallsAsync(filter, 500).ConfigureAwait(false);
            return spans.Count == 0
                ? ListData.From(new[] { "（无调用记录）" })
                : ListData.From(spans.Select(LlmCallFormatter.FormatCallLine));
        }
        catch (Exception ex)
        {
            return ListData.From(new[] { NotBound(ex) });
        }
    }

    private static async Task<ListData> ApisAsync()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Control is null) return ListData.From(new[] { ports.Message ?? NotBound() });
            var apis = ports.Control.ListApis();
            return apis.Count == 0
                ? ListData.From(new[] { "（无已注册 API）" })
                : ListData.From(apis.Select(a =>
                    $"{a.ApiId} | {a.State} | {a.ProviderFamily}/{a.Protocol} | {a.BaseUrl} | key={a.KeyFingerprint ?? "none"} | prio={a.Priority}"));
        }
        catch (Exception ex)
        {
            return ListData.From(new[] { NotBound(ex) });
        }
    }

    private static async Task<string> ApiStatsAsync(string apiId)
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Query is null) return ports.Message ?? NotBound();
            var stats = ports.Query.GetApiStats(apiId);
            if (stats is null) return $"未找到 API：{apiId}";
            return $"{stats.ApiId} | state={stats.State} | calls={stats.Calls} success={stats.Success} failure={stats.Failure} denied={stats.Denied} "
                + $"| tokens={stats.Tokens?.ToString() ?? "unknown"} | costs={stats.Costs?.ToString("0.######") ?? "unknown"} "
                + $"| latency avg={stats.LatencyMsAvg?.ToString() ?? "-"}ms p50={stats.LatencyMsP50?.ToString() ?? "-"}ms p95={stats.LatencyMsP95?.ToString() ?? "-"}ms "
                + $"| circuit={(stats.CircuitOpen ? "OPEN" : "closed")} failures={stats.ConsecutiveFailures} "
                + $"| key={stats.KeyFingerprint ?? "none"}";
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    private static async Task<ListData> PendingAsync()
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            if (ports.Query is null)
            {
                return ListData.From(new[] { ports.Message ?? NotBound() });
            }

            var pending = await ports.Query.SnapshotPendingAsync().ConfigureAwait(false);
            return pending.Count == 0
                ? ListData.From(new[] { "（无待审批）" })
                : ListData.From(pending.Select(LlmCallFormatter.FormatPendingLine));
        }
        catch (Exception ex)
        {
            return ListData.From(new[] { NotBound(ex) });
        }
    }

    private static async Task<string> DetailAsync(string? selected)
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

            var span = await ports.Query.FindAsync(callId).ConfigureAwait(false);
            return span is null ? $"未找到调用：{callId}" : LlmCallFormatter.FormatDetail(span);
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    private static async Task<string> WithControlAsync(Func<ILlmGateControl, Task<string>> action)
    {
        try
        {
            var ports = LlmGatePorts.ResolveOrRemote();
            return ports.Control is null
                ? ports.Message ?? NotBound()
                : await action(ports.Control).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return NotBound(ex);
        }
    }

    /// <summary>删除 key 的返回值归一：成功 ⇒ 空串（绑定到输入框即清空控件），失败 ⇒ 原因文本（不静默）。</summary>
    private static string Cleared(string message)
        => message.StartsWith("已保存", StringComparison.Ordinal) ? string.Empty : message;

    /// <summary>配置状态行里的 key 出口：原文（本机界面直接显示），未配置给「（未配置）」。</summary>
    private static string KeyText(string? apiKey)
        => string.IsNullOrWhiteSpace(apiKey) ? "（未配置）" : apiKey;

    private static string NotBound(Exception? ex = null)
        => ex is null
            ? $"LlmGate 未装配（无法连接 {LlmGatePorts.RemoteUrl}）"
            : $"LlmGate 未装配（{ex.Message}）";
}
