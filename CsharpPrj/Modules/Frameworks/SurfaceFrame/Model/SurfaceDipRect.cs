#nullable enable

using System;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// DIP 矩形（帧计划唯一几何值类型）：**刻意不使用 <c>System.Drawing.RectangleF</c>**。
/// <para>帧计划必须载体无关；载体侧（GDI / CSS / 引擎）自行转换为各自类型，转换点唯一。</para>
/// </summary>
/// <param name="X">左边界（DIP）。</param>
/// <param name="Y">上边界（DIP）。</param>
/// <param name="Width">宽（DIP；&lt;=0 视为空）。</param>
/// <param name="Height">高（DIP；&lt;=0 视为空）。</param>
public readonly record struct SurfaceDipRect(float X, float Y, float Width, float Height)
{
    /// <summary>空矩形。</summary>
    public static readonly SurfaceDipRect Empty = new(0f, 0f, 0f, 0f);

    /// <summary>右边界（DIP）。</summary>
    public float Right => X + Width;

    /// <summary>下边界（DIP）。</summary>
    public float Bottom => Y + Height;

    /// <summary>是否为空（宽或高 &lt;= 0）。</summary>
    public bool IsEmpty => Width <= 0f || Height <= 0f;

    /// <summary>与另一矩形求交（无交 ⇒ <see cref="Empty"/>）。</summary>
    /// <param name="other">另一矩形。</param>
    public SurfaceDipRect Intersect(SurfaceDipRect other)
    {
        var left = MathF.Max(X, other.X);
        var top = MathF.Max(Y, other.Y);
        var right = MathF.Min(Right, other.Right);
        var bottom = MathF.Min(Bottom, other.Bottom);
        return right <= left || bottom <= top ? Empty : new SurfaceDipRect(left, top, right - left, bottom - top);
    }

    /// <summary>是否包含给定点（左闭右开；空矩形恒 false）。</summary>
    /// <param name="x">点 X（DIP）。</param>
    /// <param name="y">点 Y（DIP）。</param>
    public bool Contains(float x, float y)
        => !IsEmpty && x >= X && x < Right && y >= Y && y < Bottom;
}
