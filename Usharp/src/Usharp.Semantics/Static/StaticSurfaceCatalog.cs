using System;
using System.Collections.Generic;
using System.Linq;

namespace Usharp.Semantics;

/// <summary>
/// 声明面的**归属目录**（数据，不是代码）：面 Id → 该面独占的诊断码集。
/// <para>
/// 为什么需要「面」这一层：一个诊断码同时被两种消费者使用 —— CI 判回归、启动判准入。
/// 此前准入只看「本域文档里有没有 error」，于是「实现面承诺未兑现」（US1023）与
/// 「端口词表缺项」（US1020）被同一根绳子捆住：任意一条 red，节点端口面就整体 Unavailable，
/// 13 个节点域全不装配，150 条脚本一条都跑不了（2026-12-09 两次实测）。
/// </para>
/// <para>
/// 口径（保守优先）：**显式登记的面优先；未登记的码一律归属端口面**
/// （<see cref="NodePort"/>）。原因：语法/结构类错误（未知码）会直接让声明读不出来，
/// 若把它们排除在端口面之外，等于让真正的坏声明变成「不影响装配」—— 那是假绿。
/// </para>
/// </summary>
public sealed record StaticSurface(string Id, string Name, IReadOnlyList<string> Codes);

public static class StaticSurfaceCatalog
{
    /// <summary>节点端口面（<c>[Node] inports/outports</c> 的结构与词表）。未登记码默认归本面。</summary>
    public const string NodePort = "decl.node-port";

    /// <summary>实现面（声明承诺 ↔ C# 实现兑现、覆盖率、事实新鲜度）。</summary>
    public const string Impl = "decl.impl";

    /// <summary>豁免面（baseline 自身是否有效）。</summary>
    public const string Waiver = "decl.waiver";

    /// <summary>显式登记的面（顺序即输出顺序）。未在此出现的码按 <see cref="NodePort"/> 计。</summary>
    public static readonly IReadOnlyList<StaticSurface> All = new[]
    {
        new StaticSurface(NodePort, "节点端口面", new[]
        {
            UsharpDiagnosticCatalog.PortVocabularyUndeclared,
            UsharpDiagnosticCatalog.NodePortDeclConflict,
            UsharpDiagnosticCatalog.NodeNameDuplicate,
        }),
        new StaticSurface(Impl, "实现面", new[]
        {
            UsharpDiagnosticCatalog.NodeOutportUnrealized,
            UsharpDiagnosticCatalog.ImplFactsUnreadable,
            UsharpDiagnosticCatalog.FunctionPortUnrealized,
            UsharpDiagnosticCatalog.ImplCoverageGap,
            UsharpDiagnosticCatalog.ImplFactsStale,
        }),
        new StaticSurface(Waiver, "豁免面", new[]
        {
            UsharpDiagnosticCatalog.WaiverInvalid,
            UsharpDiagnosticCatalog.WaiverUnmatched,
        }),
    };

    /// <summary>码 → 面 Id（显式登记优先，未登记 ⇒ <see cref="NodePort"/>）。</summary>
    public static string OwnerOf(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return NodePort;
        foreach (var surface in All)
            if (surface.Codes.Contains(code, StringComparer.OrdinalIgnoreCase))
                return surface.Id;
        return NodePort;
    }

    /// <summary>本面是否拥有该码（准入判据的唯一读取面）。</summary>
    public static bool Owns(string surfaceId, string code)
        => string.Equals(OwnerOf(code), surfaceId, StringComparison.OrdinalIgnoreCase);

    /// <summary>取面定义（未登记 Id ⇒ null，调用方须显式处理未知面，禁静默当全可用）。</summary>
    public static StaticSurface? Find(string? surfaceId)
        => string.IsNullOrWhiteSpace(surfaceId)
            ? null
            : All.FirstOrDefault(s => string.Equals(s.Id, surfaceId, StringComparison.OrdinalIgnoreCase));
}
