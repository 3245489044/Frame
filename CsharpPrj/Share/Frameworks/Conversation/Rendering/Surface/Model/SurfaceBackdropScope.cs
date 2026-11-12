#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>采样集合的可枚举性（显式三态；缺省 = 不可用）。</summary>
public enum SurfaceBackdropScopeKind
{
    /// <summary>未声明（无采样契约；必须记账）。</summary>
    Unavailable = 0,

    /// <summary>可枚举：采样集是确定的卡键列表（CPU 分层裁片）。</summary>
    Enumerable = 1,

    /// <summary>不可枚举：载体把采样交给宿主合成器（CSS 层叠上下文），显式降级。</summary>
    Unenumerable = 2,
}

/// <summary>
/// 背景采样契约（**「背后是什么」的唯一可判定表达**）：采样集合 + 裁剪 + 版本 + 冻结时刻。
/// <para>与 <see cref="SurfaceBackdropFrame"/> 分工：后者是「像素源」，本类型是「采样范围与时刻」；
/// 版本必须与像素源同源（同一次内容版本），不得各算一套。</para>
/// <para>四要素任一缺失 ⇒ <see cref="SurfaceBackdropScopeKind.Unavailable"/>，调用方必须记账，禁静默按全窗采样。</para>
/// </summary>
/// <param name="Carrier">载体 id（与 <see cref="SurfaceHostFacts"/> 注册表同键）。</param>
/// <param name="View">视图/窗口键（与事实注册表同键）。</param>
/// <param name="Subject">主体（卡键/面键/档 id）。</param>
/// <param name="Kind">采样集合可枚举性。</param>
/// <param name="SampledKeys">被采样的卡键（有序；不含自身）。不可枚举时为空。</param>
/// <param name="Clip">裁剪矩形（屏幕 DIP）。</param>
/// <param name="Dpi">裁剪坐标所用 DPI。</param>
/// <param name="Version">内容版本（0 = 不可用）。</param>
/// <param name="FreezeStage">冻结时刻（帧级阶段名；无帧级阶段时取载体自己的稳定词）。</param>
/// <param name="Reason">不可用/降级原因码（空 = 正常）。</param>
public sealed record SurfaceBackdropScope(
    string Carrier,
    string View,
    string Subject,
    SurfaceBackdropScopeKind Kind,
    IReadOnlyList<string> SampledKeys,
    SurfaceLightCoverage Clip,
    int Dpi,
    long Version,
    string FreezeStage,
    string Reason = "")
{
    /// <summary>未声明（四要素缺失）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图键。</param>
    /// <param name="subject">主体。</param>
    /// <param name="reason">缺失原因码。</param>
    public static SurfaceBackdropScope Unavailable(string carrier, string view, string subject, string reason)
        => new(carrier, view, subject, SurfaceBackdropScopeKind.Unavailable,
            Array.Empty<string>(), new SurfaceLightCoverage(0f, 0f, 0f, 0f), 96, 0L, string.Empty, reason);

    /// <summary>
    /// CPU 分层裁片契约（可枚举）：采样集 = 已叠入且早于本卡的卡键。
    /// <para>调用方必须传入裁片实际使用的版本与裁剪矩形（与 <c>Crop</c> 同源），禁在此重算。</para>
    /// </summary>
    public static SurfaceBackdropScope Cpu(
        string carrier, string view, string subject, long version,
        IReadOnlyList<string> sampledKeys, SurfaceLightCoverage clip, int dpi, string freezeStage)
        => new(carrier, view, subject, SurfaceBackdropScopeKind.Enumerable,
            sampledKeys, clip, dpi, version, freezeStage);

    /// <summary>
    /// CSS 载体契约（不可枚举）：采样集合由宿主层叠上下文决定，本载体无法声明。
    /// <para>这是**显式降级**而非「无契约」：Kind 与原因码可被门禁计数（<c>backdrop-scope-unenumerable</c>）。</para>
    /// </summary>
    public static SurfaceBackdropScope Css(
        string carrier, string view, string subject, SurfaceLightCoverage clip, int dpi, string reason)
        => new(carrier, view, subject, SurfaceBackdropScopeKind.Unenumerable,
            Array.Empty<string>(), clip, dpi, 0L, "style-sheet", reason);

    /// <summary>采样集是否排除了自身（自反馈判据）。</summary>
    /// <param name="selfKey">本卡键。</param>
    public bool SelfExcluded(string selfKey)
    {
        for (var i = 0; i < SampledKeys.Count; i++)
        {
            if (string.Equals(SampledKeys[i], selfKey, StringComparison.Ordinal)) return false;
        }

        return true;
    }

    /// <summary>契约是否具备可判定四要素（集合/裁剪/版本/冻结）。</summary>
    public bool IsDeclared
        => Kind != SurfaceBackdropScopeKind.Unavailable
           && Clip.Width > 0f
           && Clip.Height > 0f
           && Version > 0L
           && FreezeStage.Length > 0;
}
