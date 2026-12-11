namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 建筑/布局通用 2D 标量与正交朝向数学（纯函数，无宿主/渲染依赖）。
/// <para>本类只承载可被 browser-wasm 复用的基础几何口径；产品风格、房间语义、件册仍留在调用侧。</para>
/// </summary>
public static class LayoutMath
{
    /// <summary>
    /// 夹到 [min, max]。NaN 不参与比较，原样返回（与 JavaScript 数值比较口径一致）。
    /// </summary>
    public static double Clamp(double value, double min, double max)
    {
        if (double.IsNaN(value)) return value;
        return value < min ? min : value > max ? max : value;
    }

    /// <summary>先钳制再就近取整；返回值为整数 double。</summary>
    public static double ClampRound(double value, double min, double max)
        => Math.Round(Clamp(value, min, max), MidpointRounding.AwayFromZero);

    /// <summary>按 piece 长度计算一段 span 内的铺排件数；span 或 piece 非正时返回 0。</summary>
    public static int TileCount(double span, double piece)
    {
        if (span <= 0 || piece <= 0) return 0;
        return (int)Math.Floor(span / piece);
    }

    /// <summary>
    /// 给定未旋转尺寸 (w, d)，返回世界轴占地 (x, z)。
    /// <para>当前布局只支持四个正交朝向；90°/270° 时长短边互换。</para>
    /// </summary>
    public static (double X, double Z) FootprintAtYaw(double w, double d, double yaw)
        => IsQuarterTurn(yaw) ? (d, w) : (w, d);

    /// <summary>
    /// 是否发生 90° 换轴。
    /// <para>用 |cos| &lt; 0.5 判定：0/π 方向稳定为不换轴，π/2/−π/2 换轴；与 SceneLayout 口径一致。</para>
    /// </summary>
    public static bool IsQuarterTurn(double yaw) => Math.Abs(Math.Cos(yaw)) < 0.5;

    /// <summary>局部 (u, v) → 世界 (x, z)，原点在框架中心。真旋转，不是单纯换轴。</summary>
    public static (double X, double Z) LocalToWorld(double cx, double cz, double yaw, double u, double v)
    {
        double c = Math.Cos(yaw);
        double s = Math.Sin(yaw);
        return (cx + u * c - v * s, cz + u * s + v * c);
    }

    /// <summary>世界 (x, z) → 局部 (u, v)：<see cref="LocalToWorld"/> 的逆变换。</summary>
    public static (double U, double V) WorldToLocal(double cx, double cz, double yaw, double x, double z)
    {
        double c = Math.Cos(yaw);
        double s = Math.Sin(yaw);
        double dx = x - cx;
        double dz = z - cz;
        return (dx * c + dz * s, -dx * s + dz * c);
    }

    /// <summary>
    /// 件是否完整落在可旋转矩形边界内。
    /// <para>判据为“中心 + 半尺寸 ≤ 半可用长度”，不是仅判断中心点是否在界内。</para>
    /// </summary>
    public static bool FitsLocal(
        double worldW, double worldD, double boundaryYaw,
        double pointU, double pointV,
        double partW, double partD, double partYaw,
        double pad = 0.05)
    {
        var span = AxisExtent(worldW, worldD, boundaryYaw);
        var half = HalfAtYaw(partW, partD, partYaw);
        return Math.Abs(pointU) + half.Hu <= span.U / 2 + pad
            && Math.Abs(pointV) + half.Hv <= span.V / 2 + pad;
    }

    /// <summary>世界轴尺寸在边界朝向下，局部 u / v 方向的可用长度。</summary>
    public static (double U, double V) AxisExtent(double worldW, double worldD, double yaw)
        => IsQuarterTurn(yaw) ? (worldD, worldW) : (worldW, worldD);

    /// <summary>件未旋转尺寸对应的局部半尺寸（Hu 沿 u，Hv 沿 v）。</summary>
    public static (double Hu, double Hv) HalfAtYaw(double w, double d, double yaw)
        => IsQuarterTurn(yaw) ? (d / 2, w / 2) : (w / 2, d / 2);

    /// <summary>局部轴在世界中的单位方向：u → (cos, sin)，v → (−sin, cos)。</summary>
    public static (double X, double Z) LocalAxisDirection(double yaw, bool isU)
    {
        double c = Math.Cos(yaw);
        double s = Math.Sin(yaw);
        return isU ? (c, s) : (-s, c);
    }
}
