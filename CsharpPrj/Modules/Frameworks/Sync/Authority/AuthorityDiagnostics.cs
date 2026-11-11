namespace Modules.Sync.Authority;

/// <summary>手动「预判保护」在其目标拍上的实际裁决结果。</summary>
public enum ManualGuardOutcome
{
    /// <summary>本 tick 没有手动保护请求。</summary>
    None = 0,

    /// <summary>已接受并扣费（窗口已打开）。</summary>
    Applied = 1,

    /// <summary>到达时目标拍已过：按迟到丢弃。</summary>
    RejectedLate = 2,

    /// <summary>预算不足，未扣费。</summary>
    RejectedUnfunded = 3,

    /// <summary>同 tick 已有一条保护请求生效，后续按重复丢弃。</summary>
    RejectedDuplicate = 4,
}

/// <summary>
/// 权威端的只读诊断快照：只含<b>不进入协议投影</b>的取证字段。
/// <para>
/// 协议可见状态一律走 <see cref="AuthorityTickLoop.BuildProjection"/> / <see cref="AuthorityTickLoop.BuildSnapshot"/>；
/// 本类型只用于 HUD / 摘要 / 断言，不参与 <c>StateHash</c>，也不提供任何写入口。
/// </para>
/// </summary>
public readonly record struct AuthorityDiagnostics(
    int DamageAvoidedCount,
    int DamageTakenCount,
    bool ManualGuardApplied,
    ManualGuardOutcome ManualGuardOutcome,
    RuleId? LastMatchedRule,
    RuleAction LastAction,
    long StunUntilTick,
    long RetreatUntilTick);

/// <summary>权威端只读诊断端口（与 <c>ISyncAuthority</c> 分开：协议端口不放诊断策略）。</summary>
public interface IAuthorityDiagnostics
{
    /// <summary>取当前诊断快照；不改变权威状态。</summary>
    AuthorityDiagnostics BuildDiagnostics();
}
