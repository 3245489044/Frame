using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>
/// <c>[Product] &lt;productId&gt;: level=… | role=… | in=… | out=… | idempotency=…</c> 语法视图。
/// <para>只装声明事实（产品键 / 层 / 角色 / 字段契约 / 幂等键 / 面接受表 / 派生绑定）；层存在性、字段闭合、
/// 幂等键结构由闸A 校验，消费方（发射器 / 声明源）按此产出 <c>DeclaredGraph</c>。</para>
/// </summary>
/// <param name="DeriveId">派生绑定（<c>derive=</c>；null = 非派生镜像）。</param>
public sealed record UsharpProductDecl(
    string ProductId,
    string LevelId,
    string Role,
    IReadOnlyList<string> InFields,
    IReadOnlyList<string> OutFields,
    string IdempotencyKey,
    int Version,
    string? Stage,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> Accepts,
    string? DeriveId,
    string? Derives,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber)

{
    /// <summary>version= 在场状态与原文；非正整数为 Invalid，<see cref="Version"/> 保留缺省 1 兼容旧读取。</summary>
    public UsharpFieldParseResult<int> VersionField { get; init; }

    /// <summary>头部重复字段（first-winner 不变，仅诊断）。</summary>
    public IReadOnlyList<UsharpFieldIssue> FieldIssues { get; init; } = Array.Empty<UsharpFieldIssue>();

    /// <summary>无法解析续行的原始行号（与 <see cref="UnparsedLines"/> 同序）。</summary>
    public IReadOnlyList<int> UnparsedLineNumbers { get; init; } = Array.Empty<int>();

    /// <summary>投影单条 <c>[Product]</c>（无名 ⇒ null）。</summary>
    public static UsharpProductDecl? From(DslDeclaration d)
    {
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        var unparsed = new List<string>();
        foreach (var raw in d.Continuation)
        {
            var line = (raw ?? string.Empty).Trim();
            if (line.Length > 0) unparsed.Add(line);
        }

        var rawVersion = d.HasField(UsharpLanguage.ProductFieldVersion)
            ? d.Field(UsharpLanguage.ProductFieldVersion)
            : null;
        var versionField = UsharpLineReader.ParseIntField(rawVersion);
        if (versionField is { State: UsharpFieldState.Valid, Value: <= 0 })
            versionField = versionField with { State = UsharpFieldState.Invalid, Value = null };
        var version = versionField.IsValid ? versionField.Value ?? 1 : 1;

        return new UsharpProductDecl(
            d.Name.Trim(),
            (d.Field(UsharpLanguage.ProductFieldLevel) ?? string.Empty).Trim(),
            (d.Field(UsharpLanguage.ProductFieldRole) ?? string.Empty).Trim(),
            UsharpLineReader.SplitList(d.Field(UsharpLanguage.ProductFieldIn)),
            UsharpLineReader.SplitList(d.Field(UsharpLanguage.ProductFieldOut)),
            (d.Field(UsharpLanguage.ProductFieldIdempotency) ?? string.Empty).Trim(),
            version,
            UsharpLineReader.NullIfEmpty(d.Field(UsharpLanguage.ProductFieldStage)),
            UsharpLineReader.SplitList(d.Field(UsharpLanguage.ProductFieldDependsOn)),
            UsharpLineReader.SplitList(d.Field(UsharpLanguage.ProductFieldAccepts)),
            UsharpLineReader.NullIfEmpty(d.Field(UsharpLanguage.ProductFieldDerive)),
            UsharpLineReader.NullIfEmpty(d.Field(UsharpLanguage.ProductFieldDerives)),
            unparsed,
            d.SourceFile,
            d.LineNumber)
        {
            VersionField = versionField,
            FieldIssues = UsharpLineReader.DuplicateHeaderFields(d),
            UnparsedLineNumbers = UsharpLineReader.MapUnparsedLineNumbers(d, unparsed),
        };
    }
}

/// <summary>
/// <c>[Face] &lt;faceId&gt;: product=… | owner=… | channel=… | fields=…</c> 语法视图。
/// <para>面 = 产品的**肯定式可见性白名单**（owner/channel 一致即渲染，禁按 Role 二次猜测）；
/// 产品引用存在性与字段子集由闸A 校验。</para>
/// </summary>
public sealed record UsharpFaceDecl(
    string FaceId,
    string ProductId,
    IReadOnlyList<string> Owners,
    IReadOnlyList<string> Channels,
    IReadOnlyList<string> Fields,
    bool FieldsDeclared,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber)
{
    /// <summary>头部重复字段（first-winner 不变，仅诊断）。</summary>
    public IReadOnlyList<UsharpFieldIssue> FieldIssues { get; init; } = Array.Empty<UsharpFieldIssue>();

    /// <summary>无法解析续行的原始行号（与 <see cref="UnparsedLines"/> 同序）。</summary>
    public IReadOnlyList<int> UnparsedLineNumbers { get; init; } = Array.Empty<int>();

    /// <summary>投影单条 <c>[Face]</c>（无名 ⇒ null）。</summary>
    public static UsharpFaceDecl? From(DslDeclaration d)
    {
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        var unparsed = new List<string>();
        foreach (var raw in d.Continuation)
        {
            var line = (raw ?? string.Empty).Trim();
            if (line.Length > 0) unparsed.Add(line);
        }

        var rawFields = UsharpLineReader.NullIfEmpty(d.Field(UsharpLanguage.FaceFieldFields));

        return new UsharpFaceDecl(
            d.Name.Trim(),
            (d.Field(UsharpLanguage.FaceFieldProduct) ?? string.Empty).Trim(),
            UsharpLineReader.SplitList(d.Field(UsharpLanguage.FaceFieldOwner)),
            UsharpLineReader.SplitList(d.Field(UsharpLanguage.FaceFieldChannel)),
            UsharpLineReader.SplitList(rawFields),
            rawFields is not null,
            unparsed,
            d.SourceFile,
            d.LineNumber)
        {
            FieldIssues = UsharpLineReader.DuplicateHeaderFields(d),
            UnparsedLineNumbers = UsharpLineReader.MapUnparsedLineNumbers(d, unparsed),
        };
    }
}