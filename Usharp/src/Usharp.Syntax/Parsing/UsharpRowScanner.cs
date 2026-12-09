using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>
/// 声明续行扫描（**单源**）：把「遍历 <see cref="DslDeclaration.Continuation"/> + Trim + 跳过空行/注释 +
/// 绑定真实行号」这一在各声明投影器里重复的循环收敛为唯一入口。
/// <para>
/// 只负责「扫描」，不负责「归位/判据」：行形状（字段/坏行/子块）由调用方按需分派；
/// 需要保留注释行的消费方（如矩阵的 <c>RawLines</c>）另行遍历，不使用本入口。
/// </para>
/// </summary>
public static class UsharpRowScanner
{
    /// <summary>
    /// 非空且非 <c>#</c> 注释的续行（原文已 Trim）及其真实行号（缺失回退声明头行号）。
    /// 顺序 = 声明序。
    /// </summary>
    /// <param name="d">已解析的通用声明。</param>
    public static IEnumerable<(string Text, int Line)> Scan(DslDeclaration d)
    {
        ArgumentNullException.ThrowIfNull(d);

        for (var index = 0; index < d.Continuation.Count; index++)
        {
            var text = (d.Continuation[index] ?? string.Empty).Trim();
            if (text.Length == 0 || text[0] == '#') continue;
            yield return (text, d.ContinuationLineAt(index));
        }
    }

    /// <summary>
    /// 非空续行（**含** <c>#</c> 注释；原文已 Trim）及其真实行号。
    /// <para>供需保留注释行的消费方（如矩阵 <c>RawLines</c>）：注释是否参与解析由调用方自行判定。</para>
    /// </summary>
    /// <param name="d">已解析的通用声明。</param>
    public static IEnumerable<(string Text, int Line)> ScanAll(DslDeclaration d)
    {
        ArgumentNullException.ThrowIfNull(d);

        for (var index = 0; index < d.Continuation.Count; index++)
        {
            var text = (d.Continuation[index] ?? string.Empty).Trim();
            if (text.Length == 0) continue;
            yield return (text, d.ContinuationLineAt(index));
        }
    }
}