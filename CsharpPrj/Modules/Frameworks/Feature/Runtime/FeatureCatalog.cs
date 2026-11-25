using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>
/// 顶层功能目录（框架第一职责）：项目所有顶层使用功能的唯一索引。
/// <para>纪律：每个功能恰一条（重复登记 ⇒ 抛）；状态由 <see cref="ApplyFacts"/> / <see cref="RecordReceipt"/> 派生，
/// 禁调用方手工填；目录是索引，块/facet 明细在声明目录，取值在事实源（三者以 FeatureId 单键关联）。</para>
/// </summary>
public sealed class FeatureCatalog
{
    private readonly Dictionary<string, FeatureEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>已登记条目（FeatureId 序数序，稳定）。</summary>
    public IReadOnlyList<FeatureEntry> Entries
    {
        get
        {
            var list = new List<FeatureEntry>(_entries.Values);
            list.Sort(static (a, b) => string.CompareOrdinal(a.FeatureId, b.FeatureId));
            return list;
        }
    }

    /// <summary>登记条目（空 id / 重复 id ⇒ 抛）。</summary>
    public void Register(FeatureEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.FeatureId))
            throw new InvalidOperationException(FeatureCodes.CatalogEntryIncomplete + ":empty-id");
        if (_entries.ContainsKey(entry.FeatureId))
            throw new InvalidOperationException(FeatureCodes.CatalogEntryDuplicate + ":" + entry.FeatureId);

        _entries[entry.FeatureId] = entry;
    }

    /// <summary>按 id 解析（未登记 ⇒ false；调用方必须给显式红）。</summary>
    public bool TryGet(string? featureId, out FeatureEntry entry)
    {
        if (string.IsNullOrWhiteSpace(featureId))
        {
            entry = null!;
            return false;
        }

        return _entries.TryGetValue(featureId!, out entry!);
    }

    /// <summary>按事实复算状态（空 ⇒ empty；全只读 ⇒ readonly；否则 ready）。未登记 ⇒ false。</summary>
    public bool ApplyFacts(string featureId, FeatureFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!_entries.TryGetValue(featureId, out var entry)) return false;

        _entries[featureId] = entry with
        {
            Status = ComputeStatus(facts),
            Revision = facts.Revision,
        };
        return true;
    }

    /// <summary>记最近回执（非 ok ⇒ 状态 = fault；拒绝也入账）。未登记 ⇒ false。</summary>
    public bool RecordReceipt(string featureId, FeatureReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (!_entries.TryGetValue(featureId, out var entry)) return false;

        _entries[featureId] = entry with
        {
            LastReceipt = receipt,
            Status = receipt.IsOk ? entry.Status : FeatureStatus.Fault,
        };
        return true;
    }

    /// <summary>缺项条目（IsWellFormed=false）：未登记即「无主功能」，调用方据此判红。</summary>
    public IReadOnlyList<string> Incomplete(IReadOnlyDictionary<string, int> writableFacetCounts)
    {
        ArgumentNullException.ThrowIfNull(writableFacetCounts);

        var list = new List<string>();
        foreach (var entry in Entries)
        {
            var writable = writableFacetCounts.TryGetValue(entry.FeatureId, out var count) ? count : 0;
            if (!entry.IsWellFormed(writable, out _)) list.Add(entry.FeatureId);
        }

        return list;
    }

    /// <summary>状态复算（单点）：空集 ⇒ empty；存在可写文本 facet ⇒ ready；否则 readonly。</summary>
    public static string ComputeStatus(FeatureFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (facts.Blocks.Count == 0) return FeatureStatus.Empty;

        foreach (var block in facts.Blocks)
        {
            foreach (var facet in block.Facets)
            {
                if (facet.FacetKind == FeatureFacetKind.Text && facet.Text is { Editable: true })
                    return FeatureStatus.Ready;
            }
        }

        return FeatureStatus.Readonly;
    }
}
