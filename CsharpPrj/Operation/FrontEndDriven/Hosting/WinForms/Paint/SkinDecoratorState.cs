#nullable enable

using System.Threading;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// <see cref="SkinDecorator"/> 的运行期可变状态（**实例载体**）。
/// <para>
/// 静态侧只保留 <c>static readonly</c> 引用与转发入口，不再声明静态可变字段/自动属性（CW-09 / CM-GLOBAL-STATE）。
/// 形态与 <c>KeySpaceDeclarationHolder</c> 一致：消费方（Frame）定义持有者，组合根（Agent.Ui
/// <c>SurfaceThemeBinding</c>）经 <see cref="SkinDecorator.ConfigureFrameSources"/> 做端口唯一写入，
/// Frame 侧不反向依赖 Agent.Ui。
/// </para>
/// </summary>
internal sealed class SkinDecoratorState
{
    private bool _enabled;
    private long _skippedEmitted;
    private long _skippedPending;
    private long _skippedLastLogMs;

    /// <summary>是否启用 owner-draw（回退开关；默认关闭）。</summary>
    internal bool Enabled
    {
        get => Volatile.Read(ref _enabled);
        set => Volatile.Write(ref _enabled, value);
    }

    /// <summary>窗口帧视图声明端口（组合根注入一次；null ⇒ 渲染器走显式回退）。</summary>
    internal ISurfaceFrameGatherSource? FrameGatherSource { get; private set; }

    /// <summary>窗口帧宿主子模块装配端口（组合根注入一次；null ⇒ 渲染器可见降级）。</summary>
    internal ISurfaceFrameModuleSource? FrameModuleSource { get; private set; }

    /// <summary>端口唯一写入点（组合根装配期调用；幂等）。</summary>
    internal void ConfigureFrameSources(
        ISurfaceFrameGatherSource? gatherSource, ISurfaceFrameModuleSource? moduleSource)
    {
        FrameGatherSource = gatherSource;
        FrameModuleSource = moduleSource;
    }

    /// <summary>
    /// 记一次「快照面缺失」：首 3 条逐条落盘，之后每 5s 一条带累计数，避免每次绘制打一条同文。
    /// </summary>
    /// <param name="nowMs">当前时刻（<see cref="System.Environment.TickCount64"/>）。</param>
    /// <param name="suppressed">本条落盘时被抑制的累计条数（不含本条）。</param>
    /// <returns>true ⇒ 本条应落盘。</returns>
    internal bool TryTakeSkippedReport(long nowMs, out long suppressed)
    {
        Interlocked.Increment(ref _skippedPending);
        if (Volatile.Read(ref _skippedEmitted) >= 3 && nowMs - Volatile.Read(ref _skippedLastLogMs) < 5000)
        {
            suppressed = 0;
            return false;
        }

        suppressed = Interlocked.Exchange(ref _skippedPending, 0) - 1;
        Volatile.Write(ref _skippedLastLogMs, nowMs);
        Interlocked.Increment(ref _skippedEmitted);
        return true;
    }
}
