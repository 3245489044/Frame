using System;
using System.Collections.Generic;

namespace Share.CommitKernel;

/// <summary>
/// 提交版本（单调整数）。<see cref="None"/> = 未产生提交（禁止与「已提交」同形）。
/// <para>本类型是提交序号轴，不是运行代际轴；代际由 <see cref="CommitIdentity.Generation"/> 承担。</para>
/// </summary>
public readonly record struct Revision(long Value) : IComparable<Revision>
{
    /// <summary>未提交（0）。</summary>
    public static readonly Revision None = new(0);

    /// <summary>是否已产生提交（&gt;0）。</summary>
    public bool IsNone => Value <= 0;

    public int CompareTo(Revision other) => Value.CompareTo(other.Value);

    public static bool operator >(Revision left, Revision right) => left.Value > right.Value;

    public static bool operator <(Revision left, Revision right) => left.Value < right.Value;

    public static bool operator >=(Revision left, Revision right) => left.Value >= right.Value;

    public static bool operator <=(Revision left, Revision right) => left.Value <= right.Value;

    public override string ToString() => Value.ToString();
}

/// <summary>提交结果五态（受控词；禁自造「视为已提交」类叙述）。</summary>
public enum CommitOutcome
{
    /// <summary>值已落库且 Revision 单调前进。</summary>
    Committed = 0,

    /// <summary>同代同摘要重放：返回首次 Revision，不重复记账。</summary>
    Replayed = 1,

    /// <summary>已受理未提交（异步/排队）：<b>不是完成</b>，不得进入「已删/已写」判据。</summary>
    Accepted = 2,

    /// <summary>拒绝（带稳定原因码）。</summary>
    Rejected = 3,

    /// <summary>缺少判定证据：显式出口，禁降级为通过。</summary>
    Undecidable = 4,
}

/// <summary>变更操作（受控词）。</summary>
public enum CommitOp
{
    /// <summary>整行写入（禁 patch 形态）。</summary>
    Put = 0,

    /// <summary>删除（物理或墓碑由实现决定；完成判据统一看 Revision/Exists）。</summary>
    Delete = 1,
}

/// <summary>
/// 提交身份三元组：<c>⟨LogicalKey, Generation, Digest⟩</c>。
/// <para><see cref="LogicalKey"/> = 业务稳定身份；<see cref="Generation"/> = 运行代际（单源分配器产出，严格单调）；
/// <see cref="Digest"/> = 载荷内容摘要（仅在 Generation 内比较）。</para>
/// </summary>
public sealed record CommitIdentity(string LogicalKey, long Generation, string Digest)
{
    /// <summary>形态校验（不合格 ⇒ 抛；禁拿空身份提交）。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(LogicalKey))
            throw new ArgumentException("CommitIdentity.LogicalKey 不可为空。", nameof(LogicalKey));
        if (Generation < 0)
            throw new ArgumentOutOfRangeException(nameof(Generation), Generation, "代际不可为负。");
        if (string.IsNullOrWhiteSpace(Digest))
            throw new ArgumentException("CommitIdentity.Digest 不可为空（幂等需要内容判据）。", nameof(Digest));
    }
}

/// <summary>
/// 单条变更：逻辑表 + 业务键 + 前像/新像 + 坐标。<c>Table/Key</c> 均为声明面逻辑名（非物理名）。
/// </summary>
public sealed record Mutation(
    CommitOp Op,
    string Table,
    string Key,
    string? Prev = null,
    string? Next = null,
    IReadOnlyDictionary<string, string>? Coordinates = null)
{
    /// <summary>本变更的载体坐标（<c>table|key</c>；同一次提交内必须唯一）。</summary>
    public string Slot => Table + "|" + Key;

    /// <summary>形态校验（不合格 ⇒ 抛）。</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(Op))
            throw new ArgumentOutOfRangeException(nameof(Op), Op, "变更操作未在受控词内。");
        if (string.IsNullOrWhiteSpace(Table))
            throw new ArgumentException("Mutation.Table 不可为空（逻辑表名须由声明面给出）。", nameof(Table));
        if (string.IsNullOrWhiteSpace(Key))
            throw new ArgumentException("Mutation.Key 不可为空（业务键须由领域适配器给出）。", nameof(Key));
        if (Op == CommitOp.Put && Next is null)
            throw new ArgumentException("Put 变更必须携带 Next（整行新值）。", nameof(Next));
    }
}

/// <summary>变更事实：一次提交派生出的可观察事实（值变更与变更记录同源）。</summary>
public sealed record ChangeFact(
    long Seq,
    string CommitId,
    Mutation Mutation,
    string? Cause,
    DateTimeOffset At);

/// <summary>
/// 提交意图：身份 + 变更集 + 归因 + 作用域。
/// <para><see cref="ExpectedRevision"/> &gt; 0 表示乐观并发（当前逻辑键版本必须相等）；0 = 无版本期望。</para>
/// </summary>
public sealed record CommitIntent(
    CommitIdentity Identity,
    IReadOnlyList<Mutation> Mutations,
    string? Cause = null,
    string? Scope = null,
    long ExpectedRevision = 0)
{
    /// <summary>形态校验（不合格 ⇒ 抛）。</summary>
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Identity);
        Identity.Validate();
        if (Mutations is null || Mutations.Count == 0)
            throw new ArgumentException("CommitIntent.Mutations 不可为空（空变更不是提交）。", nameof(Mutations));
        if (ExpectedRevision < 0)
            throw new ArgumentOutOfRangeException(nameof(ExpectedRevision), ExpectedRevision, "期望版本不可为负（0 = 无期望）。");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mutation in Mutations)
        {
            ArgumentNullException.ThrowIfNull(mutation);
            mutation.Validate();
            if (!seen.Add(mutation.Slot))
                throw new ArgumentException($"同一次提交内载体重复：{mutation.Slot}（同槽只允许一条）。", nameof(Mutations));
        }
    }
}
