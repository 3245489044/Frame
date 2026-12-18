namespace Modules.Frameworks.BaseContextKernel;

public enum AssetFreshnessState
{
    Fresh = 0,
    Stale = 1,
    Unknown = 2,
}

/// <summary>资产新鲜度策略：由宿主按资产类型/来源注入；内核只做确定性判定。</summary>
public sealed record AssetFreshnessPolicy(
    TimeSpan? MaxAge = null,
    bool RequireSourceDigest = false,
    bool AllowUnknownFreshness = true)
{
    public static readonly AssetFreshnessPolicy Default = new();
}

public sealed record AssetFreshnessDecision(
    AssetFreshnessState State,
    bool Reusable,
    string Reason)
{
    public bool IsFresh => State == AssetFreshnessState.Fresh;
}

/// <summary>
/// 资产新鲜度判定：
/// 1) 当前来源摘要与记录摘要不一致 ⇒ Stale；
/// 2) 超过最大年龄 ⇒ Stale；
/// 3) 缺失来源摘要时按策略判定 Unknown（默认可降权复用，严格策略拒绝）；
/// 4) 无观测时间且配置了 MaxAge ⇒ Unknown。
/// </summary>
public static class AssetFreshnessEvaluator
{
    public static AssetFreshnessDecision Evaluate(
        string? recordedSourceDigest,
        string? currentSourceDigest,
        DateTimeOffset? observedAtUtc,
        DateTimeOffset? nowUtc = null,
        AssetFreshnessPolicy? policy = null)
    {
        policy ??= AssetFreshnessPolicy.Default;
        if (!string.IsNullOrWhiteSpace(recordedSourceDigest) && !string.IsNullOrWhiteSpace(currentSourceDigest)
            && !string.Equals(recordedSourceDigest!.Trim(), currentSourceDigest!.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return new AssetFreshnessDecision(AssetFreshnessState.Stale, false, "source-digest-mismatch");
        }

        if (string.IsNullOrWhiteSpace(recordedSourceDigest) && policy.RequireSourceDigest)
        {
            return new AssetFreshnessDecision(AssetFreshnessState.Unknown, policy.AllowUnknownFreshness, "source-digest-missing");
        }

        if (policy.MaxAge is { } maxAge)
        {
            if (observedAtUtc is null)
                return new AssetFreshnessDecision(AssetFreshnessState.Unknown, policy.AllowUnknownFreshness, "observed-at-missing");
            var now = nowUtc ?? DateTimeOffset.UtcNow;
            if (now - observedAtUtc.Value > maxAge)
                return new AssetFreshnessDecision(AssetFreshnessState.Stale, false, "age-exceeded");
        }

        return string.IsNullOrWhiteSpace(recordedSourceDigest)
            ? new AssetFreshnessDecision(AssetFreshnessState.Unknown, policy.AllowUnknownFreshness, "source-digest-unknown")
            : new AssetFreshnessDecision(AssetFreshnessState.Fresh, true, "source-digest-match");
    }
}
