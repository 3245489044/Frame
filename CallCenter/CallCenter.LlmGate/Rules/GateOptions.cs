namespace CallCenter.LlmGate.Rules;

/// <summary>门配置（阈值单源；落 <c>Config/llm-gate/gate.json</c>，代码内不散落常量）。</summary>
public sealed record GateOptions
{
    public string Mode { get; init; } = "enforce";
    public string Listen { get; init; } = "http://127.0.0.1:8790";
    public string Upstream { get; init; } = "https://api.deepseek.com";

    /// <summary>真实上游 key（仅来自可写覆盖层）；空 = 不注入（透传客户端 Authorization）。</summary>
    public string? UpstreamApiKey { get; init; }

    /// <summary>定价映射 provider；缺省按 upstream 主机推断。</summary>
    public string? UpstreamProvider { get; init; }

    public int MaxHop { get; init; } = 8;
    public int LoopRepeat { get; init; } = 6;
    public int LoopWindowSec { get; init; } = 60;
    public int CallsPerMinute { get; init; } = 60;
    public decimal SessionCostUsd { get; init; } = 4.00m;

    /// <summary>每次使用（useKey）累计 token 上限；0 = 关闭。</summary>
    public long UseTokens { get; init; } = 2_000_000;

    /// <summary>每次使用（useKey）累计成本上限（USD）；0 = 关闭。</summary>
    public decimal UseCostUsd { get; init; } = 1.00m;

    /// <summary>严格模式：要求显式 taskKey/runId/sessionId，拒绝 clientId-fallback 合桶。</summary>
    public bool UseKeyRequired { get; init; } = true;

    /// <summary>deprecated：仅用于旧契约观测输出，不参与阻断。</summary>
    public decimal DailyCostUsd { get; init; }

    /// <summary>deprecated：仅用于旧契约观测输出，不参与阻断。</summary>
    public long DailyTokens { get; init; }

    public decimal HoldCostUsd { get; init; } = 0.02m;
    public bool HoldUnknownModel { get; init; } = true;

    public int HoldTimeoutMs { get; init; } = 300_000;
    public int MaxPending { get; init; } = 32;
    public int RingSize { get; init; } = 2000;
    /// <summary>上游请求超时（秒）；0/负 ⇒ 不限。超时 → 504 LG_UPSTREAM_TIMEOUT。</summary>
    public int UpstreamTimeoutSec { get; init; } = 120;
    public bool StoreBody { get; init; }
    public int PreviewChars { get; init; } = 200;
    public string? DataRoot { get; init; }
    public string? ConfigPath { get; init; }
}
