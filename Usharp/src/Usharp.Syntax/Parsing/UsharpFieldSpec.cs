namespace Usharp.Syntax;

/// <summary>字段姿态（B2 schema 表化的字段类型；三态只在 <see cref="UsharpFieldReader"/> 一处决定）。</summary>
public enum UsharpFieldType
{
    /// <summary>非空文本；空串/缺省 ⇒ null。</summary>
    Text,

    /// <summary>可空文本（原样保留，空串可作为合法值时使用）。</summary>
    TextOrNull,

    /// <summary>分隔符列表（去空去空白）。</summary>
    List,

    /// <summary>整数（不变文化；非法不猜值）。</summary>
    Int,

    /// <summary>布尔（词表由 <see cref="UsharpFieldSpec.BoolLexicon"/> 显式声明）。</summary>
    Bool,

    /// <summary>受控词（取值须落在 <see cref="UsharpFieldSpec.Allowed"/> 内）。</summary>
    Enum,

    /// <summary><c>左:右</c> 引用对（RefPair 拆为左右两段）。</summary>
    RefPair,
}

/// <summary>
/// 单个字段的读取规格（B2 表化的最小单元）：字段名、姿态、词表、允许集、缺省、必填、列表分隔符。
/// <para>只声明「怎么读」；winner 单源 = <see cref="Plate.DslMethod.Parsing.DslParser"/> 的续行合并口径
/// （同名头/续行：首个胜；重复键记 <see cref="UsharpIssueKind.DuplicateKey"/>），本记录不设 Winner 字段。</para>
/// </summary>
/// <param name="Key">字段名（只在本表出现，禁止投影器内手写字面量）。</param>
/// <param name="Type">字段姿态。</param>
/// <param name="BoolLexicon">布尔词表（仅 <see cref="UsharpFieldType.Bool"/> 生效）。</param>
/// <param name="Allowed">受控词允许集（仅 <see cref="UsharpFieldType.Enum"/> 生效）。</param>
/// <param name="Default">缺省值（仅当字段缺省时由 reader 施加；非法值不回退到缺省）。</param>
/// <param name="Required">是否必填（缺失记 <see cref="UsharpIssueKind.MissingRequired"/>）。</param>
/// <param name="Separators">列表分隔符（仅 <see cref="UsharpFieldType.List"/> 生效）；null ⇒ <c>,</c>+<c>;</c>。</param>
/// <param name="Shape">额外形状校验（可选；签名与 <see cref="UsharpLineReader"/> 既有校验一致）。</param>
public sealed record UsharpFieldSpec(
    string Key,
    UsharpFieldType Type,
    UsharpBoolLexicon BoolLexicon = UsharpBoolLexicon.NumericYes,
    IReadOnlyList<string>? Allowed = null,
    string? Default = null,
    bool Required = false,
    char[]? Separators = null,
    Func<string, bool>? Shape = null);
