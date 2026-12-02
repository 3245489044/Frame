#nullable enable

using System;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 一面最终计划（判定与绘制读同一对象）。
/// <para><b>构造即校验</b>：<see cref="SurfaceFacePixel.Glass"/> 必须有背板形态；
/// <see cref="SurfaceAlphaComposition.PrecompositeOpaque"/> 不得同时判玻璃 —— 互斥结论在类型层不可表达。</para>
/// </summary>
public sealed record SurfaceFacePlan
{
    private SurfaceFacePlan(
        string slot,
        SurfaceRenderContract contract,
        SurfaceBackdropPresentation backdrop,
        SurfaceAlphaComposition alpha,
        SurfaceFacePixel pixel,
        bool pixelDecidable,
        string reason)
    {
        Slot = slot;
        Contract = contract;
        Backdrop = backdrop;
        Alpha = alpha;
        Pixel = pixel;
        PixelDecidable = pixelDecidable;
        Reason = reason;
    }

    /// <summary>槽名。</summary>
    public string Slot { get; }

    /// <summary>裁决产物。</summary>
    public SurfaceRenderContract Contract { get; }

    /// <summary>背板形态。</summary>
    public SurfaceBackdropPresentation Backdrop { get; }

    /// <summary>alpha 语义。</summary>
    public SurfaceAlphaComposition Alpha { get; }

    /// <summary>像素判定。</summary>
    public SurfaceFacePixel Pixel { get; }

    /// <summary>是否允许对该面做像素裁决（属性通道 = false）。</summary>
    public bool PixelDecidable { get; }

    /// <summary>原因码。</summary>
    public string Reason { get; }

    /// <summary>工厂（唯一构造入口；非法组合 ⇒ 抛，不落成「碰巧合法」）。</summary>
    /// <param name="slot">槽名。</param>
    /// <param name="contract">裁决产物。</param>
    /// <param name="backdrop">背板形态。</param>
    /// <param name="alpha">alpha 语义。</param>
    /// <param name="pixel">像素判定。</param>
    /// <param name="pixelDecidable">是否允许像素裁决。</param>
    /// <param name="reason">原因码。</param>
    public static SurfaceFacePlan Create(
        string slot,
        SurfaceRenderContract contract,
        SurfaceBackdropPresentation backdrop,
        SurfaceAlphaComposition alpha,
        SurfaceFacePixel pixel,
        bool pixelDecidable,
        string reason)
    {
        ArgumentNullException.ThrowIfNull(contract);
        // 玻璃身份包含 Glass 与 EmulatedGlass 两种（都声称玻璃），两条互斥约束对两者一视同仁。
        var claimsGlass = pixel is SurfaceFacePixel.Glass or SurfaceFacePixel.EmulatedGlass;
        if (claimsGlass && backdrop == SurfaceBackdropPresentation.None)
        {
            throw new ArgumentException("玻璃面必须有背板形态（Glass/EmulatedGlass ⇒ Backdrop≠None）", nameof(backdrop));
        }

        if (claimsGlass && alpha == SurfaceAlphaComposition.PrecompositeOpaque)
        {
            throw new ArgumentException("玻璃身份与 PrecompositeOpaque 互斥（同一面不得两个相反结论）", nameof(alpha));
        }

        return new SurfaceFacePlan(
            slot ?? string.Empty, contract, backdrop, alpha, pixel, pixelDecidable, reason ?? string.Empty);
    }
}
