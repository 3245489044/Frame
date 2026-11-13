using System;

namespace ContractFramework.Observability;

/// <summary>
/// 占位词单源解析失败（可归因：受控码 + 资源名 + 键）。禁以「空词表 / 空串」兜底降级。
/// <para>继承 <see cref="InvalidOperationException"/>：既有按异常类型的既有捕获面语义不变，新增 <see cref="Code"/> 供判据/门禁判读。</para>
/// </summary>
public sealed class UnknownTokensException : InvalidOperationException
{
    /// <summary>构造（受控码 + 文案 + 归因）。</summary>
    /// <param name="code">受控码（见 <see cref="UnknownTokensErrorCodes"/>）。</param>
    /// <param name="message">失败文案（含资源名/键）。</param>
    /// <param name="resourceSource">归因资源名（嵌入资源全名，或框架缺省后缀）。</param>
    /// <param name="key">归因键（token 键 / 维度名）。</param>
    public UnknownTokensException(string code, string message, string? resourceSource = null, string? key = null)
        : base(message)
    {
        Code = code;
        ResourceSource = resourceSource;
        Key = key;
    }

    /// <summary>受控码。</summary>
    public string Code { get; }

    /// <summary>归因资源名（嵌入资源全名，或框架缺省后缀）。</summary>
    public string? ResourceSource { get; }

    /// <summary>归因键（token 键 / 维度名）。</summary>
    public string? Key { get; }
}

/// <summary>占位词单源受控码（判据/门禁取值；禁以异常文本外观表达失败类别）。</summary>
public static class UnknownTokensErrorCodes
{
    /// <summary>框架缺省声明资源缺失（本程序集未嵌入 / 名称不匹配）。</summary>
    public const string FrameworkDefaultMissing = "unknown_tokens.framework_default_missing";

    /// <summary>框架缺省声明非法（JSON 语法 / 维度 token 名为空）。</summary>
    public const string FrameworkDefaultInvalid = "unknown_tokens.framework_default_invalid";

    /// <summary>产品覆盖声明非法（JSON 语法 / 维度 token 名为空）。</summary>
    public const string ProductOverrideInvalid = "unknown_tokens.product_override_invalid";

    /// <summary>合并后缺必备 token（unknown / dash / narrow）。</summary>
    public const string TokenMissing = "unknown_tokens.token_missing";

    /// <summary>合并后缺 cssClass。</summary>
    public const string CssClassMissing = "unknown_tokens.cssclass_missing";

    /// <summary>维度声明指向未声明 token。</summary>
    public const string DimensionUndeclared = "unknown_tokens.dimension_undeclared";
}

/// <summary>
/// 占位词单源解析结论（可判定「产品是否覆盖」与「是否发生过解析后补绑」）。
/// </summary>
/// <param name="FrameworkSource">框架缺省声明资源名。</param>
/// <param name="ProductSource">产品覆盖声明资源名（未覆盖 ⇒ null）。</param>
/// <param name="ProductOverrideApplied">产品覆盖是否生效（false ⇒ 框架缺省在生效）。</param>
/// <param name="TokenCount">合并后 token 数。</param>
/// <param name="DimensionCount">合并后维度绑定数。</param>
/// <param name="ReplacedAfterResolve">是否发生过「已解析后再补绑」（异常顺序的诊断可见化）。</param>
public sealed record UnknownTokensResolution(
    string FrameworkSource,
    string? ProductSource,
    bool ProductOverrideApplied,
    int TokenCount,
    int DimensionCount,
    bool ReplacedAfterResolve);
