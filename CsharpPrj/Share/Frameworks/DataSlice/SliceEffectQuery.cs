using System;
using System.Collections.Generic;
using System.Text.Json;
using Share.CommitKernel;

namespace Share.DataSlice;

/// <summary>
/// 一条变更的效果/完成快照。<see cref="Decidable"/>=false 表示原因载荷不可判（v1/缺失/不可解析），
/// 调用方不得把它当 Match 或当业务成功。
/// </summary>
public sealed record SliceEffectSnapshot(
    bool Decidable,
    KeyEffect? Effect,
    CompletionEvidence? Completion,
    string? Reason)
{
    /// <summary>不可判定出口（显式原因码；禁返回 null 冒充「无效果」）。</summary>
    public static SliceEffectSnapshot Undecidable(string reason) => new(false, null, null, reason);
}

/// <summary>变更记录 + 其效果快照（读面唯一配对形态）。</summary>
public sealed record SliceEffectRecord(ChangeRecord Change, SliceEffectSnapshot Snapshot);

/// <summary>
/// 原因载荷读面纯函数（无 IO）：把已落账的 cause 解析成效果/完成证据。
/// <para>v1 行（无版本字段）⇒ 不可判定；v2 行字段缺失 ⇒ 不可判定并给原因码。</para>
/// </summary>
public static class SliceEffectQuery
{
    /// <summary>变更的内容哈希（Put = Next；Delete = null）。S10 账实对账的唯一读取入口。</summary>
    public static string? ContentHash(ChangeRecord change)
        => change.Next?.Hash;

    /// <summary>按提交号取全部变更及其效果快照（提交行缺失 ⇒ 空集，不伪造）。</summary>
    public static IReadOnlyList<SliceEffectRecord> Effects(ISliceReadStore store, string commitId)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (string.IsNullOrWhiteSpace(commitId)) return Array.Empty<SliceEffectRecord>();

        var commit = store.GetCommit(commitId);
        if (commit is null) return Array.Empty<SliceEffectRecord>();

        var lower = commit.SeqLo > 0 ? commit.SeqLo - 1 : 0;
        var records = new List<SliceEffectRecord>();
        foreach (var change in store.GetChanges(lower, commit.SeqHi))
        {
            if (!string.Equals(change.CommitId, commitId, StringComparison.Ordinal)) continue;
            records.Add(new SliceEffectRecord(change, Parse(change)));
        }

        return records;
    }

    /// <summary>某键最近一次效果快照（无历史 ⇒ 不可判定）。</summary>
    public static SliceEffectSnapshot LastEffect(ISliceReadStore store, string table, string key)
    {
        ArgumentNullException.ThrowIfNull(store);
        var history = store.GetHistory(table, key);
        if (history.Count == 0) return SliceEffectSnapshot.Undecidable("no-history");
        return Parse(history[^1]);
    }

    /// <summary>按变更记录解析原因载荷（表/键/操作取自记录本身）。</summary>
    public static SliceEffectSnapshot Parse(ChangeRecord change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var op = change.Op == ChangeOp.Delete ? CommitOp.Delete : CommitOp.Put;
        return Parse(change.CauseJson, change.Table, change.Key, op);
    }

    /// <summary>
    /// 解析原因载荷。<paramref name="table"/>/<paramref name="key"/>/<paramref name="op"/> 提供载体上下文
    /// （原因载荷本身不重复表/键，避免第二真值）。
    /// </summary>
    public static SliceEffectSnapshot Parse(string? causeJson, string table, string key, CommitOp op)
    {
        if (string.IsNullOrWhiteSpace(causeJson)) return SliceEffectSnapshot.Undecidable("cause-missing");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(causeJson);
        }
        catch (JsonException)
        {
            return SliceEffectSnapshot.Undecidable("cause-unparseable");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return SliceEffectSnapshot.Undecidable("cause-unparseable");

            if (!root.TryGetProperty("v", out var version)
                || !version.TryGetInt32(out var versionValue)
                || versionValue < CommitFactProjection.CauseSchemaVersion)
            {
                return SliceEffectSnapshot.Undecidable("cause-v1");
            }

            if (versionValue > CommitFactProjection.CauseSchemaVersion)
            {
                // 未来版本不得被旧读面静默解析（字段语义可能变化）：显式不可判定。
                return SliceEffectSnapshot.Undecidable("cause-version-newer");
            }

            if (!root.TryGetProperty("effect", out var effect) || effect.ValueKind != JsonValueKind.Object)
            {
                return SliceEffectSnapshot.Undecidable("effect-missing");
            }

            if (!TryReadOutcome(effect, out var outcome))
            {
                return SliceEffectSnapshot.Undecidable("effect-outcome-unknown");
            }

            var keyEffect = new KeyEffect(
                table,
                key,
                op,
                outcome,
                ReadInt64(effect, "beforeRev"),
                ReadInt64(effect, "afterRev"),
                (int)ReadInt64(effect, "affected"));

            CompletionEvidence? completion = null;
            if (root.TryGetProperty("completion", out var completionElement)
                && completionElement.ValueKind == JsonValueKind.Object)
            {
                var kind = ReadString(completionElement, "kind");
                if (string.IsNullOrWhiteSpace(kind))
                {
                    return SliceEffectSnapshot.Undecidable("completion-kind-missing");
                }

                completion = new CompletionEvidence(
                    kind!,
                    ReadString(completionElement, "reasonCode"),
                    ReadInt64(completionElement, "before"),
                    ReadInt64(completionElement, "after"));
            }

            return new SliceEffectSnapshot(true, keyEffect, completion, null);
        }
    }

    private static bool TryReadOutcome(JsonElement effect, out KeyEffectOutcome outcome)
    {
        outcome = KeyEffectOutcome.Rejected;
        var text = ReadString(effect, "outcome");
        switch (text)
        {
            case KeyEffectTokens.Applied:
                outcome = KeyEffectOutcome.Applied;
                return true;
            case KeyEffectTokens.NotFound:
                outcome = KeyEffectOutcome.NotFound;
                return true;
            case KeyEffectTokens.Rejected:
                outcome = KeyEffectOutcome.Rejected;
                return true;
            default:
                return false;
        }
    }

    private static string? ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long ReadInt64(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.TryGetInt64(out var parsed) ? parsed : 0;
}
