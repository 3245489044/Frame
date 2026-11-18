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
    /// <summary>
    /// 尝试解析声明词（大小写与首尾空白不敏感）；未知词 ⇒ false，能力回落 <c>Unavailable</c>。
    /// <para>为什么要有 bool 出口：<c>Parse</c> 的未知词与声明 <c>none</c> 返回同一 <c>Mode</c>，
    /// 调用方无法区分「声明写错」与「确实无合成」（E-09）；本表是唯一词表，禁在调用方再写一份映射。</para>
    /// </summary>
    /// <param name="word">声明词。</param>
    /// <param name="capability">解析结果（未知词 ⇒ Unavailable + 原因码）。</param>
    public static bool TryParse(string? word, out SurfaceCompositionCapability capability)
    {
        capability = (word ?? string.Empty).Trim().ToLowerInvariant() switch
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
        return capability.Mode != SurfaceCompositionMode.None
               || string.Equals((word ?? string.Empty).Trim(), "none", System.StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>解析声明词（大小写与首尾空白不敏感；未知词 ⇒ <c>Unavailable</c>，需辨别时用 <see cref="TryParse"/>）。</summary>
    /// <param name="word">声明词（<c>carrier_html_composition</c> 的取值）。</param>
    public static SurfaceCompositionCapability Parse(string? word)
    {
        TryParse(word, out var capability);
        return capability;
    }
}
