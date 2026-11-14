namespace Modules.Hardware.Shader;

/// <summary>声明面 token 的注入格式（受控词，逐项对应一种 HLSL 字面量形态）。</summary>
public enum ShaderTokenFormat
{
    /// <summary>一位小数（<c>0.0</c>）。</summary>
    Fixed1,

    /// <summary>两位小数（<c>0.00</c>）。</summary>
    Fixed2,

    /// <summary>无符号整数字面量（带 <c>u</c> 后缀）。</summary>
    UInt,

    /// <summary>原样文本（片段/表达式），不做数值格式化。</summary>
    Raw,
}

/// <summary>
/// 一个可注入常量：token 名（正文写作 <c>__NAME__</c>）、格式、以及该值的唯一来源符号。
/// <para><see cref="Source"/> 只作可追溯登记（生成物里原样保留）；值本身仍由消费方按格式供给，
/// 框架不解析符号，避免把产品常量搬进通用层。</para>
/// </summary>
public sealed record ShaderSourceConstant(string Token, ShaderTokenFormat Format, string Source);

/// <summary>阶段正文的一个有序段（<see cref="Line"/> 为声明文件内的 1 起行号，用于 <c>#line</c> 回指）。</summary>
public sealed record ShaderSourceSection(int Line, string Text);

/// <summary>一个着色器阶段的声明：正文段 + 可注入常量表。</summary>
/// <param name="Id">阶段标识（诊断名，如 <c>SurfacePixel</c>）。</param>
/// <param name="Origin">正文来源（声明文件的仓库相对路径）。</param>
/// <param name="Sections">有序正文段。</param>
/// <param name="Constants">常量表（token 唯一）。</param>
public sealed record ShaderSourceStage(
    string Id,
    string Origin,
    ShaderSourceSection[] Sections,
    ShaderSourceConstant[] Constants);

/// <summary>声明面生成物（<c>shader.generated.json</c>）：消费方只读本类型，不回读声明文件。</summary>
public sealed record ShaderSourceProgram(int Version, ShaderSourceStage[] Stages)
{
    /// <summary>生成物 schema 版本（消费方版本不符即拒绝装载）。</summary>
    public const int CurrentVersion = 1;
}

/// <summary>
/// 注入值：数值（按声明格式渲染）或原样文本（<see cref="ShaderTokenFormat.Raw"/>）。
/// <para>两种形态互斥，由 <see cref="IsRaw"/> 唯一判定，避免「数值当文本/文本当数值」静默通过。</para>
/// </summary>
public readonly record struct ShaderTokenValue
{
    private ShaderTokenValue(double number, string? raw)
    {
        Number = number;
        Raw = raw;
    }

    /// <summary>数值形态的值（<see cref="IsRaw"/> 为 false 时有效）。</summary>
    public double Number { get; }

    /// <summary>原样文本（<see cref="IsRaw"/> 为 true 时非空）。</summary>
    public string? Raw { get; }

    /// <summary>是否为原样文本形态。</summary>
    public bool IsRaw => Raw is not null;

    /// <summary>数值形态。</summary>
    public static ShaderTokenValue Of(double number) => new(number, null);

    /// <summary>原样文本形态。</summary>
    public static ShaderTokenValue Of(string text)
        => new(double.NaN, text ?? throw new ArgumentNullException(nameof(text)));
}
