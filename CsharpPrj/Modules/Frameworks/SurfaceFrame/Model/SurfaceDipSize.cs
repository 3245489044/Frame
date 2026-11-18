#nullable enable

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>DIP 尺寸（帧计划视口口径；载体不共享类型）。</summary>
/// <param name="Width">宽（DIP）。</param>
/// <param name="Height">高（DIP）。</param>
public readonly record struct SurfaceDipSize(float Width, float Height)
{
    /// <summary>空尺寸。</summary>
    public static readonly SurfaceDipSize Empty = new(0f, 0f);

    /// <summary>是否为空（宽或高 &lt;= 0）。</summary>
    public bool IsEmpty => Width <= 0f || Height <= 0f;
}
