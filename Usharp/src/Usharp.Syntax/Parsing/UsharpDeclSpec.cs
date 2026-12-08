namespace Usharp.Syntax;

/// <summary>行形状（B3 行分派表使用；B2 阶段先登记声明头字段集合，不做分派）。</summary>
public enum UsharpRowKind
{
    /// <summary>普通 <c>k=v</c> 字段行。</summary>
    FieldRow,

    /// <summary>段名/小节标题行（无字段）。</summary>
    Section,

    /// <summary>裸字段名行（无 <c>=</c>；Q2 裁决在 B3 决定允许忽略还是报错）。</summary>
    Bare,

    /// <summary>嵌套子项行（归属上一级，A4 子表承载）。</summary>
    Nested,
}

/// <summary>
/// 行规格（A3 行分派表的条目）：首词标记、边界策略、行形状、本行字段集、可选子行、是否无头段。
/// <para>B2 先落地字段集与形状登记；分派施加与子表承载随 B3。</para>
/// </summary>
public sealed record UsharpRowSpec(
    string Marker,
    UsharpMarkerBoundary Boundary,
    UsharpRowKind Kind,
    IReadOnlyList<UsharpFieldSpec> Fields,
    IReadOnlyList<UsharpRowSpec>? Children = null,
    bool Headless = false);

/// <summary>
/// 声明规格（A1 表驱动投影器的输入）：前缀、头字段集、续行规格表。
/// <para>公开 record 位置构造参数不变；本规格只服务「怎么读」，不改既有记录形状。</para>
/// </summary>
public sealed record UsharpDeclSpec(
    string Prefix,
    IReadOnlyList<UsharpFieldSpec> Header,
    IReadOnlyList<UsharpRowSpec> Rows);
