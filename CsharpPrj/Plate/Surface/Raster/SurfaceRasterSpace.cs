#nullable enable

using System;
using System.Drawing;
using MathematicalAlgorithms.Surface;

namespace UiBackend;

/// <summary>
/// 栅格空间：DIP ↔ 设备像素的**唯一换算实现**（原点上取整、外延上取整、核取最近、半格对齐）。
/// <para>为什么必须唯一：同一张卡从 DIP 到像素若在采集、合成、贴图、失效四处各自取整，两侧各取一次整
/// 就必然产生 1px 缝或 1px 叠，且 96/144 下的偏差方向还不一致。收进本类型后，取整方向由**语义**决定，
/// 不再由调用点各写一个 <c>Math.Round(*scale)</c>。</para>
/// <para>取整语义（全仓唯四，禁止在调用点新增）：
/// <see cref="OriginPx"/>=Floor（几何原点）、<see cref="ExtentPx"/>=Ceil（覆盖外延）、
/// <see cref="KernelPx"/>=Round（离散核）、<see cref="SnapHalfPx"/>=Round(px×2)/2（半格对齐）。
/// 需要保真分数时用 <see cref="PxOf"/>（不取整，由抗锯齿兑现）。</para>
/// </summary>
public readonly record struct SurfaceRasterSpace
{
    /// <summary>DIP 基准 DPI（96 DIP = 1 逻辑英寸；与 <see cref="UiScale.ContractDpi"/> 同值）。</summary>
    public const int BaseDpi = UiScale.ContractDpi;

    /// <summary>96 DPI 基准栅格（1 DIP = 1 像素）。</summary>
    public static readonly SurfaceRasterSpace Base96 = new(BaseDpi, 1f);

    private SurfaceRasterSpace(int dpi, float scale)
    {
        Dpi = dpi <= 0 ? BaseDpi : dpi;
        Scale = scale > 0f && !float.IsNaN(scale) && !float.IsInfinity(scale) ? scale : 1f;
    }

    /// <summary>设备 DPI（已归一：≤0 ⇒ 96）。</summary>
    public int Dpi { get; }

    /// <summary>像素 / DIP（= <see cref="Dpi"/>/96）。
    /// <para>只用于构造其它栅格空间或写诊断键；**调用点禁直接乘除**（换算一律走本类型的方法）。</para>
    /// </summary>
    public float Scale { get; }

    /// <summary>按设备 DPI 构造（≤0 按 96）。</summary>
    /// <param name="dpi">设备 DPI。</param>
    public static SurfaceRasterSpace AtDpi(int dpi) => dpi <= 0
        ? Base96
        : new SurfaceRasterSpace(dpi, UiScale.FromDpi(dpi).Scale);

    /// <summary>按任意「像素 / DIP」比构造（背景帧、图像重采样等非 96 基准场景）。</summary>
    /// <param name="pixelsPerDip">像素 / DIP（≤0 或非有限值 ⇒ 1）。</param>
    public static SurfaceRasterSpace FromRatio(float pixelsPerDip)
    {
        var scale = pixelsPerDip > 0f && !float.IsNaN(pixelsPerDip) && !float.IsInfinity(pixelsPerDip)
            ? pixelsPerDip
            : 1f;
        return new SurfaceRasterSpace((int)Math.Round(scale * BaseDpi), scale);
    }

    /// <summary>DIP → 像素（浮点，**不取整**：描边宽/圆角半径等由抗锯齿保留分数）。</summary>
    public float PxOf(float dip) => dip * Scale;

    /// <summary>像素 → DIP（浮点，不取整）。</summary>
    public float DipOf(float px) => px / Scale;

    /// <summary>几何原点 → 像素格点（Floor）。
    /// <para>语义：像素格点是覆盖单位，floor 保证像素盒不越出声明起点（向左/上不多占一格）。</para>
    /// </summary>
    public int OriginPx(float dip) => (int)Math.Floor(dip * Scale);

    /// <summary>覆盖外延 → 像素（Ceil）。
    /// <para>语义：尺寸/厚度/外扩必须把声明区域**盖满**，ceil 让像素盒成为 DIP 盒的超集（每轴多出 &lt;1px）。</para>
    /// </summary>
    public int ExtentPx(float dip) => (int)Math.Ceiling(dip * Scale);

    /// <summary>离散核尺寸 → 像素（Round，≥0）。
    /// <para>语义：模糊核/掩膜尺寸没有几何边界，取最近格点；下限夹取由调用方按算法要求给出。</para>
    /// </summary>
    public int KernelPx(float dip) => Math.Max(0, PixelRound(dip * Scale));

    /// <summary>像素空间内的最近格点（Round）。
    /// <para>取整模式保持 .NET 默认（ToEven），与既有 <c>(int)Math.Round(x)</c> 逐像素零差异。</para>
    /// </summary>
    public int PixelRound(float px) => (int)Math.Round(px);

    /// <summary>设备像素 → 整数 DIP（Round；光场覆盖 / 布局写回等 DIP 侧整数落点）。</summary>
    public int DipRound(float px) => (int)Math.Round(px / Scale);

    /// <summary>半格对齐（Round(px×2)/2）。
    /// <para>语义：GDI+ 按像素中心采样，整数边界会让外沿各吃半像素；半格对齐是描边/圆角的定式。</para>
    /// </summary>
    public float SnapHalfPx(float px) => (float)(Math.Round(px * 2.0) / 2.0);

    /// <summary>DIP 矩形 → 像素矩形（**唯一矩形换算**）：原点 Floor、右/下 Ceil、宽高 = 差（≥1）。
    /// <para>为什么不是四边各自 Round：相邻两个矩形共享一条边时，Round 会对同一条边取整两次
    /// （左侧按 right、右侧按 x），两者不等就出现 1px 缝或 1px 叠；Floor/Ceil 让共享边用同一个格点。</para>
    /// </summary>
    /// <param name="dip">DIP 矩形（宿主客户区口径）。</param>
    public Rectangle Rect(Rectangle dip) => Rect(new RectangleF(dip.X, dip.Y, dip.Width, dip.Height));

    /// <summary>DIP 矩形 → 像素矩形（浮点入参；阴影/光斑等允许分数 DIP 的层）。</summary>
    /// <param name="dip">DIP 矩形（浮点）。</param>
    public Rectangle Rect(RectangleF dip)
    {
        var left = OriginPx(dip.X);
        var top = OriginPx(dip.Y);
        var right = (int)Math.Ceiling((dip.X + dip.Width) * Scale);
        var bottom = (int)Math.Ceiling((dip.Y + dip.Height) * Scale);
        return new Rectangle(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }
}
