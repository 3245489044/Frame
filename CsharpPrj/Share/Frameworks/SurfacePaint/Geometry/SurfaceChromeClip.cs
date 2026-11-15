#nullable enable

using System;
using System.Drawing;

namespace Share.SurfacePaint.Geometry;

/// <summary>一次 chrome 可见区适配的结果（环带 / 卡矩形 / 内移量）。</summary>
/// <param name="Ring">实际落笔的外环矩形（面矩形；越界时为可见区内移结果）。</param>
/// <param name="Card">环带内部的卡矩形。</param>
/// <param name="Inset">内移量（像素；0 = 未发生内移，即原样可用）。</param>
public readonly record struct SurfaceChromeFit(Rectangle Ring, Rectangle Card, int Inset);

/// <summary>
/// chrome 可见区契约（**唯一实现**）：<c>chromeBand ⊆ face</c>、<c>Card ⊆ Ring</c>。
/// <para>与 <c>MathematicalAlgorithms.Surface.SurfaceChromeGeometry</c> 的分工：后者算「留白环该多大」（布局尺度），
/// 本类算「目标面装不下时怎么内移」（裁剪契约）；两者不同事实，禁互相替代。</para>
/// <para>为什么需要：旧实现把裁剪分支写在绘制侧，面几何（pad）与 chrome 带没有同一契约，
/// 于是出现 L 形残边（07 B6）；现在「装不下 ⇒ 四边对称内移，绝不截断」由本类型唯一判定。</para>
/// </summary>
public static class SurfaceChromeClip
{
    /// <summary>
    /// 按可见区适配 chrome 几何（装得下 ⇒ 原样；装不下 ⇒ 内移；物理上放不下 ⇒ false）。
    /// </summary>
    /// <param name="ring">面矩形（卡 + pad）。</param>
    /// <param name="card">卡矩形（面内坐标）。</param>
    /// <param name="clip">目标可见区。</param>
    /// <param name="fit">适配结果（失败时未定义）。</param>
    public static bool TryFit(Rectangle ring, Rectangle card, Rectangle clip, out SurfaceChromeFit fit)
    {
        fit = new SurfaceChromeFit(ring, card, 0);
        if (clip.Contains(ring)) return true;

        var visible = Rectangle.Intersect(ring, clip);
        // 可见区连卡都装不下 ⇒ 本拍不画（禁截断成半环）。
        if (visible.Width < card.Width || visible.Height < card.Height) return false;

        var inset = Math.Max(1, Math.Min(ring.Width - card.Width, ring.Height - card.Height) / 2);
        if (visible.Width <= inset * 2 || visible.Height <= inset * 2) return false;

        fit = new SurfaceChromeFit(visible, Rectangle.Inflate(visible, -inset, -inset), inset);
        return true;
    }
}