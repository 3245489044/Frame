#nullable enable

using System;
using System.Globalization;
using System.Text;

namespace SurfacePaint.Contracts;

/// <summary>背板采集判定（「成功」的唯一取值域：只有 Content/Partial 才算成功）。</summary>
public enum SurfaceCaptureVerdict
{
    /// <summary>没有可核对的像素事实（不可用；必须带 <see cref="SurfaceCaptureReason"/>）。</summary>
    Unavailable = 0,

    /// <summary>有内容像素且无控件落笔失败。</summary>
    Content = 1,

    /// <summary>有内容像素，但有控件落笔失败（背板有空洞，仍可用但必须可见）。</summary>
    Partial = 2,
}

/// <summary>采集不可用的原因（受控词：每一条不可用都必须能回答「为什么」）。</summary>
public enum SurfaceCaptureReason
{
    /// <summary>不适用（成功帧）。</summary>
    None = 0,

    /// <summary>窗体未就绪（无句柄/已释放）。</summary>
    NotReady,

    /// <summary>客户区为零。</summary>
    EmptyWindow,

    /// <summary>屏幕坐标换算失败（几何事实不可得）。</summary>
    GeometryFailed,

    /// <summary>控件全部落笔失败。</summary>
    Failed,

    /// <summary>没有任何控件落成（内容层为空 ⇒ 平坦）。</summary>
    ContentEmpty,

    /// <summary>控件都「落成」了，但像素零变化（平坦；尝试数不等于产出数）。</summary>
    ContentFlat,

    /// <summary>同窗采集重入（返回已成立的帧，不推进切片）。</summary>
    Reentrant,

    /// <summary>切片采集进行中（本拍拿到的是已成立帧或显式占位，不是本拍新采）。</summary>
    InProgress,

    /// <summary>切片期间窗口几何变化，本 pass 作废。</summary>
    PassInvalidated,

    /// <summary>切片超出代数/时限，本 pass 作废。</summary>
    PassExpired,
}

/// <summary>不可用发生在哪一段（采集 / 跨边界发布）。</summary>
public enum SurfaceBackdropStage
{
    /// <summary>不适用。</summary>
    None = 0,

    /// <summary>采集段（窗口内容层）。</summary>
    Capture = 1,

    /// <summary>发布段（位图 → 共享内存命名段）。</summary>
    Publish = 2,
}

/// <summary>发布段不可用的原因（引擎侧过去只拿到同一个常量）。</summary>
public enum SurfaceBackdropPublishReason
{
    /// <summary>不适用（已发布或无需发布）。</summary>
    None = 0,

    /// <summary>帧声明可用，但载荷不是 Bitmap / 视图 / 已发布段名。</summary>
    PayloadUnavailable,

    /// <summary>像素尺寸非法（0 或超协议上限）。</summary>
    SizeInvalid,

    /// <summary>像素搬运失败（位图/视图 → RGBA 缓冲）。</summary>
    CopyFailed,

    /// <summary>命名段创建或写入失败。</summary>
    WriteFailed,
}

