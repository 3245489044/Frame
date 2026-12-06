using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Share.CommitKernel;

namespace Share.DataSlice;

/// <summary>
/// 提交事实 → 账本草稿的唯一序列化实现（原因载荷 v2 + 草稿构造）。
/// <para>纪律：本类不读载体、不裁决完成；只把「已发生的事实」投影成可落账形态。</para>
/// <para>投影只承认已生效键：效果集存在时，未生效键不产生变更草稿（禁把意图当结果）。</para>
/// </summary>
public static class CommitFactProjection
{
    /// <summary>原因载荷受控版本（v1 = 旧行：无 <c>v</c> 字段；v2 = 含 effect/completion）。</summary>
    public const int CauseSchemaVersion = 2;

    private static readonly JsonSerializerOptions CauseOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// 原因载荷 v2（唯一实现）：<c>v / origin / scope / effect / completion</c>。
    /// <para><paramref name="origin"/> 与 <paramref name="scope"/> 由调用方按其上下文给出（本内核不解释）。</para>
    /// </summary>
    public static string CauseJson(
        ChangeFact fact,
        KeyEffect? effect,
        CompletionEvidence? completion,
        string? origin = null,
        IReadOnlyDictionary<string, string>? scope = null)
    {
        ArgumentNullException.ThrowIfNull(fact);
        if (effect is not null && !string.Equals(effect.Slot, fact.Mutation.Slot, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"效果与事实不同键：effect={effect.Slot} fact={fact.Mutation.Slot}（E1）。", nameof(effect));
        }

        var payload = new
        {
            v = CauseSchemaVersion,
            origin,
            scope,
            effect = effect is null
                ? null
                : new
                {
                    kind = KindOf(effect.Op),
                    outcome = OutcomeOf(effect.Outcome),
                    beforeRev = effect.RevisionBefore,
                    afterRev = effect.RevisionAfter,
                    affected = effect.Affected,
                },
            completion = completion is null
                ? null
                : new
                {
                    kind = completion.Kind,
                    reasonCode = completion.ReasonCode,
                    before = completion.Before,
                    after = completion.After,
                },
        };

        return JsonSerializer.Serialize(payload, CauseOptions);
    }

    /// <summary>
    /// 提交回执 → 变更草稿（唯一实现）。
    /// <para>效果集存在 ⇒ 只投影生效键（未生效键不入账）；效果集缺失 ⇒ 旧形态（全量，零回归）。</para>
    /// </summary>
    public static IReadOnlyList<ChangeDraft> Drafts(CommitReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        if (receipt.Effects is null)
        {
            var legacy = new List<ChangeDraft>(receipt.Changes.Count);
            foreach (var fact in receipt.Changes) legacy.Add(DraftOf(fact, causeJson: null));
            return legacy;
        }

        var mutations = new List<Mutation>(receipt.Changes.Count);
        foreach (var fact in receipt.Changes) mutations.Add(fact.Mutation);
        var effects = KeyEffects.RequireOnePerChange(mutations, receipt.Effects)!;

        var bySlot = new Dictionary<string, KeyEffect>(StringComparer.Ordinal);
        foreach (var effect in effects) bySlot[effect.Slot] = effect;

        var drafts = new List<ChangeDraft>(receipt.Changes.Count);
        foreach (var fact in receipt.Changes)
        {
            var effect = bySlot[fact.Mutation.Slot];
            if (!effect.IsApplied) continue;
            drafts.Add(DraftOf(
                fact,
                CauseJson(fact, effect, receipt.Completion)));
        }

        return drafts;
    }

    private static ChangeDraft DraftOf(ChangeFact fact, string? causeJson)
    {
        var mutation = fact.Mutation;
        var content = mutation.Op == CommitOp.Delete ? null : mutation.Next;
        var bytes = content is null ? 0 : Encoding.UTF8.GetByteCount(content);
        var op = mutation.Op == CommitOp.Delete ? ChangeOp.Delete : ChangeOp.Update;
        return new ChangeDraft(mutation.Table, mutation.Key, op, content, bytes, fact.At) { CauseJson = causeJson };
    }

    private static string KindOf(CommitOp op) => op == CommitOp.Delete ? "delete" : "put";

    private static string OutcomeOf(KeyEffectOutcome outcome) => outcome switch
    {
        KeyEffectOutcome.Applied => "applied",
        KeyEffectOutcome.NotFound => "not-found",
        _ => "rejected",
    };
}
