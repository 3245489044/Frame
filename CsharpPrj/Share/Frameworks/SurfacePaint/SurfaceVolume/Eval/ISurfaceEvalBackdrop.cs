#nullable enable

using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 背景采样源口径：唯一合法值是页场底图。
/// <para>采样已烘整窗图会把重叠卡算两次（背景里已含它们），是直接产出错误亮度的口径错误，不是实现细节。</para>
/// </summary>
public enum SurfaceEvalBackdropSource
{
    /// <summary>只含页场的底图（唯一合法口径）。</summary>
    PageFieldOnly = 0,

    /// <summary>已烘整窗图（含卡面；D≥2 采样它会双计，编排器 fail-fast）。</summary>
    ComposedWindow = 1,
}

/// <summary>
/// 背景采样口（求值端口的入参之一）：给定屏幕 DIP 位置与核宽，返回**已模糊**的线性光背景。
/// <para>采样源 = 页场底图，不含任何卡面；实现由宿主提供，返回类型复用模型层线性光载体。</para>
/// </summary>
public interface ISurfaceEvalBackdrop
{
    /// <summary>采样源口径（须为 <see cref="SurfaceEvalBackdropSource.PageFieldOnly"/>）。</summary>
    SurfaceEvalBackdropSource Source { get; }

    /// <summary>
    /// 采样背景：同位置同核宽 ⇒ 同值（幂等）；不得按调用次数/顺序改变结果。
    /// </summary>
    /// <param name="xDip">屏幕 X（DIP）。</param>
    /// <param name="yDip">屏幕 Y（DIP）。</param>
    /// <param name="blurRadiusPx">本像素对应的核宽（像素；0 = 不模糊）。</param>
    SurfaceVolumeTint Sample(float xDip, float yDip, float blurRadiusPx);
}
