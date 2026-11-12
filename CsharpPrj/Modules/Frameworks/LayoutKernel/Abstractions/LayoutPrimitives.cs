#nullable enable

using System;
using Modules.Frameworks.LayoutKernel.Geometry;

namespace Modules.Frameworks.LayoutKernel.Abstractions;

/// <summary>布局节点标识：由宿主适配层映射（内核不感知 ECS Entity 或控件实例）。</summary>
public readonly record struct LayoutNodeId(long Id, int Version);

/// <summary>布局接管方式：原生接管（dock 非 Fill / anchor）不参与像素结算与投影。</summary>
public enum DockMode
{
    None,
    Fill,
    Top,
    Bottom,
    Left,
    Right,
    Anchor
}

/// <summary>分割方向（与平台枚举解耦；Vertical = 分割条竖直、沿宽切分）。</summary>
public enum SplitterAxis
{
    Vertical,
    Horizontal
}

/// <summary>布局声明（比例 / 固定像素 / 最小约束 / 回收优先级 / 接管方式）。</summary>
public readonly record struct LayoutConstraints(
    float Left,
    float Top,
    float Width,
    float Height,
    int MinWidthDip,
    int MinHeightDip,
    int ShrinkPriority,
    bool IsFixedPixels,
    bool FixedIsPixelUnit,
    int PixelLeft,
    int PixelTop,
    int PixelWidth,
    int PixelHeight,
    DockMode Dock,
    bool NativeHandled);

/// <summary>基准戳：上一次成功结算采用的父矩与输入指纹（脏判定的比对对象）。</summary>
public readonly record struct LayoutBasisStamp(
    int ParentLeft,
    int ParentTop,
    int ParentWidth,
    int ParentHeight,
    int DeviceDpi,
    long InputHash)
{
    public static readonly LayoutBasisStamp None = new(0, 0, 0, 0, 0, 0);
}

/// <summary>一次结算的输入快照（父内容框已换算到与输出同一坐标系）。</summary>
public readonly record struct LayoutInputs(
    LayoutConstraints Constraints,
    LayoutRect ParentContentBox,
    int DeviceDpi,
    int IntrinsicHeightPx,
    LayoutBasisStamp Stamp,
    long InputHash);

/// <summary>一次结算的输出（父相对→全局的换算由适配层或求解器按契约完成）。</summary>
public readonly record struct LayoutBox(
    int Left,
    int Top,
    int Width,
    int Height,
    int ParentWidth,
    int ParentHeight,
    long Generation)
{
    public LayoutRect Rect => new(Left, Top, Width, Height);
}

/// <summary>行带分配结果（供持久化/诊断；与 <c>ProportionalBandPolicy.Result</c> 同字段）。</summary>
public readonly record struct LayoutAllocation(
    int Left,
    int Top,
    int Width,
    int Height,
    int ParentWidth,
    int ParentHeight,
    int NominalWidth,
    int MinWidthPx,
    string Effective,
    int OverflowPx)
{
    public static readonly LayoutAllocation None = new(0, 0, 0, 0, 0, 0, 0, 0, string.Empty, 0);
}

/// <summary>一次物理写入请求（仅 Bounds，不含结构/属性/状态）。</summary>
public readonly record struct LayoutWrite(
    LayoutNodeId Node,
    int Left,
    int Top,
    int Width,
    int Height,
    long Generation);

/// <summary>
/// 单次布局 work 的结果：失败是返回值而不是逃逸异常。
/// <para><see cref="Progressed"/> 是可数事实：调度器据此区分"连锁前进"与"同输入自喂"。</para>
/// </summary>
public readonly struct LayoutWorkResult
{
    private LayoutWorkResult(Exception? cause, bool progressed)
    {
        Failure = cause;
        Progressed = progressed;
    }

    public Exception? Failure { get; }

    /// <summary>本次执行是否让几何/基准前进了一步。</summary>
    public bool Progressed { get; }

    public bool Succeeded => Failure is null;

    /// <summary>成功且前进了一步。</summary>
    public static LayoutWorkResult Completed => new(null, true);

    /// <summary>成功但几何没有任何变化（同输入重复执行 = 自喂）。</summary>
    public static LayoutWorkResult Satisfied => new(null, false);

    public static LayoutWorkResult Failed(Exception cause)
        => new(cause ?? throw new ArgumentNullException(nameof(cause)), false);
}
