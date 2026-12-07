using System;
using System.Collections.Generic;

namespace Share.CommitKernel;

/// <summary>效果结果 token（写面/读面共用的唯一字面量源；禁各层手写字符串）。</summary>
public static class KeyEffectTokens
{
    public const string Applied = "applied";
    public const string NotFound = "not-found";
    public const string Rejected = "rejected";

    public static string Of(KeyEffectOutcome outcome) => outcome switch
    {
        KeyEffectOutcome.Applied => Applied,
        KeyEffectOutcome.NotFound => NotFound,
        KeyEffectOutcome.Rejected => Rejected,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "未登记的效果结果。"),
    };
}

/// <summary>每键落库效果三态（受控词；禁以 bool/Ok 代替）。</summary>
public enum KeyEffectOutcome
{
    /// <summary>已生效且影响行数 &gt; 0。</summary>
    Applied = 0,

    /// <summary>载体未命中该键（0 行删除不是生效）。</summary>
    NotFound = 1,

    /// <summary>拒绝（带稳定原因码）。</summary>
    Rejected = 2,
}

/// <summary>
/// 一次提交中**每个键**的实际落库结果（效果面唯一载体）。
/// <para>取代「提交回执只有 bool/AppliedKeys」的形态：0 行删除在类型上不可能被记成 Applied。</para>
/// </summary>
public sealed record KeyEffect(
    string Table,
    string Key,
    CommitOp Op,
    KeyEffectOutcome Outcome,
    long RevisionBefore = 0,
    long RevisionAfter = 0,
    int Affected = 0,
    string? Reason = null)
{
    /// <summary>载体坐标（与 <see cref="Mutation.Slot"/> 同形；同一次提交内唯一）。</summary>
    public string Slot => Table + "|" + Key;

    /// <summary>生效判据唯一实现：Applied ∧ Affected&gt;0（禁调用点自写布尔组合）。</summary>
    public bool IsApplied => Outcome == KeyEffectOutcome.Applied && Affected > 0;

    /// <summary>写入生效（整行落库）。</summary>
    public static KeyEffect PutApplied(string table, string key, long revisionAfter, int affected = 1)
        => new(table, key, CommitOp.Put, KeyEffectOutcome.Applied, 0, revisionAfter, affected);

    /// <summary>写入未命中（载体无该键；0 行不是生效）。</summary>
    public static KeyEffect PutNotFound(string table, string key)
        => new(table, key, CommitOp.Put, KeyEffectOutcome.NotFound);

    /// <summary>删除生效（影响行数必须 &gt;0）。</summary>
    public static KeyEffect DeleteApplied(
        string table, string key, long revisionBefore, long revisionAfter, int affected = 1)
        => new(table, key, CommitOp.Delete, KeyEffectOutcome.Applied, revisionBefore, revisionAfter, affected);

    /// <summary>删除未命中（0 行删除）。</summary>
    public static KeyEffect DeleteNotFound(string table, string key)
        => new(table, key, CommitOp.Delete, KeyEffectOutcome.NotFound);

    /// <summary>形态校验（不合格 ⇒ 抛；禁静默把 0 行当生效）。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Table))
            throw new ArgumentException("KeyEffect.Table 不可为空。", nameof(Table));
        if (string.IsNullOrWhiteSpace(Key))
            throw new ArgumentException("KeyEffect.Key 不可为空。", nameof(Key));
        if (Outcome == KeyEffectOutcome.Applied && Affected <= 0)
            throw new InvalidOperationException(
                $"KeyEffect({Slot})：Applied 必须带 Affected>0（0 行删除不是生效）。");
        if (Outcome == KeyEffectOutcome.Rejected && string.IsNullOrWhiteSpace(Reason))
            throw new InvalidOperationException($"KeyEffect({Slot})：Rejected 必须给原因码。");
    }
}

/// <summary>
/// 完成证据投影（唯一裁决仍在 StorageFramework 的完成判定表；本类型只承载结果，禁在此新增判据）。
/// </summary>
public sealed record CompletionEvidence(
    string Kind, string? ReasonCode = null, long Before = 0, long After = 0);

/// <summary>效果集合的形态与派生判据（E1/E2/E3 的唯一实现点）。</summary>
public static class KeyEffects
{
    /// <summary>
    /// E1：效果与变更同源（按 Slot 一一对应）。<paramref name="effects"/> 为空 ⇒ 返回 null（不可判定，不是「全部生效」）。
    /// </summary>
    public static IReadOnlyList<KeyEffect>? RequireOnePerChange(
        IReadOnlyList<Mutation> mutations, IReadOnlyList<KeyEffect>? effects)
    {
        ArgumentNullException.ThrowIfNull(mutations);
        if (effects is null) return null;

        if (effects.Count != mutations.Count)
            throw new InvalidOperationException(
                $"效果与变更数量不一致：effects={effects.Count} mutations={mutations.Count}（E1）。");

        var slots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mutation in mutations)
        {
            ArgumentNullException.ThrowIfNull(mutation);
            slots.Add(mutation.Slot);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var effect in effects)
        {
            ArgumentNullException.ThrowIfNull(effect);
            effect.Validate();
            if (!slots.Contains(effect.Slot))
                throw new InvalidOperationException($"效果引用了本次提交之外的键：{effect.Slot}（E1）。");
            if (!seen.Add(effect.Slot))
                throw new InvalidOperationException($"效果的键重复：{effect.Slot}（E1）。");
        }

        return effects;
    }

    /// <summary>E3：只有生效键进入已应用集（NotFound/Rejected 不入账）。</summary>
    public static IReadOnlyList<string> AppliedSlots(IReadOnlyList<KeyEffect>? effects)
    {
        if (effects is null) return Array.Empty<string>();
        var applied = new List<string>(effects.Count);
        foreach (var effect in effects)
        {
            if (effect is not null && effect.IsApplied) applied.Add(effect.Slot);
        }

        return applied;
    }

    /// <summary>全部键均已生效（缺失效果集 ⇒ false：不可判定不得转成完成）。</summary>
    public static bool AllApplied(IReadOnlyList<KeyEffect>? effects)
    {
        if (effects is null || effects.Count == 0) return false;
        foreach (var effect in effects)
        {
            if (effect is null || !effect.IsApplied) return false;
        }

        return true;
    }
}
