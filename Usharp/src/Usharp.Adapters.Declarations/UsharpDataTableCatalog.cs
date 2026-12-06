using System;
using System.Collections.Generic;
using System.Linq;
using Operation.DataStoreDriven.Abstractions;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Adapters.Declarations;

/// <summary>
/// <c>[Table]</c> + <c>[NameSpace]</c> → 中性表描述目录（<see cref="IDataTableCatalog"/>）投影。
/// <para>职责：物理名 = 族前缀 + 容器名（**唯一派生点**）；键列 / 内容列 / 采集策略同源投影。</para>
/// <para>边界：无列声明的表（<c>kind=litedb</c> 等非 SQLite 集合）不进入行形状目录——
/// 它们没有物理表名语义，不得被字段竞猜补全。</para>
/// </summary>
public static class UsharpDataTableCatalog
{
    private const string FlagSource = "source";

    /// <summary>由已编译程序集投影（族前缀来自 <c>[NameSpace]</c>；表归属来自 <c>ns=</c>）。</summary>
    public static IDataTableCatalog FromCompilation(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (compilation.HasErrors)
        {
            UsharpProjectionDiagnostics.Report(compilation.Diagnostics);
            return DataTableCatalog.Empty;
        }

        // 族声明随目录同源投影一次（原始声明序保留：重复族 id 由 Validate 判红；禁在此静默去重）。
        var namespaces = new List<DataTableNamespace>();
        var prefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ns in compilation.NameSpaces)
        {
            if (string.IsNullOrWhiteSpace(ns.NamespaceId)) continue;
            namespaces.Add(new DataTableNamespace(ns.NamespaceId, ns.Prefix ?? string.Empty));
            prefixes.TryAdd(ns.NamespaceId, ns.Prefix ?? string.Empty);
        }

        var tables = new List<DataTableDescriptor>();
        foreach (var decl in compilation.Tables)
        {
            // 非 SQLite 集合（kind=litedb）不进入行形状目录：判据统一取声明字段 kind，
            // 不再用「列数=0」这一第二判据（catalog 与门禁 G6 同字段）。
            if (string.Equals(decl.Kind, UsharpLanguage.KindLiteDb, StringComparison.OrdinalIgnoreCase)) continue;

            var namespaceId = (decl.NamespaceId ?? string.Empty).Trim();
            var prefix = namespaceId.Length > 0 && prefixes.TryGetValue(namespaceId, out var declared)
                ? declared
                : string.Empty;
            var content = decl.Columns.FirstOrDefault(column =>
                column.Flags.Any(flag => string.Equals(flag, FlagSource, StringComparison.OrdinalIgnoreCase)))?.Name;
            // capture 缺省不落 full：未声明必须由 Validate / 门禁显式判红（禁静默默认进账）。
            var capture = string.IsNullOrWhiteSpace(decl.Capture)
                ? string.Empty
                : decl.Capture!.Trim().ToLowerInvariant();

            tables.Add(new DataTableDescriptor(
                decl.TableId, decl.Container, namespaceId, prefix, decl.KeyColumn, content, capture, decl.Kind));
        }

        return new DataTableCatalog(tables, namespaces);
    }

    /// <summary>由源文件集投影（缺件/空集 ⇒ 空目录）。</summary>
    public static IDataTableCatalog FromFiles(IEnumerable<string>? paths)
    {
        var compilation = DeclaredProjectionSource.CompileFiles(paths);
        return compilation is null ? DataTableCatalog.Empty : FromCompilation(compilation);
    }
}
