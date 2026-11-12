#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.LayoutKernel.Geometry;

namespace Modules.Frameworks.LayoutKernel.Abstractions;

/// <summary>最小派发抽象（宿主适配到自己的 UI 调度器；null = 同步消费）。</summary>
public interface IDispatcher
{
    void Post(Action action);
}

/// <summary>时钟抽象（退避窗口判定用；内核禁用 DateTime.Now）。</summary>
public interface ILayoutClock
{
    long NowMs { get; }
}

/// <summary>结构化追踪（键 + 字段）；内核不出现业务日志事件名。</summary>
public interface ILayoutTrace
{
    void Log(string key, IReadOnlyDictionary<string, object?> fields);
}

/// <summary>宿主就绪分类（重排门控输入）。</summary>
public enum HostReadiness
{
    /// <summary>宿主已解析、尺寸就绪 → 允许重排。</summary>
    Ready,

    /// <summary>宿主未挂载 → 等待挂载信号，不入队不空转。</summary>
    Blocked,

    /// <summary>宿主已挂载但基准瞬态未就绪（0×0）→ 有限退避重试。</summary>
    Retrying
}

/// <summary>
/// 宿主几何端口：快照与"解析布局基准"必须同源（同一实现），否则判定与重排会各读一套物理属性。
/// </summary>
public interface IHostMetrics
{
    /// <summary>宿主未就绪（0×0/未挂载）返回 false，快照不可用于值差判定。</summary>
    bool TryGetSnapshot(string scope, out GeometrySnapshot snapshot);

    HostReadiness Classify(string scope);

    /// <summary>节点当前设备 DPI；取不到返回 0（由调用方回退父节点/参考 DPI）。</summary>
    int ResolveDeviceDpi(LayoutNodeId node);
}

/// <summary>
/// 物理写入端口：仅 Bounds。宿主的 Suspend/Resume 由实现成对处理，内核不感知平台布局挂起。
/// </summary>
public interface IBoundsSink
{
    /// <summary>批量写入，返回实际变更数。</summary>
    int Apply(string scope, IReadOnlyList<LayoutWrite> writes);

    /// <summary>本次写入触发了基准回流（消费方需追加一轮重算）。</summary>
    bool RequiresReflowAfterApply { get; }

    /// <summary>批量窗口开始（对应宿主挂起布局）。</summary>
    void BeginBatch();

    /// <summary>批量窗口结束（对应宿主恢复布局；异常路径也必须调用）。</summary>
    void EndBatch();
}

/// <summary>分割条端口：方向/栏宽/距离的物理真源读写。</summary>
public interface ISplitterPort
{
    bool TryGetOrientation(LayoutNodeId node, out SplitterAxis axis);

    /// <summary>物理栏宽；取不到返回 null（调用方回退默认 4）。</summary>
    int? TryGetBarWidth(LayoutNodeId node);

    int GetDistance(LayoutNodeId node);

    void SetDistance(LayoutNodeId node, int distance);

    /// <summary>物理可写域的两端最小尺寸。</summary>
    bool TryGetPanelMins(LayoutNodeId node, out int panel1Min, out int panel2Min);
}