/// <summary>
/// 采集/发布的事实载体（**唯一形态**）：帧 <c>Detail</c> 用 <see cref="Format"/> 写出，
/// 引擎侧用 <see cref="TryParse"/> 读回并展开为结构化字段。
/// <para>首段是判定码（<c>window-content*</c> / <c>capture-*</c>），其余是 <c>k=v</c> 结构事实——
/// 判据是「换个 AGENT 拿同一串能复算」，不是散文。</para>
/// </summary>
/// <param name="Token">判定码（<see cref="SurfaceBackdropCodes"/> 单源）。</param>
/// <param name="Controls">落笔成功（WM_PRINT 未抛）的控件数；**不是**像素产出数，像素产出看 <paramref name="Differing"/>。</param>
/// <param name="Excluded">被自采样防护排除的玻璃面数。</param>
/// <param name="Occluded">因位于玻璃面前方而被排除的控件数（含子树）。</param>
/// <param name="Skipped">扁平化时即被裁掉/零尺寸的控件数。</param>
/// <param name="Vanished">切片落笔时已消失/越界的控件数。</param>
/// <param name="Failed">落笔失败数。</param>
/// <param name="FirstFailure">首个失败的异常类型名（结构事实，不写消息文本）。</param>
/// <param name="Samples">像素签名采样点数。</param>
/// <param name="Differing">
/// 内容层相对**页底（含页场）**发生变化的采样点数。
/// 页底 = 不透明页色 + 声明页场；页场本身不构成「内容」（对平滑页场做模糊≈页场），
/// 因此它不计入本值，只由 <see cref="PageDiffering"/> 单独证明「页场这一层真的落成了像素」。
/// </param>
/// <param name="Passes">本帧消耗的切片数。</param>
public readonly record struct SurfaceBackdropFacts(
    string Token,
    int Controls,
    int Excluded,
    int Occluded,
    int Skipped,
    int Vanished,
    int Failed,
    string FirstFailure,
    int Samples,
    int Differing,
    int Passes)
{
    /// <summary>
    /// 页场这一层的来源事实（逐层来源的单条证据）：<c>applied</c> / <c>absent</c> / <c>no-host</c> / <c>size-mismatch</c>。
    /// <para>空串 = 本出口没有页场事实（就绪/失败这类还没走到分层），不等于「页场缺失」。</para>
    /// </summary>
    public string PageField { get; init; } = string.Empty;

    /// <summary>页场层相对不透明页色发生的采样点变化数（&gt;0 = 该层真的落成了像素；-1 = 未测量）。</summary>
    public int PageDiffering { get; init; } = -1;

    /// <summary>只有判定码、无事实（就绪/空窗这类「还没开始采」的出口）。</summary>
    public static SurfaceBackdropFacts TokenOnly(string token) => new(token, 0, 0, 0, 0, 0, 0, string.Empty, 0, 0, 0);

    /// <summary>序列化为帧 Detail（首段判定码，其后 k=v）。</summary>
    public string Format()
    {
        var builder = new StringBuilder(160);
        builder.Append(string.IsNullOrEmpty(Token) ? SurfaceBackdropCodes.Unspecified : Token);
        builder.Append(";controls=").Append(Controls.ToString(CultureInfo.InvariantCulture));
        builder.Append(";excluded=").Append(Excluded.ToString(CultureInfo.InvariantCulture));
        builder.Append(";occluded=").Append(Occluded.ToString(CultureInfo.InvariantCulture));
        builder.Append(";skipped=").Append(Skipped.ToString(CultureInfo.InvariantCulture));
        builder.Append(";vanished=").Append(Vanished.ToString(CultureInfo.InvariantCulture));
        builder.Append(";failed=").Append(Failed.ToString(CultureInfo.InvariantCulture));
        builder.Append(";samples=").Append(Samples.ToString(CultureInfo.InvariantCulture));
        builder.Append(";differing=").Append(Differing.ToString(CultureInfo.InvariantCulture));
        builder.Append(";passes=").Append(Passes.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(PageField))
        {
            builder.Append(';').Append(SurfaceReasonCode.PageFieldKey).Append('=').Append(Sanitize(PageField));
            builder.Append(";pagediff=").Append(PageDiffering.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrEmpty(FirstFailure)) builder.Append(";first=").Append(Sanitize(FirstFailure));
        return builder.ToString();
    }

    /// <summary>从 Detail 读回（首段判定码 + 后续 k=v；未知键忽略、缺失键取 0）。</summary>
    /// <param name="detail">帧 Detail。</param>
    /// <param name="facts">解析结果（失败 ⇒ 全部取 0 且 Token 为空）。</param>
    public static bool TryParse(string? detail, out SurfaceBackdropFacts facts)
    {
        facts = TokenOnly(string.Empty);
        if (string.IsNullOrWhiteSpace(detail)) return false;

        var token = detail;
        var controls = 0;
        var excluded = 0;
        var occluded = 0;
        var skipped = 0;
        var vanished = 0;
        var failed = 0;
        var samples = 0;
        var differing = 0;
        var passes = 0;
        var first = string.Empty;
        var pageField = string.Empty;
        var pageDiffering = -1;

        var segments = detail.Split(';', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (i == 0 && segment.IndexOf('=') < 0)
            {
                token = segment.Trim();
                continue;
            }

            var split = segment.IndexOf('=');
            if (split <= 0) continue;
            var key = segment.AsSpan(0, split).Trim();
            var value = segment.AsSpan(split + 1).Trim();
            if (key.Equals("controls", StringComparison.Ordinal)) controls = ParseInt(value, controls);
            else if (key.Equals("excluded", StringComparison.Ordinal)) excluded = ParseInt(value, excluded);
            else if (key.Equals("occluded", StringComparison.Ordinal)) occluded = ParseInt(value, occluded);
            else if (key.Equals("skipped", StringComparison.Ordinal)) skipped = ParseInt(value, skipped);
            else if (key.Equals("vanished", StringComparison.Ordinal)) vanished = ParseInt(value, vanished);
            else if (key.Equals("failed", StringComparison.Ordinal)) failed = ParseInt(value, failed);
            else if (key.Equals("samples", StringComparison.Ordinal)) samples = ParseInt(value, samples);
            else if (key.Equals("differing", StringComparison.Ordinal)) differing = ParseInt(value, differing);
            else if (key.Equals("passes", StringComparison.Ordinal)) passes = ParseInt(value, passes);
            else if (key.Equals(SurfaceReasonCode.PageFieldKey, StringComparison.Ordinal)) pageField = value.ToString();
            else if (key.Equals("pagediff", StringComparison.Ordinal)) pageDiffering = ParseInt(value, pageDiffering);
            else if (key.Equals("first", StringComparison.Ordinal)) first = value.ToString();
        }

        facts = new SurfaceBackdropFacts(token, controls, excluded, occluded, skipped, vanished, failed,
            first, samples, differing, passes)
        {
            PageField = pageField,
            PageDiffering = pageDiffering,
        };
        return token.Length > 0;
    }

    /// <summary>去掉会破坏 k=v 结构的字符（异常类型名本身不含它们）。</summary>
    private static string Sanitize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is ';' or '=' or ',' or ' ') builder.Append('_');
            else builder.Append(ch);
        }

        return builder.ToString();
    }

    private static int ParseInt(ReadOnlySpan<char> text, int fallback)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}

