#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

/// <summary>轮廓路径命令（显式类型：圆弧需要圆心/半径/角度，打包成 (verb,x1..y3) 会丢语义）。</summary>
public abstract record SurfacePathSegment;

/// <summary>移动到起点（只建立当前点，不落 GDI 图元）。</summary>
/// <param name="X">目标 X。</param>
/// <param name="Y">目标 Y。</param>
public sealed record SurfaceMove(double X, double Y) : SurfacePathSegment;

/// <summary>直线到目标点。</summary>
/// <param name="X">目标 X。</param>
/// <param name="Y">目标 Y。</param>
public sealed record SurfaceLine(double X, double Y) : SurfacePathSegment;

/// <summary>圆弧（GDI 角度口径：0° = 3 点方向，顺时针为正）。</summary>
/// <param name="CenterX">圆心 X。</param>
/// <param name="CenterY">圆心 Y。</param>
/// <param name="Radius">半径。</param>
/// <param name="StartDegrees">起始角（度）。</param>
/// <param name="SweepDegrees">扫过角（度）。</param>
public sealed record SurfaceArc(
    double CenterX, double CenterY, double Radius, double StartDegrees, double SweepDegrees) : SurfacePathSegment;

/// <summary>二次贝塞尔到目标点。</summary>
/// <param name="ControlX">控制点 X。</param>
/// <param name="ControlY">控制点 Y。</param>
/// <param name="X">目标 X。</param>
/// <param name="Y">目标 Y。</param>
public sealed record SurfaceQuad(double ControlX, double ControlY, double X, double Y) : SurfacePathSegment;

/// <summary>三次贝塞尔到目标点。</summary>
/// <param name="C1X">控制点 1 X。</param>
/// <param name="C1Y">控制点 1 Y。</param>
/// <param name="C2X">控制点 2 X。</param>
/// <param name="C2Y">控制点 2 Y。</param>
/// <param name="X">目标 X。</param>
/// <param name="Y">目标 Y。</param>
public sealed record SurfaceCubic(double C1X, double C1Y, double C2X, double C2Y, double X, double Y) : SurfacePathSegment;

/// <summary>闭合当前图元。</summary>
public sealed record SurfaceClose : SurfacePathSegment;

/// <summary>
/// 载体无关的轮廓路径（BCL-only）。命令序列与 <c>SurfaceGeometry.Path</c> 逐条对应，
/// 因此 CPU 侧回放可做到顶点级等价；CSS/引擎侧只消费同一序列，不反向解析。
/// </summary>
/// <param name="Segments">命令序列（以 <see cref="SurfaceMove"/> 起、<see cref="SurfaceClose"/> 止）。</param>
public sealed record SurfacePath(IReadOnlyList<SurfacePathSegment> Segments)
{
    /// <summary>空路径（退化盒）。</summary>
    public static readonly SurfacePath Empty = new(Array.Empty<SurfacePathSegment>());

    /// <summary>直角矩形（与 <c>GraphicsPath.AddRectangle</c> 同一顶点序列：Move + 3 Line + Close）。</summary>
    /// <param name="x">左上 X。</param>
    /// <param name="y">左上 Y。</param>
    /// <param name="w">宽。</param>
    /// <param name="h">高。</param>
    public static SurfacePath FromRect(double x, double y, double w, double h)
    {
        // 用 float 表达式复刻 GraphicsPath.AddRectangle 的入参精度（输入本来就是 float 盒）。
        var fx = (float)x;
        var fy = (float)y;
        var fw = (float)w;
        var fh = (float)h;
        if (!(fw > 0) || !(fh > 0)) return Empty;

        var right = fx + fw;
        var bottom = fy + fh;
        return new SurfacePath(new SurfacePathSegment[]
        {
            new SurfaceMove(fx, fy),
            new SurfaceLine(right, fy),
            new SurfaceLine(right, bottom),
            new SurfaceLine(fx, bottom),
            new SurfaceClose(),
        });
    }

    /// <summary>
    /// 圆角矩形：与 <c>SurfaceGeometry.Path</c> **同一夹取（<see cref="BorderGeometry.Clamp"/>）、同一 AddLine/AddArc 次序**，
    /// 含零半径时的退化线段，保证顶点级等价。
    /// </summary>
    /// <param name="x">左上 X。</param>
    /// <param name="y">左上 Y。</param>
    /// <param name="w">宽。</param>
    /// <param name="h">高。</param>
    /// <param name="radii">四角半径（与调用方同一单位）。</param>
    public static SurfacePath FromRoundedRect(double x, double y, double w, double h, CornerRadii radii)
    {
        if (!(w > 0) || !(h > 0)) return Empty;
        // 用 float 表达式复刻 SurfaceGeometry.Path 的算式与精度（x + w - r 等逐步 float 运算）。
        var fx = (float)x;
        var fy = (float)y;
        var fw = (float)w;
        var fh = (float)h;
        var right = fx + fw;
        var bottom = fy + fh;

        var clamped = BorderGeometry.Clamp(radii, fw, fh);
        var topLeft = clamped.TopLeft;
        var topRight = clamped.TopRight;
        var bottomRight = clamped.BottomRight;
        var bottomLeft = clamped.BottomLeft;

        var segments = new List<SurfacePathSegment>(9)
        {
            new SurfaceMove(fx + topLeft, fy),
            new SurfaceLine(right - topRight, fy),
        };

        if (topRight > 0)
        {
            segments.Add(new SurfaceArc(right - topRight, fy + topRight, topRight, 270, 90));
        }
        else
        {
            segments.Add(new SurfaceLine(right, fy));
        }

        segments.Add(new SurfaceLine(right, bottom - bottomRight));

        if (bottomRight > 0)
        {
            segments.Add(new SurfaceArc(right - bottomRight, bottom - bottomRight, bottomRight, 0, 90));
        }
        else
        {
            segments.Add(new SurfaceLine(right, bottom));
        }

        segments.Add(new SurfaceLine(fx + bottomLeft, bottom));

        if (bottomLeft > 0)
        {
            segments.Add(new SurfaceArc(fx + bottomLeft, bottom - bottomLeft, bottomLeft, 90, 90));
        }
        else
        {
            segments.Add(new SurfaceLine(fx, bottom));
        }

        segments.Add(new SurfaceLine(fx, fy + topLeft));

        if (topLeft > 0)
        {
            segments.Add(new SurfaceArc(fx + topLeft, fy + topLeft, topLeft, 180, 90));
        }
        else
        {
            segments.Add(new SurfaceLine(fx, fy));
        }

        segments.Add(new SurfaceClose());
        return new SurfacePath(segments);
    }
}
