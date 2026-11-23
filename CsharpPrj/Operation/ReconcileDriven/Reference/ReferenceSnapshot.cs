using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Operation.ReconcileDriven.Reference;

/// <summary>
/// 冻结引用快照（<c>schema=logical-refs-v1</c>）：声明面一次编译的只读产物。
/// <para>零 IO：只做 JSON ⇄ 类型映射；文件读写与摘要重算归 Host 侧。运行期只读冻结产物，不在运行期扫目录。</para>
/// </summary>
public sealed class ReferenceSnapshot
{
    /// <summary>快照 schema 哨兵（生成物登记与漂移判据共用；手改即失守）。</summary>
    public const string Schema = "logical-refs-v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    /// <summary>快照条目（身份 + 期望位置 + 记录摘要）。</summary>
    /// <param name="Id">引用身份（构造即校验，非法身份无法进入快照）。</param>
    /// <param name="RootName">逻辑根名。</param>
    /// <param name="RelPath">相对根路径（正斜杠）。</param>
    /// <param name="Digest">记录时的内容摘要。</param>
    public sealed record Entry(ReferenceId Id, string RootName, string RelPath, string? Digest = null);

    /// <summary>单条声明的原始形态（解析期用；非法身份据此落 RD4，而不是静默丢弃）。</summary>
    public sealed record RawEntry(string Kind, string Slug, string? RootName, string? RelPath, string? Digest);

    private ReferenceSnapshot(string sourceFingerprint, IReadOnlyList<Entry> entries)
    {
        SourceFingerprint = sourceFingerprint;
        Entries = entries;
    }

    /// <summary>声明面源指纹（生成输入的内容哈希；用于「快照是否对应本次声明」）。</summary>
    public string SourceFingerprint { get; }

    /// <summary>快照条目（按身份序，确定性输出）。</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>构造快照（去重 + 按身份排序，保证复算逐字等价）。</summary>
    public static ReferenceSnapshot Create(string? sourceFingerprint, IEnumerable<Entry> entries)
    {
        var ordered = entries
            .GroupBy(e => e.Id)
            .Select(g => g.First())
            .OrderBy(e => e.Id.Kind, StringComparer.Ordinal)
            .ThenBy(e => e.Id.Slug, StringComparer.Ordinal)
            .ToArray();
        return new ReferenceSnapshot(sourceFingerprint ?? string.Empty, ordered);
    }

    /// <summary>序列化为冻结产物 JSON（含 schema 哨兵）。</summary>
    public string ToJson()
    {
        var dto = new SnapshotDto(
            Schema,
            SourceFingerprint,
            Entries.Select(e => new EntryDto(e.Id.Kind, e.Id.Slug, e.RootName, e.RelPath, e.Digest)).ToList());
        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    /// <summary>解析冻结产物；非本 schema / 空 / 非法 ⇒ null + 理由（不抛，调用方须显式处理）。</summary>
    public static ReferenceSnapshot? TryParse(string? json, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "快照为空";
            return null;
        }

        SnapshotDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<SnapshotDto>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            error = $"快照不是合法 JSON：{ex.Message}";
            return null;
        }

        if (dto is null)
        {
            error = "快照不是合法 JSON 对象";
            return null;
        }

        if (!string.Equals(dto.Schema, Schema, StringComparison.Ordinal))
        {
            error = $"快照 schema='{dto.Schema}'（期望 {Schema}）";
            return null;
        }

        var entries = new List<Entry>(dto.Entries?.Count ?? 0);
        var illegal = new List<string>();
        foreach (var raw in dto.Entries ?? new List<EntryDto>())
        {
            if (!ReferenceId.TryCreate(raw.Kind, raw.Slug, out var id, out var reason))
            {
                illegal.Add(reason ?? "非法身份");
                continue;
            }

            entries.Add(new Entry(id, raw.Root ?? string.Empty, raw.Rel ?? string.Empty, raw.Digest));
        }

        error = illegal.Count == 0 ? null : $"快照含 {illegal.Count} 条非法身份：{string.Join("; ", illegal)}";
        return Create(dto.SourceFingerprint, entries);
    }

    /// <summary>解析原始条目（保留非法身份，供 RD4 判定；解析前不丢弃任何声明行）。</summary>
    public static IReadOnlyList<RawEntry> TryReadRawEntries(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<RawEntry>();
        }

        try
        {
            var dto = JsonSerializer.Deserialize<SnapshotDto>(json, JsonOptions);
            return (dto?.Entries ?? new List<EntryDto>())
                .Select(e => new RawEntry(e.Kind ?? string.Empty, e.Slug ?? string.Empty, e.Root, e.Rel, e.Digest))
                .ToArray();
        }
        catch (JsonException)
        {
            return Array.Empty<RawEntry>();
        }
    }

    private sealed record SnapshotDto(
        string? Schema,
        string? SourceFingerprint,
        List<EntryDto>? Entries);

    private sealed record EntryDto(string? Kind, string? Slug, string? Root, string? Rel, string? Digest);
}