/// <summary>采集/发布判定码单源（写方向只有本类；读方向用 <see cref="TryParseToken"/>）。</summary>
public static class SurfaceBackdropCodes
{
    /// <summary>有内容像素且无失败。</summary>
    public const string Content = "window-content";

    /// <summary>有内容像素但有控件落笔失败。</summary>
    public const string Partial = "window-content-partial";

    /// <summary>判定码不可解析（Detail 自由文本）。</summary>
    public const string Unspecified = "window-content-unspecified";

    /// <summary>「成功」的唯一判据：只有 Content/Partial 成立。</summary>
    /// <param name="verdict">采集判定。</param>
    public static bool IsSuccess(SurfaceCaptureVerdict verdict)
        => verdict is SurfaceCaptureVerdict.Content or SurfaceCaptureVerdict.Partial;

    /// <summary>判定 → 判定码（唯一映射）。</summary>
    /// <param name="verdict">采集判定。</param>
    /// <param name="reason">不可用原因（成功时忽略）。</param>
    public static string Token(SurfaceCaptureVerdict verdict, SurfaceCaptureReason reason) => verdict switch
    {
        SurfaceCaptureVerdict.Content => Content,
        SurfaceCaptureVerdict.Partial => Partial,
        _ => Of(reason),
    };

    /// <summary>不可用原因 → 判定码（唯一映射）。</summary>
    /// <param name="reason">不可用原因。</param>
    public static string Of(SurfaceCaptureReason reason) => reason switch
    {
        SurfaceCaptureReason.None => Unspecified,
        SurfaceCaptureReason.NotReady => "window-content-not-ready",
        SurfaceCaptureReason.EmptyWindow => "window-content-empty-window",
        SurfaceCaptureReason.GeometryFailed => "window-content-geometry-failed",
        SurfaceCaptureReason.Failed => "window-content-failed",
        SurfaceCaptureReason.ContentEmpty => "window-content-empty",
        SurfaceCaptureReason.ContentFlat => "window-content-flat",
        SurfaceCaptureReason.Reentrant => "window-content-reentrant",
        SurfaceCaptureReason.InProgress => "window-content-in-progress",
        SurfaceCaptureReason.PassInvalidated => "window-content-pass-invalidated",
        SurfaceCaptureReason.PassExpired => "window-content-pass-expired",
        _ => Unspecified,
    };

    /// <summary>判定码 → 采集判定 + 原因（只认首段；未入词表 ⇒ Unavailable/None + false）。</summary>
    /// <param name="detail">帧 Detail 或单独判定码。</param>
    /// <param name="verdict">采集判定。</param>
    /// <param name="reason">不可用原因（成功时 None）。</param>
    public static bool TryParseToken(string? detail, out SurfaceCaptureVerdict verdict, out SurfaceCaptureReason reason)
    {
        verdict = SurfaceCaptureVerdict.Unavailable;
        reason = SurfaceCaptureReason.None;
        if (string.IsNullOrWhiteSpace(detail)) return false;

        var end = detail.IndexOf(';');
        var token = (end < 0 ? detail : detail.Substring(0, end)).Trim();
        switch (token)
        {
            case Content:
                verdict = SurfaceCaptureVerdict.Content;
                return true;
            case Partial:
                verdict = SurfaceCaptureVerdict.Partial;
                return true;
            case "window-content-not-ready": reason = SurfaceCaptureReason.NotReady; return true;
            case "window-content-empty-window": reason = SurfaceCaptureReason.EmptyWindow; return true;
            case "window-content-geometry-failed": reason = SurfaceCaptureReason.GeometryFailed; return true;
            case "window-content-failed": reason = SurfaceCaptureReason.Failed; return true;
            case "window-content-empty": reason = SurfaceCaptureReason.ContentEmpty; return true;
            case "window-content-flat": reason = SurfaceCaptureReason.ContentFlat; return true;
            case "window-content-reentrant": reason = SurfaceCaptureReason.Reentrant; return true;
            case "window-content-in-progress": reason = SurfaceCaptureReason.InProgress; return true;
            case "window-content-pass-invalidated": reason = SurfaceCaptureReason.PassInvalidated; return true;
            case "window-content-pass-expired": reason = SurfaceCaptureReason.PassExpired; return true;
            default: return false;
        }
    }

    /// <summary>发布原因 → 判定码（唯一映射）。</summary>
    /// <param name="reason">发布不可用原因。</param>
    public static string OfPublish(SurfaceBackdropPublishReason reason) => reason switch
    {
        SurfaceBackdropPublishReason.PayloadUnavailable => "publish-payload-unavailable",
        SurfaceBackdropPublishReason.SizeInvalid => "publish-size-invalid",
        SurfaceBackdropPublishReason.CopyFailed => "publish-copy-failed",
        SurfaceBackdropPublishReason.WriteFailed => "publish-write-failed",
        _ => "publish-ok",
    };
}
