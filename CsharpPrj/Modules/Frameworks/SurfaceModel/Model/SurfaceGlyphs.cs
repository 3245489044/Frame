#nullable enable

using ContractFramework.Observability;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 载体字形/占位词的中立来源（模型只存语义键，载体在此解析）。
/// <para>
/// 纪律：语义层禁出现具体字形；本类只提供「可断言、可替换」的占位/折叠文本。
/// 未知占位**不持有词面**：一律经 <see cref="UnknownTokens"/> 单源（框架缺省 ⊕ 产品声明两层解析），
/// 本类只把单源词面暴露为载体可用的中性入口（禁再手写「未知」/「-」/「N/A」）。
/// </para>
/// </summary>
public static class SurfaceGlyphs
{
    /// <summary>未知占位（宽载体：HTML/WinForms）——词面来自 <see cref="UnknownTokens.Unknown"/>。</summary>
    public static string Unknown => UnknownTokens.Unknown;

    /// <summary>未知占位（窄载体：ASCII/日志；仍可断言，不是裸 ?）——词面来自 <see cref="UnknownTokens.Narrow"/>。</summary>
    public static string UnknownNarrow => UnknownTokens.Narrow;

    /// <summary>未知占位样式类（声明驱动）——来自 <see cref="UnknownTokens.CssClass"/>。</summary>
    public static string UnknownCssClass => UnknownTokens.CssClass;

    /// <summary>折叠：展开态前缀（窄载体）。</summary>
    public const string FoldOpen = "[-]";

    /// <summary>折叠：收起态前缀（窄载体）。</summary>
    public const string FoldClosed = "[+]";

    /// <summary>结构缺失（载体映射未声明）的可见前缀。</summary>
    public const string MissingStructure = "未支持单元";

    /// <summary>窄载体不承载的装饰字形集合（▸/⊘/ℹ 等）；出现即降级。</summary>
    public static bool IsDecorative(char value) => value is '▸' or '▾' or '⊘' or 'ℹ' or '▶' or '⟳';
}
