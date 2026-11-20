namespace CallCenter.LlmGate.Model;

/// <summary>配置只读视图（含 key 原文，供本机界面回填/显示；status/账本/日志仍不含 key）。</summary>
public sealed record GateConfigView(
    string Upstream,
    string? UpstreamProvider,
    GateAuthState AuthState,
    string? ConfigPath,
    string? DataRoot,
    int UpstreamTimeoutSec,
    string? KeyFingerprint = null,
    string? ApiKey = null);

/// <summary>配置更新（null = 不改该字段；<see cref="ClearApiKey"/> = 显式清空）。</summary>
public sealed record GateConfigUpdate(
    string? Upstream = null,
    string? ApiKey = null,
    bool ClearApiKey = false,
    string? UpstreamProvider = null);
