namespace Usharp.Syntax;

/// <summary>
/// B2 纯 schema 声明的字段规格目录：每个声明把「字段名 + 姿态 + 词表/分隔符」登记一次，
/// 投影器经 <see cref="UsharpFieldReader"/> 统一读取，不再逐字段手写取值样板。
/// <para>目录只服务头字段读取；续行坏行集合仍由各声明既有路径收集（B3 行分派表统一施加）。</para>
/// </summary>
public static class UsharpDeclCatalog
{
    /// <summary>[Segment] 字段规格（group/target 双兼容键由投影器兜底；order/band/allow_empty 为三态字段）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Segment = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldGroup, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldTarget, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldOrder, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldBand, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldWhen, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldRequirement, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldAllowEmpty, UsharpFieldType.Bool, UsharpBoolLexicon.OnOff),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldAliases, UsharpFieldType.List, Separators: new[] { ',', ' ' }),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldToggle, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldProvider, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldExpand, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldField, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldType, UsharpFieldType.Enum, Allowed: SegmentTypes),
    };

    /// <summary>[ReadModel] 字段规格（ttl 非正整数由投影器判 Invalid；source 逗号或 <c>+</c> 分隔）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> ReadModel = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldSource, UsharpFieldType.List, Separators: new[] { ',', '+' }),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldVersion, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldTtl, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldProjector, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldArgs, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldFields, UsharpFieldType.List),
    };

    /// <summary>[NameSpace] 字段规格（prefix 空串可合法，故为 Text 而非 TextOrNull）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> NameSpace = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldPrefix, UsharpFieldType.Text),
    };

    /// <summary>[Config] 字段规格（value 为叶标量；续行条目由 <see cref="UsharpContinuation"/> 收集）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Config = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldValue, UsharpFieldType.TextOrNull),
    };

    /// <summary>[Const] 字段规格（kind/modifier/valueType 缺省回退到既有默认值）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Const = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.ConstFieldKind, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ConstFieldModifier, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ConstFieldValueType, UsharpFieldType.Text),
    };

    /// <summary>[Product] 字段规格（version 非法回退 1；stage/derive/derives 可空）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Product = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.ProductFieldLevel, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldRole, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldIn, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldOut, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldIdempotency, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldVersion, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldStage, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldDependsOn, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldAccepts, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldDerive, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldDerives, UsharpFieldType.Text),
    };

    /// <summary>Segment 类型受控词表（与 <see cref="UsharpLanguage.SegmentTypes"/> 同源）。</summary>
    private static IReadOnlyList<string> SegmentTypes => UsharpLanguage.SegmentTypes;
}
