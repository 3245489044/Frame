using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Operation.DataStoreDriven.Abstractions;
using Usharp.Semantics;

namespace Usharp.Adapters.Declarations;

/// <summary>
/// 声明投影源：磁盘路径集 → 一次编译（吸收各 <c>FromFiles</c> 的 <c>Exists+ReadAllText+Compile</c> 样板）。
/// <para>空集不编译（调用方据 <c>Empty</c> 回落）；同一路径集只编译一次由 <see cref="UsharpTableProjection"/> 保证。</para>
/// </summary>
public static class DeclaredProjectionSource
{
    /// <summary>读盘并编译（缺件/空集 ⇒ null，调用方回落 <c>Empty</c>）。</summary>
    public static UsharpCompilation? CompileFiles(IEnumerable<string>? paths)
    {
        var files = (paths ?? Enumerable.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .ToList();
        return files.Count == 0 ? null : UsharpCompilation.CompileFiles(files);
    }
}

/// <summary>
/// <c>[Table]</c> 三投影：**同一份 <c>tables.ushar</c> 只编译一次**，同时产出列 DDL 源、写面源与表描述目录。
/// </summary>
/// <param name="Schema">列 DDL 源（建表）。</param>
/// <param name="WriteSpec">写面源（行写权限）。</param>
/// <param name="Catalog">表描述目录（族 / 物理名 / 键列 / 内容列 / 采集策略）。</param>
public readonly record struct TableProjectionBundle(
    ITableSchemaSource Schema,
    ITableWriteSpecSource WriteSpec,
    IDataTableCatalog Catalog)
{
    /// <summary>空三投影（声明缺件）。</summary>
    public static TableProjectionBundle Empty { get; } = new(
        UsharpTableSchemaSource.Empty,
        UsharpTableWriteSpecSource.Empty,
        DataTableCatalog.Empty);
}

/// <summary>
/// <c>[Table]</c> 三投影工厂：**同一份 <c>tables.ushar</c> 只编译一次**，同时产出列 DDL 源、写面源与表描述目录。
/// </summary>
public static class UsharpTableProjection
{
    /// <summary>由同一编译产物产出三投影（不重复编译）。</summary>
    public static TableProjectionBundle FromCompilationBundle(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (compilation.HasErrors)
        {
            // 三投影只发布一次诊断，避免同一坏声明重复告警。
            UsharpProjectionDiagnostics.Report(compilation.Diagnostics);
            return TableProjectionBundle.Empty;
        }

        return new TableProjectionBundle(
            UsharpTableSchemaSource.FromCompilation(compilation),
            UsharpTableWriteSpecSource.FromCompilation(compilation),
            UsharpDataTableCatalog.FromCompilation(compilation));
    }

    /// <summary>由同一批源文件产出三投影（一次读盘 + 一次编译；空集 ⇒ 空三投影）。</summary>
    public static TableProjectionBundle FromFilesBundle(IEnumerable<string>? paths)
    {
        var compilation = DeclaredProjectionSource.CompileFiles(paths);
        return compilation is null ? TableProjectionBundle.Empty : FromCompilationBundle(compilation);
    }
}
