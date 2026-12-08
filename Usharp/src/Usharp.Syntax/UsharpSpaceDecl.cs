using System.Text.RegularExpressions;
using Plate.DslMethod.Model;
using Plate.DslMethod.Parsing;

namespace Usharp.Syntax;

/// <summary>空间种类（键型 = 无值域、不可比较；值型 = 有值域、可量化；词元型 = 有词元集、不可量化）。</summary>
public enum UsharpSpaceKind
{
    /// <summary>键型空间：坐标是名字（步骤键 / op 键），无值域。</summary>
    Keys,

    /// <summary>值型空间：坐标有值域（flag/ordinal/numeric），可量化。</summary>
    Values,

    /// <summary>词元型空间（<c>kind=terms</c>）：坐标带词元集（命名枚举）与象限归属，装配为判据读法。</summary>
    Terms,
}

/// <summary>空间的一个坐标轴（值型带值类与值域；键型只有名字；词元型带象限与词元集）。</summary>
public sealed record UsharpAxis(string Name, string? ValueKind = null, double? Min = null, double? Max = null)
{
    /// <summary>是否键型坐标（无值类）。</summary>
    public bool IsKey => ValueKind is null;

    /// <summary>象限归属（<c>zone=</c>；仅 <c>kind=terms</c> 空间；null = 未声明，闸A <c>US1101</c>）。</summary>
    public string? Zone { get; init; }

    /// <summary>词元集（仅 <c>kind=terms</c> 空间；空表 = 未声明词元，闸A <c>US1101</c>）。</summary>
    public IReadOnlyList<string> Terms { get; init; } = Array.Empty<string>();
}

/// <summary>包含声明的一条：<c>contains=&lt;ParentSpaceId&gt;:&lt;EdgeType&gt;</c>（子空间 → 父空间 + 包含边类型）。</summary>
/// <param name="ParentSpaceId">父空间 Id（本空间是其坐标子集）。</param>
/// <param name="EdgeType">包含边类型（喂 <c>HierarchyContainment.ContainsEdgeType</c>；不可为空）。</param>
public sealed record UsharpContainmentDecl(string ParentSpaceId, string EdgeType)
{
    /// <summary>
    /// 解析 <c>&lt;Id&gt;:&lt;EdgeType&gt;</c> 列表（同一字面量形状复用：<c>[Space] contains=</c> 的第二分量 = 父空间，
    /// <c>[Flow] connects=</c> 的第二分量 = 上游流号）。按 <c>;</c> 分段（与 <c>[Obs] enum=</c> 同一约定：
    /// <c>|</c> 与 <c>,</c> 已被字段/列表占用）；只做「名 : 边类型」的首次切分，形状校验留给闸A。
    /// </summary>
    public static IReadOnlyList<UsharpContainmentDecl> ParseList(string? field)
    {
        if (string.IsNullOrWhiteSpace(field)) return Array.Empty<UsharpContainmentDecl>();

        var items = new List<UsharpContainmentDecl>();
        foreach (var segment in UsharpLanguage.SplitSegments(field))
        {
            var (id, edgeType) = UsharpLanguage.SplitPair(segment);
            items.Add(new UsharpContainmentDecl(id, edgeType));
        }
        return items;
    }
}

