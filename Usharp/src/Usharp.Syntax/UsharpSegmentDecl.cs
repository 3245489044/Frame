using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>
/// <c>[Segment] key: group=… | order=… | when=… | requirement=… | allow_empty=… | aliases=… | toggle=… | provider=… | field=… | type=…</c>
/// 的语法视图（提示词段声明面）。
/// <para>
/// 段键/组/序/适用性/需求量/可空/别名/开关/<b>DTO 字段名/字段类型</b>的唯一声明点；契约判定、前置门、
/// 快照、必填端口派生、读模型字段表全部由本声明派生，禁止在流程里手写第二份（对齐 <c>Strategy.SingleImplementation</c>）。
/// </para>
/// <para>
/// <c>expand=band</c> 表示「L0 分段族模板行」（<c>prompt.l0.*</c>）：由档案 bands 展开为逐段声明，
/// 声明面不穷举动态段集合。
/// </para>
/// <para>
/// 归属 = 语法层（与 <c>[ReadModel]</c>/<c>[Command]</c> 同层）：任何一次编译（含 DeclaredBundle 单点编译）
/// 都能读到本 facet，`[ReadModel] fields=` 的跨声明闭合因此可判。
/// </para>
/// </summary>
public sealed record UsharpSegmentDecl(
    string Key,
    string? Group,
    int Order,
    string? When,
    string? Requirement,
    bool AllowEmpty,
    IReadOnlyList<string> Aliases,
    string? Toggle,
    string? Provider,
    int Band,
    bool ExpandBands,
    string? Field,
    string? Type,
    string SourceFile,
    int LineNumber)
{
    /// <summary>order= 状态；缺省沿用 band≥0 ? band : -1，非法时 <see cref="Order"/> 保留同一回退值。</summary>
    public UsharpFieldParseResult<int> OrderField { get; init; }

    /// <summary>band= 状态；缺省/非法均不在此猜测，<see cref="Band"/> 保持 -1。</summary>
    public UsharpFieldParseResult<int> BandField { get; init; }

    /// <summary>allow_empty= 状态（OnOff 词表；非法不得静默当 false）。</summary>
    public UsharpFieldParseResult<bool> AllowEmptyField { get; init; }

    /// <summary>头部重复字段（first-winner 不变，仅诊断）。</summary>
    public IReadOnlyList<UsharpFieldIssue> FieldIssues { get; init; } = Array.Empty<UsharpFieldIssue>();


    /// <summary>由 <c>[Segment]</c> 声明投影（无名 → null，由闸A 报出）。</summary>
    public static UsharpSegmentDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.SegmentPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        var bandField = UsharpFieldReader.Int(d, UsharpLanguage.SegmentFieldBand);
        var band = bandField.IsValid ? bandField.Value ?? -1 : -1;

        var orderField = UsharpFieldReader.Int(d, UsharpLanguage.SegmentFieldOrder);
        var order = orderField.IsValid ? orderField.Value ?? -1 : band >= 0 ? band : -1;

        var allowEmpty = UsharpFieldReader.Bool(
            d, UsharpLanguage.SegmentFieldAllowEmpty, UsharpBoolLexicon.OnOff);

        return new UsharpSegmentDecl(
            d.Name.Trim(),
            UsharpFieldReader.Text(d, UsharpLanguage.SegmentFieldGroup)
                ?? UsharpFieldReader.Text(d, UsharpLanguage.SegmentFieldTarget),
            order,
            UsharpFieldReader.Text(d, UsharpLanguage.SegmentFieldWhen),
            UsharpFieldReader.Text(d, UsharpLanguage.SegmentFieldRequirement),
            allowEmpty.Value ?? false,
            UsharpFieldReader.List(d, UsharpLanguage.SegmentFieldAliases, ',', ' '),
            UsharpFieldReader.Text(d, UsharpLanguage.SegmentFieldToggle),
            UsharpFieldReader.Text(d, UsharpLanguage.SegmentFieldProvider),
            band,
            string.Equals(UsharpFieldReader.Text(d, UsharpLanguage.SegmentFieldExpand),
                UsharpLanguage.SegmentExpandBands, StringComparison.OrdinalIgnoreCase),
            UsharpFieldReader.Text(d, UsharpLanguage.SegmentFieldField),
            UsharpFieldReader.Text(d, UsharpLanguage.SegmentFieldType),
            d.SourceFile,
            d.LineNumber)
        {
            OrderField = orderField,
            BandField = bandField,
            AllowEmptyField = allowEmpty,
            FieldIssues = UsharpLineReader.DuplicateHeaderFields(d),
        };
    }
}
