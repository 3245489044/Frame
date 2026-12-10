using System;
using System.Threading;
using System.Threading.Tasks;

namespace Share.TaskStatusPool.TaskPool;

/// <summary>
/// 通用任务池宿主门面：入队 / 入队并等待 / 暂停恢复 / 状态 / 启停。
/// <para>执行器解析、领域初始化与暂停门由宿主经构造函数注入。</para>
/// </summary>
public sealed class TaskPoolHost<TItem, TResult> : IAsyncDisposable
    where TItem : ITaskPoolItem
{
    private readonly TaskPool<TItem, TResult> _pool;

    public TaskPoolHost(
        ITaskPoolPersistence<TItem> persistence,
        Func<TItem, string, CancellationToken, Task<TResult>> handler,
        TaskPoolOptions? options = null,
        ITaskPoolItemInitializer<TItem>? initializer = null,
        ITaskOutcomePolicy<TResult>? outcomePolicy = null,
        ITaskGroupDependencyProbe? dependencyProbe = null,
        IGroupAuditSource? groupAudit = null,
        IGroupStore? groupStore = null)
    {
        _pool = new TaskPool<TItem, TResult>(
            persistence,
            async (item, executionId, ct) =>
            {
                try
                {
                    var result = await handler(item, executionId, ct).ConfigureAwait(false);
                    _pool.Awaiters.Complete(item.TaskKey, result);
                    return result;
                }
                catch (Exception ex)
                {
                    _pool.Awaiters.Fail(item.TaskKey, ex);
                    throw;
                }
            },
            options,
            initializer,
            outcomePolicy,
            dependencyProbe,
            groupAudit,
            groupStore);
    }

    /// <summary>在途等待者数量（诊断）。</summary>
    public int PendingAwaiters => _pool.PendingAwaiters;

    public ITaskPool<TItem> Pool => _pool;

    public event EventHandler<TaskPoolStateChangedEventArgs>? TaskStateChanged
    {
        add => _pool.TaskStateChanged += value;
        remove => _pool.TaskStateChanged -= value;
    }

    public event EventHandler<TaskPoolConsumptionEventArgs>? ConsumptionObserved
    {
        add => _pool.ConsumptionObserved += value;
        remove => _pool.ConsumptionObserved -= value;
    }

    public void Start(CancellationToken ct = default) => _pool.Start(ct);

    public Task StopAsync() => _pool.StopAsync();

    public Task<long> EnqueueAsync(TItem item, CancellationToken ct = default) => _pool.EnqueueAsync(item, ct);

    public Task<TResult> EnqueueAndWaitAsync(TItem item, CancellationToken ct = default)
        => _pool.EnqueueAndWaitAsync(item, ct);

    public Task PauseAsync(string taskKey, string? source = null, string? reason = null, CancellationToken ct = default)
        => _pool.PauseAsync(taskKey, source, reason, ct);

    public Task ResumeAsync(string taskKey, CancellationToken ct = default) => _pool.ResumeAsync(taskKey, ct);

    public Task<TaskExecutionStatus> GetStatusAsync(string taskKey, CancellationToken ct = default)
        => _pool.GetStatusAsync(taskKey, ct);

    public Task<int> ProcessPendingAsync(CancellationToken ct = default) => _pool.ProcessPendingAsync(ct);

    /// <summary>提交并发组（C1/C2/C3/C12 由池内唯一实现校验；拒收返回结构码）。</summary>
    public Task<GroupSubmitReceipt> SubmitGroupAsync(
        TaskGroupDescriptor group, IReadOnlyList<TItem> items, CancellationToken ct = default)
        => _pool.SubmitGroupAsync(group, items, ct);

    /// <summary>等待组结算：返回全集结果（C9）。</summary>
    public Task<TaskGroupResult> WaitGroupAsync(string groupKey, CancellationToken ct = default)
        => _pool.WaitGroupAsync(groupKey, ct);

    /// <summary>组级取消（C7）：全成员取消。</summary>
    public Task<int> CancelGroupAsync(string groupKey, CancellationToken ct = default)
        => _pool.CancelGroupAsync(groupKey, ct);

    public ValueTask DisposeAsync() => _pool.DisposeAsync();
}
