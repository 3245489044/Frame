#nullable enable

using System;
using System.Collections.Generic;
using Modules.Parsing.Markup;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 区域空态载体（通用件，唯一实现）：DOM 恒在 + 原因码透传。
/// <para>纪律（TH-23 / NoSilentOutlet）：空区域不得只产空片段；<c>data-empty-reason</c> 必非空，
/// 缺原因 ⇒ 抛（由调用方给显式原因码或命名默认值，禁压平为空串）。</para>
/// <para>零领域词、零 I/O：文案由调用方算好后传入（文案来源不在本层）。</para>
/// </summary>
public static class HtmlRegionEmptySurface
{
    /// <summary>区域空态根节点类名（CSS 契约，禁改名）。</summary>
    public const string CssClass = "region-empty";

    /// <summary>区域空态原因码属性名（跨载体判据载体，写点唯一 = 本类）。</summary>
    public const string ReasonAttribute = "data-empty-reason";

    /// <summary>区域空态标记属性名。</summary>
    public const string EmptyAttribute = "data-empty";

    /// <summary>构造区域空态节点（<paramref name="reasonCode"/> 空白 ⇒ 抛）。</summary>
    /// <param name="reasonCode">空因码（非空白；词表由调用方域声明）。</param>
    /// <param name="text">可见文案（调用方已解析；禁空串冒充正常内容）。</param>
    public static UiNode Node(string reasonCode, string text)
    {
        if (string.IsNullOrWhiteSpace(reasonCode))
        {
            throw new ArgumentException("区域空态必须给原因码（禁压平为空串）", nameof(reasonCode));
        }

        ArgumentNullException.ThrowIfNull(text);
        return new UiNode(
            "div",
            CssClass,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["class"] = CssClass,
                [EmptyAttribute] = "1",
                [ReasonAttribute] = reasonCode,
            },
            text,
            new List<UiNode>(),
            null);
    }

    /// <summary>构造区域空态受信片段（<see cref="Node"/> 序列化；唯一字符串出口）。</summary>
    /// <param name="reasonCode">空因码（非空白）。</param>
    /// <param name="text">可见文案。</param>
    public static UiMarkup Render(string reasonCode, string text)
        => UiMarkup.Trusted(UiFragmentWriter.Serialize(Node(reasonCode, text)));
}
