using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>矩阵的一行：输出坐标 = 线性表达式（引用取坐标名；带 `'` 后缀视为 next-state）。</summary>
public sealed record UsharpMatrixRow(string OutputKey, string Expression, IReadOnlyList<string> InputRefs)
{
    /// <summary>从缩进行 `outKey = expr` 解析（首个 `=` 切分；输出键剥离 next-state 后缀 `'`）。</summary>
    public static UsharpMatrixRow? Parse(string line)
    {
        var bag = StrictKeyValueArguments.Parse(new[] { line }, skip: 0, comparer: StringComparer.Ordinal);
        if (bag.Fields.Count == 0) return null;

        var pair = bag.Fields.First();
        var output = pair.Key.TrimEnd('\'', '′').Trim();
        var expr = pair.Value.Trim();
        if (output.Length == 0 || expr.Length == 0) return null;

        // 切词权威 = UsharpIdentifier（与 [Space] 坐标行、线性表达式词法共用同一字符集）
        var refs = new List<string>();
        foreach (var name in UsharpIdentifier.Scan(expr))
            if (!refs.Contains(name, StringComparer.Ordinal)) refs.Add(name);
        return new UsharpMatrixRow(output, expr, refs);
    }
}

/// <summary>[Matrix] Name: over=&lt;SpaceId&gt; 的语法视图（空间上的一次变换：行=输出坐标，cell=权重/映射）。</summary>
public sealed record UsharpMatrixDecl(
    string MatrixId,
    string? OverSpaceId,
    IReadOnlyList<UsharpMatrixRow> Rows,
    string SourceFile,
    int LineNumber)
{
    /// <summary>
    /// 层处理器绑定（<c>process=&lt;ProcessId&gt;</c>；空 = 未绑定）——本矩阵即该层的处理代数。
    /// **加法式 init 属性**（不改位置参数）；一层恰一个声明者（多者 → US1011）。
    /// </summary>
    public string? ProcessId { get; init; }

    /// <summary>
    /// 全部续行原文（去空白；空行已剔除）——判据读法的层/规则/复合特征行由此解析
    /// （见 <see cref="UsharpDecisionDecl"/>）。**加法式 init 属性**（不改位置参数）。
    /// </summary>
    public IReadOnlyList<string> RawLines { get; init; } = Array.Empty<string>();

    /// <summary>无法解析为矩阵行的非空续行（原文 + 原始行号；判据行另由 Decision 解析）。</summary>
    public IReadOnlyList<UsharpLineIssue> UnparsedLineIssues { get; init; } = Array.Empty<UsharpLineIssue>();

    /// <summary>无法解析为矩阵行的续行原文（兼容视图；行号见 <see cref="UnparsedLineIssues"/>）。</summary>
    public IReadOnlyList<string> UnparsedLines
        => UnparsedLineIssues.Select(i => i.Text).ToList();

    public static UsharpMatrixDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.MatrixPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;
        var rows = new List<UsharpMatrixRow>();
        var rawLines = new List<string>();
        var unparsed = new List<UsharpLineIssue>();
        for (var index = 0; index < d.Continuation.Count; index++)
        {
            var line = d.Continuation[index].Trim();
            if (line.Length == 0) continue;
            rawLines.Add(line);
            if (line[0] == '#') continue;

            // 判据读法续行（layer/rule/cross）不进入线性表达式行集合：否则其 `=` 会被误切成行右式，
            // 并把伪输出键写进 UsharpGateModel 的写集（E1 施工计划 §2.2/§4）。
            if (UsharpLanguage.TryReadRowMarker(line, out _)) continue;

            var row = UsharpMatrixRow.Parse(line);
            if (row is not null) rows.Add(row);
            else unparsed.Add(new UsharpLineIssue(line, d.ContinuationLineAt(index)));
        }
        var over = UsharpFieldReader.Field(d, UsharpLanguage.FieldOver);
        return new UsharpMatrixDecl(d.Name, string.IsNullOrWhiteSpace(over) ? null : over.Trim(),
            rows, d.SourceFile, d.LineNumber)
        {
            ProcessId = d.HasField(UsharpLanguage.FieldProcess)
                ? UsharpFieldReader.Field(d, UsharpLanguage.FieldProcess).Trim()
                : null,
            RawLines = rawLines,
            UnparsedLineIssues = unparsed,
        };
    }

}
