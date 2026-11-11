namespace Modules.Threading.Orchestration;

/// <summary>运行时总快照：全部车道 + UI 线程 + 模式 + 释放态（健康摘要唯一读取面）。</summary>
public sealed record ThreadingSnapshot(
    int UiThreadId,
    ThreadingRuntimeMode RuntimeMode,
    bool Disposed,
    IReadOnlyDictionary<ThreadLane, LaneSnapshot> Lanes);