/// <summary>[Space] Name: kind=keys|values 的语法视图（缩进块逐行声明坐标）。</summary>
public sealed record UsharpSpaceDecl(
    string SpaceId,
    UsharpSpaceKind Kind,
    IReadOnlyList<UsharpAxis> Axes,
    string SourceFile,
    int LineNumber)
{
    /// <summary>
    /// 划分归属声明（<c>contains=</c>；空表 = 顶层空间）。**加法式 init 属性**（不改位置参数）：
    /// 一条 = 一个父空间；同一声明多父层时按 <c>;</c> 分段逐条登记。
    /// </summary>
    public IReadOnlyList<UsharpContainmentDecl> Contains { get; init; } = Array.Empty<UsharpContainmentDecl>();

    /// <summary>
    /// <c>kind=</c> 字段原文（null = 缺省）——「在场但非法」据其报 <c>US0006</c>，不静默降级为值型空间。
    /// </summary>
    public string? KindRaw { get; init; }

    /// <summary>
    /// 缩进块内无法解析的坐标行原文（空表 = 全部解析成功）——据其报 <c>US0007</c>，禁止静默丢弃声明行。
    /// </summary>
    public IReadOnlyList<string> UnparsedLines { get; init; } = Array.Empty<string>();

    /// <summary>坏坐标行及原始行号（与 <see cref="UnparsedLines"/> 同序）。</summary>
    public IReadOnlyList<UsharpLineIssue> UnparsedLineIssues { get; init; } = Array.Empty<UsharpLineIssue>();

    private static readonly Regex AxisRegex = new(
        $"^(?<name>{UsharpIdentifier.Pattern})\\s*(?::\\s*(?<kind>[A-Za-z]+))?\\s*(?:\\(\\s*(?<min>-?[\\d.]+)\\s*\\.\\.\\s*(?<max>-?[\\d.]+)\\s*\\))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// 词元行文法（仅 <c>kind=terms</c>）：<c>&lt;轴&gt; | zone=&lt;象限&gt; | terms=&lt;t1&gt;,&lt;t2&gt;</c>
    /// —— 字段序无关、字段可省（在场但非法由闸A <c>US1101</c> 报，不静默丢弃声明行）。
    /// </summary>
    private static readonly Regex TermAxisRegex = new(
        $"^(?<name>{UsharpIdentifier.Pattern})\\s*(?<rest>(\\|.*)?)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>解析一条词元行（未识别字段 ⇒ false，交由调用方记入 <see cref="UsharpSpaceDecl.UnparsedLines"/>）。</summary>
    private static bool TryParseTermAxis(string line, out UsharpAxis axis)
    {
        axis = null!;
        var m = TermAxisRegex.Match(line);
        if (!m.Success) return false;

        string? zone = null;
        var terms = new List<string>();
        var rest = m.Groups["rest"].Value ?? string.Empty;
        foreach (var segment in rest.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // `k=v` 切分单源 = 解析器字段词法（本读法不接受散文段：无 `=` 即形状非法，不静默丢弃）。
            var kv = FieldParser.TryParsePart(segment);
            if (kv is null) return false;

            var (key, value) = (kv.Value.Key, kv.Value.Value);
            if (string.Equals(key, UsharpLanguage.FieldZone, StringComparison.OrdinalIgnoreCase))
            {
                zone = string.IsNullOrWhiteSpace(value) ? null : value;
                continue;
            }
            if (string.Equals(key, UsharpLanguage.FieldTerms, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var term in UsharpLineReader.SplitList(value, ','))
                    terms.Add(term);
                continue;
            }
            return false;   // 未识别字段：不静默丢弃（既有 US0007 通道报出）
        }

        axis = new UsharpAxis(m.Groups["name"].Value) { Zone = zone, Terms = terms };
        return true;
    }

    public static UsharpSpaceDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.SpacePrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;
        var kindRaw = UsharpFieldReader.Field(d, UsharpLanguage.FieldKind)?.Trim();
        var declared = string.IsNullOrWhiteSpace(kindRaw) ? null : kindRaw;

        // kind= 在场但非法：只留诊断通道（US0006），**不做坐标装配** —— 否则非法声明会被
        // 静默降级为值型空间并照常产出一批轴，形成「已报错却仍生效」的第二真源。
        // 但坏续行仍须收集（E32），不能因提前 return 而在语法层消失。
        var kindInvalid = declared is not null
            && !UsharpLanguage.SpaceKinds.Contains(declared, StringComparer.OrdinalIgnoreCase);
        var kind = string.Equals(kindRaw, UsharpLanguage.KindKeys, StringComparison.OrdinalIgnoreCase) ? UsharpSpaceKind.Keys
            : string.Equals(kindRaw, UsharpLanguage.KindTerms, StringComparison.OrdinalIgnoreCase) ? UsharpSpaceKind.Terms
            : UsharpSpaceKind.Values;

        var axes = new List<UsharpAxis>();
        var unparsed = new List<string>();
        var unparsedIssues = new List<UsharpLineIssue>();
        for (var lineIndex = 0; lineIndex < d.Continuation.Count; lineIndex++)
        {
            var line = d.Continuation[lineIndex].Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var lineNumber = d.ContinuationLineAt(lineIndex);
            void BadLine()
            {
                unparsed.Add(line);
                unparsedIssues.Add(new UsharpLineIssue(line, lineNumber));
            }

            if (kindInvalid)
            {
                // 非法 kind 不装配任何轴；所有非空续行都作为该声明体的不可解析事实保留。
                BadLine();
                continue;
            }

            if (kind == UsharpSpaceKind.Terms)
            {
                // 词元行（独立文法，不并入 keys/values 的 AxisRegex ⇒ 既有两读法零回归）。
                if (!TryParseTermAxis(line, out var termAxis))
                {
                    BadLine();
                    continue;
                }
                axes.Add(termAxis);
                continue;
            }

            var m = AxisRegex.Match(line);
            if (!m.Success)
            {
                BadLine();
                continue;
            }
            var valueKind = kind == UsharpSpaceKind.Keys ? null
                : (m.Groups["kind"].Success ? m.Groups["kind"].Value.ToLowerInvariant() : "numeric");
            double? min = null;
            if (m.Groups["min"].Success)
            {
                if (double.TryParse(m.Groups["min"].Value, out var mn)) min = mn;
                else BadLine();   // 值域解析失败不得静默变「无界」（E-7）
            }

            double? max = null;
            if (m.Groups["max"].Success)
            {
                if (double.TryParse(m.Groups["max"].Value, out var mx)) max = mx;
                else BadLine();
            }
            axes.Add(new UsharpAxis(m.Groups["name"].Value, valueKind, min, max));
        }
        var contains = UsharpContainmentDecl.ParseList(UsharpFieldReader.Field(d, UsharpLanguage.FieldContains));

        return new UsharpSpaceDecl(d.Name, kind, axes, d.SourceFile, d.LineNumber)
        {
            Contains = contains,
            KindRaw = declared,
            UnparsedLines = unparsed,
            UnparsedLineIssues = unparsedIssues,
        };
    }
}
