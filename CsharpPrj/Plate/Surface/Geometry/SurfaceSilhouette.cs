#nullable enable

namespace UiBackend;

/// <summary>轴对齐包围盒（与几何同一单位；只描述外接范围）。</summary>
/// <param name="X">左上 X。</param>
/// <param name="Y">左上 Y。</param>
/// <param name="Width">宽（≥0）。</param>
/// <param name="Height">高（≥0）。</param>
public readonly record struct SurfaceBox(double X, double Y, double Width, double Height)
{
    /// <summary>右边界（开区间）。</summary>
    public double Right => X + Width;

    /// <summary>下边界（开区间）。</summary>
    public double Bottom => Y + Height;
}

/// <summary>
/// 轮廓（几何自变量）：填充、命中、裁剪、壁厚、菲涅尔方向、阴影外扩一律从这里读，
/// 不再把「矩形 + 四角半径」当作唯一形状。
/// <para>
/// 纪律：只做几何，不出现 GDI / CSS / Engine 字面量（与 <see cref="BorderGeometry"/> 同）。
/// CPU 落成 <c>GraphicsPath</c>、CSS 落成 `clip-path`、引擎落成 SDF 都由各自的载体适配器完成。
/// </para>
/// </summary>
public abstract class SurfaceSilhouette
{
    /// <summary>外接盒。</summary>
    public abstract SurfaceBox Bounds { get; }

    /// <summary>是否为「矩形 + 四角半径」形状（迁移期分支的唯一判据，不按类型名判断）。</summary>
    public abstract bool IsRect { get; }

    /// <summary>点是否在填充区内（边界按包含处理）。</summary>
    /// <param name="x">X。</param>
    /// <param name="y">Y。</param>
    public abstract bool Contains(double x, double y);

    /// <summary>有符号距离：内部为正、边界为 0、外部为负（壁厚 / 菲涅尔 / 阴影外扩共用）。</summary>
    /// <param name="x">X。</param>
    /// <param name="y">Y。</param>
    public abstract double SignedDistance(double x, double y);

    /// <summary>周长参数 t∈[0,1) → 轮廓点（按累计弧长均匀）。</summary>
    /// <param name="t">归一化参数。</param>
    public abstract (double X, double Y) PointAt(double t);

    /// <summary>周长参数 t 处的**外法线**（单位向量）。</summary>
    /// <param name="t">归一化参数。</param>
    public abstract (double X, double Y) Normal(double t);

    /// <summary>向内缩进 d（同心）：壁厚 / 倒角 / 内阴影的几何来源；d 越界时返回退化形状。</summary>
    /// <param name="d">内缩距离（与几何同单位；负数按 0）。</param>
    public abstract SurfaceSilhouette Inset(double d);

    /// <summary>载体无关路径（CPU 回放 / CSS 序列化的共同来源）。</summary>
    public abstract SurfacePath ToPath();

    /// <summary>周长。</summary>
    public abstract double PerimeterLength { get; }

    /// <summary>面积。</summary>
    public abstract double Area { get; }
}
