#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>
/// 渲染面三态统一出口 —— 「空态 / 未就绪 / 失败」的单一实现。
/// <para>
/// 收敛各渲染器自写的空态片段、就绪矩阵与异常文案：空态经 <see cref="HtmlEmptyState"/>（模板 + 内嵌兜底），
/// 未就绪经 <see cref="HtmlBlocks.Notice"/>，失败统一为可归因文案。文本一律经引擎/块构建器编码（XSS 纪律一致）。
/// </para>
/// <para>零领域类型：能力键、标题、就绪文本、失败原因均由调用方给出。</para>
/// </summary>
public static class HtmlRenderFaces
{
    /// <summary>渲染空态（显式「空 ≠ 无」）：<paramref name="text"/> 经模板引擎编码。</summary>
    public static string Empty(IReadOnlyDictionary<string, string> templates, string text)
        => HtmlEmptyState.Render(templates, text);

    /// <summary>渲染空态为受信片段（单一实现 = <see cref="Empty"/>；业务侧不再手写 Trusted）。</summary>
    public static UiMarkup EmptyMarkup(IReadOnlyDictionary<string, string> templates, string text)
        => HtmlEmptyState.RenderMarkup(templates, text);

    /// <summary>渲染未就绪面（就绪矩阵 + 能力键注记）：正文/注记均经编码。</summary>
    public static string NotReady(
        string title,
        string readinessText,
        string? capability,
        string capabilityPrefix = "capability: ")
        => HtmlBlocks.Notice(
            "empty",
            title,
            readinessText,
            string.IsNullOrEmpty(capability) ? null : capabilityPrefix + capability);

    /// <summary>
    /// 渲染**区域级** deferred 占位（能力晚到时的合法区域内容）：区域根携带刷新协议与能力键，
    /// 页面按 <see cref="HtmlRefreshProtocol"/> 回投 <c>refresh</c> 后由宿主重渲染替换。
    /// <para>与 <see cref="NotReady"/> 的区别：本方法只替换**区域**，调用方不得用其替换整页外壳（G3）。</para>
    /// <para><paramref name="detail"/> 是**实时投影文本**（调用方每次现读就绪矩阵），禁止缓存或写死。</para>
    /// </summary>
    public static string Deferred(
        string capabilityKey,
        string refreshSlot,
        string title,
        string? detail,
        string? note = null,
        string? regionKey = null)
    {
        if (string.IsNullOrWhiteSpace(capabilityKey))
            throw new ArgumentException("能力键不得为空。", nameof(capabilityKey));
        if (string.IsNullOrWhiteSpace(refreshSlot))
            throw new ArgumentException("刷新槽键不得为空。", nameof(refreshSlot));

        var attrs = new MarkupAttrBatch()
            .Class("notice deferred", "deferred")
            .Data(HtmlRefreshProtocol.FaceAttribute, "deferred")
            .Data(HtmlRefreshProtocol.CapabilityAttribute, capabilityKey)
            .Data("poll-cmd", HtmlRefreshProtocol.Command)
            .Data("poll-subscribe", refreshSlot)
            .Data("refresh-throttle", HtmlRefreshProtocol.ThrottleMs.ToString(CultureInfo.InvariantCulture))
            .Data(HtmlRefreshProtocol.RegionAttribute, regionKey);

        var body = new StringBuilder();
        body.Append(MarkupTag.Element("div", null, UiMarkup.Trusted(MarkupTag.Text(title))));
        if (!string.IsNullOrEmpty(detail))
            body.Append(MarkupTag.Element(
                "pre",
                new MarkupAttrBatch().Class("mono", "mono"),
                UiMarkup.Trusted(MarkupTag.Text(detail))));
        if (!string.IsNullOrEmpty(note))
            body.Append(MarkupTag.Element("div", null, UiMarkup.Trusted(MarkupTag.Text(note))));

        return MarkupTag.Element("div", attrs, UiMarkup.Trusted(body.ToString()));
    }

    /// <summary>渲染失败面（可归因文案；异常分类由调用方完成后传入；格式串可注入）。</summary>
    public static string Failed(
        IReadOnlyDictionary<string, string> templates,
        string label,
        string message,
        string format = "（{0}：{1}）")
        => HtmlEmptyState.Render(templates, string.Format(System.Globalization.CultureInfo.InvariantCulture, format, label, message));
}
