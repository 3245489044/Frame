using System;
using System.Collections.Generic;

namespace Share.CommitKernel;

/// <summary>
/// 提交回执（唯一写返回形态）。
/// <para><see cref="Duplicate"/> = 幂等重放；<see cref="TombstoneKey"/> 非空 = 删除提交；<see cref="Reason"/> = 稳定原因码。</para>
/// </summary>
public sealed record CommitReceipt(
    CommitOutcome Outcome,
    Revision Revision,
    CommitIdentity Identity,
    bool Duplicate,
    IReadOnlyList<string> AppliedKeys,
    IReadOnlyList<ChangeFact> Changes,
    string? TombstoneKey = null,
    string? Reason = null,
    IReadOnlyList<KeyEffect>? Effects = null,
    CompletionEvidence? Completion = null)
{
    /// <summary>是否「已完成」（Committed/Replayed 且 Revision &gt; 0）。Accepted 不算完成。</summary>
    public bool IsCommitted =>
        (Outcome is CommitOutcome.Committed or CommitOutcome.Replayed) && Revision.Value > 0;

    /// <summary>效果面是否可判定（Effects=null ⇒ 不可判定；禁当「全部生效」）。</summary>
    public bool EffectsDecidable => Effects is not null;

    /// <summary>全部键均已生效（缺失效果集 ⇒ false）。</summary>
    public bool EffectsAllApplied => KeyEffects.AllApplied(Effects);

    /// <summary>拒绝回执（不产生 Revision 前进）。</summary>
    public static CommitReceipt Rejected(CommitIdentity identity, string reason, Revision current)
        => new(CommitOutcome.Rejected, current, identity, false,
            Array.Empty<string>(), Array.Empty<ChangeFact>(), null, reason);

    /// <summary>不可判定回执（显式出口，禁转通过）。</summary>
    public static CommitReceipt UndecidableOf(CommitIdentity identity, string reason, Revision current)
        => new(CommitOutcome.Undecidable, current, identity, false,
            Array.Empty<string>(), Array.Empty<ChangeFact>(), null, reason);

    /// <summary>受理回执（未提交；调用方不得当作完成）。</summary>
    public static CommitReceipt AcceptedOf(CommitIdentity identity, string reason, Revision current)
        => new(CommitOutcome.Accepted, current, identity, false,
            Array.Empty<string>(), Array.Empty<ChangeFact>(), null, reason);
}

/// <summary>
/// 探针结果：是否存在 + 版本 + 版本是否受支持。
/// <para><see cref="RevisionSupported"/> = false 时调用方必须显式声明 <c>revision-unsupported</c>，
/// 不得静默按「重查不存在」判过。</para>
/// </summary>
public sealed record ProbeResult(bool Exists, Revision Revision, bool RevisionSupported, string? Reason = null)
{
    /// <summary>不存在。</summary>
    public static ProbeResult Absent(string? reason = null) => new(false, Revision.None, true, reason);

    /// <summary>存在（带版本）。</summary>
    public static ProbeResult Present(Revision revision) => new(true, revision, true);

    /// <summary>载体不支持版本（显式不可判定载体）。</summary>
    public static ProbeResult Unsupported(string reason) => new(true, Revision.None, false, reason);
}

/// <summary>提交快照：某 Revision 下的记录投影（只读）。</summary>
public sealed record CommitSnapshot(Revision Revision, IReadOnlyDictionary<string, string> Records)
{
    /// <summary>空快照。</summary>
    public static CommitSnapshot Empty { get; } =
        new(Revision.None, new Dictionary<string, string>(StringComparer.Ordinal));
}

/// <summary>稳定原因码（受控词；禁在调用点手写魔法串）。</summary>
public static class CommitReasons
{
    /// <summary>同代异摘要：真正的载荷篡改。</summary>
    public const string PayloadMismatch = "commit-payload-mismatch";

    /// <summary>代际回退：旧代覆盖新代。</summary>
    public const string GenerationRegressed = "commit-generation-regressed";

    /// <summary>版本冲突：调用方期望版本与当前不一致。</summary>
    public const string RevisionConflict = "commit-revision-conflict";

    /// <summary>受理 ≠ 完成（显式出口）。</summary>
    public const string AcceptedNotCommitted = "commit-accepted-not-committed";

    /// <summary>缺少判定证据（不可判定）。</summary>
    public const string Undecidable = "commit-undecidable";

    /// <summary>载体不支持版本对账。</summary>
    public const string RevisionUnsupported = "revision-unsupported";
}
