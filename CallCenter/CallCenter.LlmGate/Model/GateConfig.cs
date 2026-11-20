namespace CallCenter.LlmGate.Model;

/// <summary>配置只读视图（无 key 值；鉴权出口仅 configured/none，另给不可逆指纹供界面核对）。</summary>
public sealed record GateConfigView(
    string Upstream,
    string? UpstreamProvider,
    GateAuthState AuthState,
    string? ConfigPath,
    string? DataRoot,
    int UpstreamTimeoutSec,
    string? KeyFingerprint = null);

/// <summary>配置更新（null = 不改该字段；<see cref="ClearApiKey"/> = 显式清空）。</summary>
public sealed record GateConfigUpdate(
    string? Upstream = null,
    string? ApiKey = null,
    bool ClearApiKey = false,
    string? UpstreamProvider = null);
