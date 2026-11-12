#nullable enable

namespace Modules.Frameworks.LayoutKernel.Geometry;

/// <summary>
/// 宿主几何快照（值差判定输入）：尺寸 + form 相对原点 + DPI。
/// <para>与"解析布局基准"必须同源：同一份快照既用于决定是否重排，也用于重排时的基准，
/// 避免判定与重排各读一套物理属性。</para>
/// </summary>
public readonly record struct GeometrySnapshot
{
    /// <summary>宿主客户区宽度（布局基准尺寸）。</summary>
    public int Width { get; init; }

    /// <summary>宿主客户区高度（布局基准尺寸）。</summary>
    public int Height { get; init; }

    /// <summary>宿主全局 form 相对原点 X。</summary>
    public int OriginX { get; init; }

    /// <summary>宿主全局 form 相对原点 Y。</summary>
    public int OriginY { get; init; }

    /// <summary>宿主当前设备 DPI（覆盖显示缩放）。</summary>
    public int DeviceDpi { get; init; }

    /// <summary>宿主未就绪/尺寸非法 → 不能用于值差判定。</summary>
    public bool IsValid => Width > 0 && Height > 0;

    /// <summary>当前快照相较上一次是否发生几何变化（五字段全比较）。</summary>
    public readonly bool Changed(in GeometrySnapshot other)
        => Width != other.Width
        || Height != other.Height
        || OriginX != other.OriginX
        || OriginY != other.OriginY
        || DeviceDpi != other.DeviceDpi;

    public override readonly string ToString()
        => $"{Width}x{Height}@({OriginX},{OriginY})dpi={DeviceDpi}";
}
