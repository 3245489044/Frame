#nullable enable

using Share.SurfacePaint.Hosting;
using UiBackend;

namespace Share.SurfacePaint;

/// <summary>
/// 背板事实（**一帧一卡一后端一条**）：本面能否采到背板像素。
/// <para>为什么需要：同一张卡在 CPU / Engine / 影子三处曾各判一次「有没有来源」，
/// 三份事实不同 ⇒ 「这张卡画什么」至多三份。事实由执行后端在**解析像素源之后**发布，
/// 影子与记账只读，不再自算。</para>
/// <para>判据本身仍是按载体分派的（CPU 需要可读位图，引擎桥按帧源口径），
/// 收敛的是「谁发布、发布几次」，不是把 CPU 改成引擎口径（15-DEV-14-1 的回退先例）。</para>
/// </summary>
/// <param name="Sampled">本面是否可采样背板。</param>
/// <param name="Reason">不可采样的原因（可采样时为空）。</param>
public readonly record struct SurfaceBackdropFact(bool Sampled, string Reason)
{
    /// <summary>不可采样（显式原因，不静默当 0）。</summary>
    public static readonly SurfaceBackdropFact NotSampled = new(false, "backdrop-unavailable");

    /// <summary>按下标构造（可采样 ⇒ 原因为空）。</summary>
    /// <param name="sampled">是否可采样。</param>
    public static SurfaceBackdropFact Of(bool sampled) => sampled ? new(true, string.Empty) : NotSampled;
}

/// <summary>
/// 背板事实的唯一判定点（表驱动，按后端分派）：只回答「本面可不可以采样」，不产像素。
/// <para>CPU 的采样前提是「像素源已解析完成」（裁片/窗口回退之后），因此调用方把该事实作为
/// <paramref name="cpuPixelSourceResolved"/> 传入；引擎桥按帧源自身口径（<c>Available</c>）判定。</para>
/// </summary>
public static class SurfaceBackdropFactResolver
{
    /// <summary>按后端判定背板事实（唯一分派点）。</summary>
    /// <param name="kind">出像素的后端。</param>
    /// <param name="backdrop">背板来源（可空）。</param>
    /// <param name="cpuPixelSourceResolved">CPU 已完成像素源解析（裁片/窗口回退）；引擎忽略。</param>
    public static SurfaceBackdropFact Resolve(
        SurfaceBackendKind kind, SurfaceTextureFrame? backdrop, bool cpuPixelSourceResolved)
    {
        var sampled = kind == SurfaceBackendKind.Engine
            ? backdrop is { Available: true }
            : cpuPixelSourceResolved;
        return SurfaceBackdropFact.Of(sampled);
    }

    /// <summary>执行前口径（无像素源事实可读时，如影子/诊断）：按来源本身是否可采样判定。</summary>
    /// <param name="kind">后端。</param>
    /// <param name="backdrop">背板来源（可空）。</param>
    public static SurfaceBackdropFact ResolvePreExecution(SurfaceBackendKind kind, SurfaceTextureFrame? backdrop)
        => Resolve(kind, backdrop, SurfaceBackdropSampling.IsSampled(backdrop));
}
