#nullable enable

using System;

namespace UiBackend;

/// <summary>
/// 表面纯数学（**载体无关、BCL-only、本程序集唯一数学入口**）：相位/角度归一、光场采样插值与派生量。
/// <para>宿主前端不得再各自写取模：0..1 相位与 -180..180 角度差只在这里实现一次。</para>
/// <para>分工界线：光照**求解**（太阳方向/法线/半程/镜面/色温）只在
/// <c>MathematicalAlgorithms.Lighting.SurfaceLightSolver</c>，由引擎侧 <c>GameEditor.VirtualMatrix</c>
/// 消费并把结果作为帧网格下发；本类只处理「已解好网格 → 组件光态」的派生运算。</para>
/// <para>为什么不下沉 <c>Plate.Mathematics</c>：本程序集是 <c>net10.0</c> BCL-only 契约件
/// （HtmlViewer / Share / Operation / Plate 共用），而 <c>Plate.Mathematics</c> 是
/// <c>net10.0-windows</c>，前者无法引用后者；因此光场采样数学留在本程序集内，且以 <c>internal</c>
/// 收敛（不扩张公开 API 面）。</para>
/// </summary>
public static class SurfaceMath
{
    /// <summary>归一到一个周期 [0,1)（相位、周长参数 t）。</summary>
    public static float Wrap01(float value) => value - MathF.Floor(value);

    /// <summary>角度差归一（[-180,180]）：用于色相误差判定。</summary>
    public static double WrapDegrees180(double degrees)
    {
        var value = degrees % 360.0;
        if (value > 180.0) value -= 360.0;
        if (value < -180.0) value += 360.0;
        return value;
    }

    /// <summary>双线性插值（网格坐标 → 单元值）。</summary>
    internal static float Bilinear(float v00, float v10, float v01, float v11, float tx, float ty)
    {
        var top = v00 + (v10 - v00) * tx;
        var bottom = v01 + (v11 - v01) * tx;
        return top + (bottom - top) * ty;
    }

    /// <summary>平面偏移 → 方位角（度，0..360；0°=右、90°=上）。光场唯一方位角公式。</summary>
    internal static float AzimuthDegrees(float x, float y)
        => SurfaceColor.WrapDegrees(MathF.Atan2(-y, x) * (180f / MathF.PI));

    /// <summary>两点距离（DIP）。</summary>
    internal static float Distance(float fromX, float fromY, float toX, float toY)
    {
        var dx = toX - fromX;
        var dy = toY - fromY;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>照度权重：平方衰减，超出判定半径即 0（半径 ≤0 视为全照）。</summary>
    internal static float Shade(float distance, float litRadius)
    {
        if (litRadius <= 1e-6f) return 1f;
        var ratio = distance / litRadius;
        return Math.Clamp(1f - ratio * ratio, 0f, 1f);
    }

    /// <summary>方向 → 四边权重（按最亮边归一到 1；全零方向 ⇒ 全零）。</summary>
    internal static void EdgeWeights(
        in SurfaceLightDirection direction,
        out float top,
        out float left,
        out float right,
        out float bottom)
    {
        top = Math.Max(0f, -direction.Y);
        bottom = Math.Max(0f, direction.Y);
        left = Math.Max(0f, -direction.X);
        right = Math.Max(0f, direction.X);

        var peak = Math.Max(Math.Max(top, bottom), Math.Max(left, right));
        if (peak <= 1e-6f) return;

        top /= peak;
        bottom /= peak;
        left /= peak;
        right /= peak;
    }

    /// <summary>方向 → 平面阴影向量（水平分量取反并归一；无水平分量 ⇒ 零）。</summary>
    internal static (float X, float Y) PlanarShadow(in SurfaceLightDirection direction)
    {
        var planar = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
        return planar <= 1e-6f
            ? (0f, 0f)
            : (-direction.X / planar, -direction.Y / planar);
    }

    /// <summary>四角 ARGB + 双线性权重 → 混色（含 alpha）。</summary>
    internal static int BlendArgb(int c00, int c10, int c01, int c11, float tx, float ty)
    {
        var a = Channel(c00, c10, c01, c11, tx, ty, 24);
        var r = Channel(c00, c10, c01, c11, tx, ty, 16);
        var g = Channel(c00, c10, c01, c11, tx, ty, 8);
        var b = Channel(c00, c10, c01, c11, tx, ty, 0);
        return unchecked((a << 24) | (r << 16) | (g << 8) | b);
    }

    /// <summary>两张 ARGB 逐通道取平均（单元色与全局底色的合成口径）。</summary>
    internal static int AverageArgb(int left, int right)
    {
        var a = (((left >> 24) & 0xFF) + ((right >> 24) & 0xFF)) / 2;
        var r = (((left >> 16) & 0xFF) + ((right >> 16) & 0xFF)) / 2;
        var g = (((left >> 8) & 0xFF) + ((right >> 8) & 0xFF)) / 2;
        var b = ((left & 0xFF) + (right & 0xFF)) / 2;
        return unchecked((a << 24) | (r << 16) | (g << 8) | b);
    }

    private static int Channel(int c00, int c10, int c01, int c11, float tx, float ty, int shift)
    {
        var v00 = (c00 >> shift) & 0xFF;
        var v10 = (c10 >> shift) & 0xFF;
        var v01 = (c01 >> shift) & 0xFF;
        var v11 = (c11 >> shift) & 0xFF;
        return (int)Math.Clamp(Bilinear(v00, v10, v01, v11, tx, ty), 0f, 255f);
    }
}
