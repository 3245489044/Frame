#nullable enable

using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 载体合成声明词 → 合成能力（**唯一映射表**）：词表与 <see cref="SurfaceCompositionMode"/> 逐项对应。
/// <para>为什么下沉到这里：载体装配处（HTML/WinForms）此前各自写一张 <c>word ⇒ capability</c> 的 switch，
/// 新增一个模式词要改两处，漏改即静默落 Unavailable（表现为「玻璃突然没了」而无原因码）。</para>
/// <para>未声明/未知词 ⇒ <see cref="SurfaceCompositionCapability.Unavailable"/> 且原因码 <c>html-composition-undeclared</c>，
/// 不回落成「碰巧可用」（可达上限仍由 <see cref="SurfaceGlassSpec.Describe"/> 单点 min 推导）。</para>
/// </summary>
public static class SurfaceCompositionWords
{
    /// <summary>解析声明词（大小写与首尾空白不敏感）。</summary>
    /// <param name="word">声明词（<c>carrier_html_composition</c> 的取值）。</param>
    public static SurfaceCompositionCapability Parse(string? word) => (word ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "none" => new SurfaceCompositionCapability(
            SurfaceCompositionMode.None, SurfaceAlphaMode.Ignore, true, false, false, "html-css-backdrop-filter"),
        "dwm" => new SurfaceCompositionCapability(
            SurfaceCompositionMode.WholeWindowDwm, SurfaceAlphaMode.Ignore, true, false, true, "html-css-backdrop-filter"),
        "layered" => new SurfaceCompositionCapability(
            SurfaceCompositionMode.LayeredWindow, SurfaceAlphaMode.Ignore, true, false, true, "html-css-backdrop-filter"),
        "dcomp" => new SurfaceCompositionCapability(
            SurfaceCompositionMode.DirectComposition, SurfaceAlphaMode.Premultiplied, true, true, false, "html-css-backdrop-filter"),
        "engine" => new SurfaceCompositionCapability(
            SurfaceCompositionMode.EngineComposition, SurfaceAlphaMode.Premultiplied, true, true, false, "html-css-backdrop-filter"),
        _ => SurfaceCompositionCapability.Unavailable with { Reason = "html-composition-undeclared" },
    };
}
