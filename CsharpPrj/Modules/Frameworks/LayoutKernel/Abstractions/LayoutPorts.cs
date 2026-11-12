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

/// <summary>宿主几何信号源：订阅/退订 scope 宿主的失效信号（Resize/Move 等），触发时回调回路。</summary>
public interface ILayoutSignalSource
{
    /// <summary>订阅 scope 宿主的几何信号；已订阅同宿主时幂等。</summary>
    void Attach(string scope);

    /// <summary>退订 scope 宿主的几何信号（即使用户已释放宿主也不得抛异常）。</summary>
    void Detach(string scope);
}

/// <summary>兜底扫描节拍源（宿主 Timer/Dispatcher）：只有生产装配启动，测试态不启动。</summary>
public interface ILayoutTickSource
{
    /// <summary>按固定间隔回调 <paramref name="tick"/>；重复调用等价于先 Stop 再 Start。</summary>
    void Start(int intervalMs, Action tick);

    /// <summary>停止并释放底层节拍资源。</summary>
    void Stop();
}

/// <summary>
/// 一次重排需要的宿主能力（不泄漏宿主控件）：基准决议、重算、投影、上报。
/// 全部实现只在宿主线程调用，回路保持单消费者假设。
/// </summary>
public interface ILayoutReflowPort
{
    /// <summary>更新 scope 的布局基准（幂等；宿主变化才写）。</summary>
    void ResolveBasis(string scope);

    /// <summary>scope 感知重算（只重算脏块）。</summary>
    void Recalculate(string scope);

    /// <summary>差异投影，返回本轮实际写入数。</summary>
    int Project(string scope);

    /// <summary>本轮投影是否触发基准回流（消费方需追加一轮重算）。</summary>
    bool RequiresReflowAfterProjection { get; }

    /// <summary>收敛报告后置上报（唯一上报点）。</summary>
    void FlushReport(string scope);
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
