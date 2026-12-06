using System;
using System.Collections.Generic;

namespace Share.DataSlice;

/// <summary>账实对账三态：未知 ≠ 一致（缺 head / 缺 blob / 探针不可用 ⇒ 不可判定）。</summary>
public enum ReconcileVerdict
{
    Match = 0,
    Mismatch = 1,
    Undecidable = 2,
}

/// <summary>单键对账结论（原因码为受控短串，禁叙述）。</summary>
public sealed record ReconcileEntry(string Table, string Key, ReconcileVerdict Verdict, string? Reason = null);

/// <summary>对账报告（逐键清单 + 三态计数）。</summary>
public sealed record ReconcileReport(IReadOnlyList<ReconcileEntry> Entries)
{
    public static ReconcileReport Empty { get; } = new(Array.Empty<ReconcileEntry>());

    public int MatchCount => CountOf(ReconcileVerdict.Match);

    public int MismatchCount => CountOf(ReconcileVerdict.Mismatch);

    public int UndecidableCount => CountOf(ReconcileVerdict.Undecidable);

    public bool AllMatch => MismatchCount == 0 && UndecidableCount == 0;

    private int CountOf(ReconcileVerdict verdict)
    {
        var count = 0;
        foreach (var entry in Entries)
        {
            if (entry.Verdict == verdict) count++;
        }

        return count;
    }
}

/// <summary>
/// 账实对账纯函数（无 IO）：最新哈希的存在/不存在 vs 业务行当前状态。
/// <para>判据：head 为空 ⇔ 业务行不存在；两侧皆在 ⇒ 内容摘要相等（可按需跳过内容比较）。</para>
/// </summary>
public static class SliceReconcile
{
    /// <summary>
    /// 单键裁决（门禁取证与运行期诊断共用）。
    /// <paramref name="compareContent"/>=false 时只比存在性（内容比较未实施 ⇒ 不得记成内容一致）。
    /// </summary>
    public static ReconcileEntry Classify(
        string table,
        string key,
        bool headExists,
        string? headHash,
        bool headBlobPresent,
        bool probeExists,
        string? probeContent,
        ISliceContentNormalizer? normalizer = null,
        bool compareContent = true)
    {
        if (string.IsNullOrWhiteSpace(table)) throw new ArgumentException("对账表名不可为空。", nameof(table));
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("对账键不可为空。", nameof(key));

        if (!headExists)
        {
            return probeExists
                ? new ReconcileEntry(table, key, ReconcileVerdict.Mismatch, "head-absent-business-present")
                : new ReconcileEntry(table, key, ReconcileVerdict.Match, "both-absent");
        }

        if (!probeExists)
        {
            return new ReconcileEntry(table, key, ReconcileVerdict.Mismatch, "head-present-business-absent");
        }

        if (!compareContent)
        {
            return new ReconcileEntry(table, key, ReconcileVerdict.Match, "existence-only");
        }

        if (string.IsNullOrWhiteSpace(headHash))
        {
            return new ReconcileEntry(table, key, ReconcileVerdict.Undecidable, "head-hash-missing");
        }

        if (!headBlobPresent)
        {
            return new ReconcileEntry(table, key, ReconcileVerdict.Undecidable, "head-blob-missing");
        }

        var expected = ContentId.FromText((normalizer ?? NullSliceContentNormalizer.Instance).Normalize(table, key, probeContent));
        return string.Equals(headHash, expected.Hash, StringComparison.OrdinalIgnoreCase)
            ? new ReconcileEntry(table, key, ReconcileVerdict.Match, "content-equal")
            : new ReconcileEntry(table, key, ReconcileVerdict.Mismatch, "content-differs");
    }

    /// <summary>
    /// 批量对账：<paramref name="probe"/> 返回业务行(存在, 内容原文)；抛错 ⇒ 该键不可判定（禁当一致）。
    /// </summary>
    public static ReconcileReport Compare(
        ISliceReadStore store,
        string table,
        IReadOnlyList<string> keys,
        Func<string, (bool Exists, string? Content)> probe,
        ISliceContentNormalizer? normalizer = null,
        bool compareContent = true)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(probe);

        var entries = new List<ReconcileEntry>(keys.Count);
        foreach (var key in keys)
        {
            var head = store.GetHead(table, key);
            var headExists = head is not null;
            var headHash = head?.Hash?.Hash;
            var blobPresent = head?.Hash is { } id && store.HasBlob(id);

            bool probeExists;
            string? content;
            try
            {
                (probeExists, content) = probe(key);
            }
            catch (Exception exception)
            {
                entries.Add(new ReconcileEntry(
                    table, key, ReconcileVerdict.Undecidable, "probe-failed:" + exception.GetType().Name));
                continue;
            }

            entries.Add(Classify(
                table, key, headExists, headHash, blobPresent, probeExists, content, normalizer, compareContent));
        }

        return new ReconcileReport(entries);
    }
}
