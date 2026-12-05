using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DataCenter.Slice;

/// <summary>
/// 已登记提交面注册表（R2）：SQLite 行钩子只对登记表产生主账/探针判定；
/// 未命中 ⇒ <c>unregistered-write</c>（可见、计数、不写主账）。
/// <para>声明单源 = <c>Baselines\Data\CommitFaces.json</c>；物理表名与逻辑名都必须登记（钩子看到物理名）。</para>
/// </summary>
public sealed class CommitFaceRegistry
{
    public const string ExpectedSchema = "commit-faces-v1";

    private readonly HashSet<string> _faces;

    private CommitFaceRegistry(HashSet<string> faces) => _faces = faces;

    /// <summary>登记表数量（门禁正对照：空表 = 探针无标的）。</summary>
    public int Count => _faces.Count;

    /// <summary>该表是否为已登记提交面。</summary>
    public bool IsRegistered(string? table)
        => !string.IsNullOrWhiteSpace(table) && _faces.Contains(table);

    /// <summary>装载声明；缺失/非法 ⇒ null（调用方显式禁用探针并可见化）。</summary>
    /// <param name="path">声明路径。</param>
    /// <param name="additional">额外表名（如 TablePrefix + 逻辑名；钩子看到物理名）。</param>
    public static CommitFaceRegistry? TryLoad(string? path, IEnumerable<string>? additional = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var schema = root.TryGetProperty("Schema", out var schemaValue) ? schemaValue.GetString() : null;
            if (!string.IsNullOrWhiteSpace(schema)
                && !string.Equals(schema, ExpectedSchema, StringComparison.Ordinal))
            {
                return null;
            }

            if (!root.TryGetProperty("Faces", out var faces) || faces.ValueKind != JsonValueKind.Array)
                return null;

            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var face in faces.EnumerateArray())
            {
                var table = face.TryGetProperty("Table", out var tableValue) ? tableValue.GetString() : null;
                if (!string.IsNullOrWhiteSpace(table)) set.Add(table.Trim());
                var logical = face.TryGetProperty("LogicalName", out var logicalValue) ? logicalValue.GetString() : null;
                if (!string.IsNullOrWhiteSpace(logical)) set.Add(logical.Trim());
            }

            if (additional is not null)
            {
                foreach (var name in additional)
                {
                    if (!string.IsNullOrWhiteSpace(name)) set.Add(name.Trim());
                }
            }

            return set.Count == 0 ? null : new CommitFaceRegistry(set);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
