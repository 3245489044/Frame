using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>
/// <c>[ReadModel] &lt;modelId&gt;: source=… | version=… | ttl=… | projector=… | args=…</c> 语法视图。
/// <para>只装声明事实：版本源/投影器名/参数名表由闸A 校验，消费方（生成器）按此发射 <c>readModels</c> 段。</para>
/// </summary>
public sealed record UsharpReadModelDecl(
    string ModelId,
    IReadOnlyList<string> Sources,
    string Version,
    int? TtlMs,
    string? Projector,
    IReadOnlyList<string> Args,
    IReadOnlyList<string> Fields,
    bool FieldsDeclared,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber)
{
    /// <summary>ttl= 在场状态与原文（非正整数为 Invalid；<see cref="TtlMs"/> 仅在合法正数时赋值）。</summary>
    public UsharpFieldParseResult<int> Ttl { get; init; }

    /// <summary>头部重复字段（first-winner 不变，仅诊断）。</summary>
    public IReadOnlyList<UsharpFieldIssue> FieldIssues { get; init; } = Array.Empty<UsharpFieldIssue>();

    /// <summary>无法解析续行的原始行号（与 <see cref="UnparsedLines"/> 同序）。</summary>
    public IReadOnlyList<int> UnparsedLineNumbers { get; init; } = Array.Empty<int>();


    /// <summary>投影单条 <c>[ReadModel]</c>（无名 ⇒ null）。</summary>
    public static UsharpReadModelDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.ReadModelPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        var unparsed = UsharpLineReader.UnparsedWithLines(d);

        var ttlField = UsharpFieldReader.Int(d, UsharpLanguage.ReadModelFieldTtl);
        if (ttlField is { State: UsharpFieldState.Valid, Value: <= 0 })
            ttlField = ttlField with { State = UsharpFieldState.Invalid, Value = null };
        int? ttl = ttlField.IsValid ? ttlField.Value : null;

        var rawFields = UsharpFieldReader.Text(d, UsharpLanguage.ReadModelFieldFields);

        return new UsharpReadModelDecl(
            d.Name.Trim(),
            UsharpFieldReader.List(d, UsharpLanguage.ReadModelFieldSource, ',', '+'),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.ReadModelFieldVersion),
            ttl,
            UsharpFieldReader.Text(d, UsharpLanguage.ReadModelFieldProjector),
            UsharpFieldReader.List(d, UsharpLanguage.ReadModelFieldArgs),
            UsharpLineReader.SplitList(rawFields),
            rawFields is not null,
            unparsed.Lines,
            d.SourceFile,
            d.LineNumber)
        {
            Ttl = ttlField,
            FieldIssues = UsharpLineReader.DuplicateHeaderFields(d),
            UnparsedLineNumbers = unparsed.Numbers,
        };
    }
}
