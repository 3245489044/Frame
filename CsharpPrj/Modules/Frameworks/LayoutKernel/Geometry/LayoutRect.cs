#nullable enable

using System;

namespace Modules.Frameworks.LayoutKernel.Geometry;

/// <summary>
/// 纯整数矩形（物理像素，父相对或全局由调用方约定）。
/// 内核不引用 System.Drawing：矩形只用本类型传递，宿主适配层负责与平台类型互转。
/// </summary>
public readonly struct LayoutRect : IEquatable<LayoutRect>
{
    public LayoutRect(int x, int y, int width, int height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }

    public int Right => X + Width;
    public int Bottom => Y + Height;

    /// <summary>宽高均为正（位置可为负：负偏移在分区布局里合法）。</summary>
    public bool IsValid => Width > 0 && Height > 0;

    public bool Equals(LayoutRect other)
        => X == other.X && Y == other.Y && Width == other.Width && Height == other.Height;

    public override bool Equals(object? obj) => obj is LayoutRect other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X, Y, Width, Height);

    public override string ToString() => $"{X},{Y},{Width}x{Height}";
}
