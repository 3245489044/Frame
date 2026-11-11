namespace Modules.Threading.Orchestration;

/// <summary>
/// 线程编排运行时：车道注册表 + 交付派发 + 观测 + 生命周期（组合根创建一次）。
/// </summary>
public interface IThreadingRuntime : IAsyncDisposable
{
    ThreadingRuntimeMode Mode { get; }

    int UiThreadId { get; }

    IWorkLane Lane(ThreadLane lane);

    /// <summary>交付派发：Ui = 宿主消息泵；Background/Engine = 内联（直接返回）。</summary>
    IThreadDispatcher Dispatcher(WorkAffinity affinity);

    /// <summary>启动车道 worker（幂等）；未调用时首个工作项也会自动启动。</summary>
    ValueTask StartAsync(CancellationToken ct = default);

    ThreadingSnapshot Snapshot();
}
