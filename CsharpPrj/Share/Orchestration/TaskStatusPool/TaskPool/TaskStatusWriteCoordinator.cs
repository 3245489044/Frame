using System;
using System.Threading;
using System.Threading.Tasks;
using Share.Conversation.Ports;
using UniversalWorkflowFramework.StorageFramework.Delete;

namespace Share.TaskStatusPool.TaskPool;

/// <summary>
/// 任务状态写回执（唯一形态）：读前/读后结构事实 + 完成证据；<see cref="Committed"/> 只由
/// <see cref="CompletionRules"/> 判定，禁调用方自写布尔组合。
/// </summary>
public sealed record TaskStatusWriteReceipt(
    bool ExistsBefore,
    bool ExistsAfter,
    bool ActionInvoked,
    bool Created,
    long RevisionBefore,
    long RevisionAfter,
    bool RevisionSupported,
    TaskExecutionStatus? StatusBefore,
    TaskExecutionStatus? StatusAfter,
    DeleteCompletion Completion)
{
    /// <summary>完成成立（唯一判据 = <see cref="DeleteCompletion.IsComplete"/>）。</summary>
    public bool Committed => Completion.IsComplete;

    /// <summary>完成原因码（受控词表 = <see cref="CompletionReasonCodes"/>）。</summary>
    public string? Reason => Completion.ReasonCode;
}

/// <summary>
/// 任务状态写协调器（唯一业务写点）：读 → 置状态/整快照 → 终态 Active 收敛 → 单次载荷写 → 可选发布 → 回执。
/// <para>业务分支不进本类：Pause/Resume/Cancel 等池原语经 <c>effect</c> 注入；完成判据统一走
/// <see cref="CompletionRules"/>。底层持久化原语（UpdateStatusAsync/UpdatePayloadAsync）不计业务写者。</para>
/// </summary>
public sealed class TaskStatusWriteCoordinator<TItem>
    where TItem : ITaskPoolItem
{
    private readonly ITaskPoolPersistence<TItem> _persistence;
    private readonly ITaskStatusProjection<TItem> _projection;
    private readonly TaskSnapshotStatusService<TItem> _status;
    private readonly Action<TItem>? _publish;

    public TaskStatusWriteCoordinator(
        ITaskPoolPersistence<TItem> persistence,
        ITaskStatusProjection<TItem>? projection = null,
        Action<TItem>? publish = null)
    {
        _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        _projection = projection ?? SnapshotTaskStatusProjection<TItem>.Instance;
        _status = new TaskSnapshotStatusService<TItem>(_persistence, _projection);
        _publish = publish;
    }

    /// <summary>读取持久化权威状态；行不存在 ⇒ null（不可判定，禁默认）。</summary>
    public Task<TaskExecutionStatus?> ReadAsync(string taskKey, CancellationToken ct = default)
        => _status.ReadAsync(taskKey, ct);

    /// <summary>可出队候选探针（NotStarted ∧ Active）。</summary>
    public Task<bool> IsDequeuableCandidateAsync(string taskKey, CancellationToken ct = default)
        => _status.IsDequeuableCandidateAsync(taskKey, ct);

    /// <summary>直写状态（CAS + 终态 Active 收敛 + 载荷写）；不存在/并发冲突 ⇒ null。</summary>
    public Task<TItem?> ApplyAsync(
        string taskKey, TaskExecutionStatus status, Action<TItem>? mutate = null, CancellationToken ct = default)
        => _status.ApplyAsync(taskKey, status, mutate, ct);

    /// <summary>状态迁移提交：读前事实 → 效果（池原语，可空=直接 CAS）→ 读后事实 → 完成判据 → 回执。</summary>
    public async Task<TaskStatusWriteReceipt> CommitAsync(
        string taskKey,
        TaskExecutionStatus target,
        string cause,
        Func<CancellationToken, Task>? effect = null,
        bool publish = false,
        CancellationToken ct = default)
    {
        var key = (taskKey ?? string.Empty).Trim();
        _ = cause;
        var beforeProbe = string.IsNullOrWhiteSpace(key)
            ? TaskProbe.Absent("task-key-empty")
            : await _persistence.ProbeAsync(key, ct).ConfigureAwait(false);
        var beforeStatus = string.IsNullOrWhiteSpace(key)
            ? null
            : await _status.ReadAsync(key, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(key))
        {
            return BuildReceipt(beforeProbe, beforeProbe, actionInvoked: false, created: false,
                beforeStatus, afterStatus: null, target);
        }

        var actionInvoked = false;
        if (effect is not null)
        {
            await effect(ct).ConfigureAwait(false);
            actionInvoked = true;
        }
        else
        {
            var applied = await _status.ApplyAsync(key, target, mutate: null, ct).ConfigureAwait(false);
            actionInvoked = applied is not null;
        }

        var afterProbe = await _persistence.ProbeAsync(key, ct).ConfigureAwait(false);
        var afterStatus = await _status.ReadAsync(key, ct).ConfigureAwait(false);

        if (publish && afterProbe.Exists)
        {
            var afterItem = await _persistence.GetAsync(key, ct).ConfigureAwait(false);
            if (afterItem is not null) _publish?.Invoke(afterItem);
        }

        return BuildReceipt(beforeProbe, afterProbe, actionInvoked, created: false,
            beforeStatus, afterStatus, target);
    }

    /// <summary>
    /// 状态 upsert（行 patch/簿记写）：存在 ⇒ 走 CAS 迁移并可附带字段；不存在 ⇒ 经 <paramref name="create"/>
    /// 建最小簿记行（Active=false），禁由调用方另写第二路径。
    /// </summary>
    public async Task<TaskStatusWriteReceipt> UpsertAsync(
        string taskKey,
        TaskExecutionStatus target,
        Func<TItem>? create = null,
        Action<TItem>? mutate = null,
        bool publish = false,
        CancellationToken ct = default)
    {
        var key = (taskKey ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(key))
            return BuildReceipt(TaskProbe.Absent("task-key-empty"), TaskProbe.Absent("task-key-empty"),
                actionInvoked: false, created: false, beforeStatus: null, afterStatus: null, target);

        var beforeProbe = await _persistence.ProbeAsync(key, ct).ConfigureAwait(false);
        var existing = await _persistence.GetAsync(key, ct).ConfigureAwait(false);
        if (existing is not null)
            return await ApplyWithReceiptAsync(key, target, mutate, publish, ct).ConfigureAwait(false);

        if (create is null)
            return BuildReceipt(beforeProbe, beforeProbe, actionInvoked: false, created: false,
                beforeStatus: null, afterStatus: null, target);

        var item = create();
        _projection.SetStatus(item, target);
        if (TaskStatusSemantics.IsTerminal(target)) _projection.SetActive(item, false);
        mutate?.Invoke(item);
        await _persistence.EnqueueAsync(item, ct).ConfigureAwait(false);

        var afterProbe = await _persistence.ProbeAsync(key, ct).ConfigureAwait(false);
        if (publish) _publish?.Invoke(item);
        return BuildReceipt(beforeProbe, afterProbe, actionInvoked: true, created: true,
            beforeStatus: null, afterStatus: target, target);
    }

    /// <summary>整快照写（终态/会话完成）：单次载荷写 + 终态 Active 收敛 + 可选发布 + 回执。</summary>
    public Task<TaskStatusWriteReceipt> ReplaceSnapshotAsync(
        string taskKey,
        TItem item,
        bool publish = false,
        CancellationToken ct = default)
        => ReplaceSnapshotAsync(taskKey, item, writer: null, publish, ct);

    /// <summary>
    /// 整快照写（带外部写面）：<paramref name="writer"/> 非空时由调用方提供唯一整快照写（如会话 NodeWrite 合并策略），
    /// 协调器只负责终态收敛、前后探针与回执，禁再追加第二次载荷写。
    /// </summary>
    public async Task<TaskStatusWriteReceipt> ReplaceSnapshotAsync(
        string taskKey,
        TItem item,
        Func<string, TItem, CancellationToken, Task>? writer,
        bool publish = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var key = (taskKey ?? string.Empty).Trim();
        var beforeProbe = string.IsNullOrWhiteSpace(key)
            ? TaskProbe.Absent("task-key-empty")
            : await _persistence.ProbeAsync(key, ct).ConfigureAwait(false);
        var beforeStatus = string.IsNullOrWhiteSpace(key) ? null : await _status.ReadAsync(key, ct).ConfigureAwait(false);
        var target = _projection.GetStatus(item);
        if (TaskStatusSemantics.IsTerminal(target)) _projection.SetActive(item, false);

        if (!string.IsNullOrWhiteSpace(key))
        {
            // 外部 writer 只写载荷（如会话 NodeWrite 合并策略）；状态列须先经 CAS 迁移——
            // 载荷写原语按约定不改状态列（禁载荷驱动 envelope），若此处不迁移，终态永远停在旧值。
            if (writer is not null)
            {
                await ApplyStatusBeforeSnapshotAsync(key, target, beforeStatus, ct).ConfigureAwait(false);
                await writer(key, item, ct).ConfigureAwait(false);
            }
            else
            {
                await _persistence.UpdatePayloadAsync(key, item, ct).ConfigureAwait(false);
            }
        }

        var afterProbe = string.IsNullOrWhiteSpace(key)
            ? beforeProbe
            : await _persistence.ProbeAsync(key, ct).ConfigureAwait(false);
        if (publish) _publish?.Invoke(item);
        return BuildReceipt(beforeProbe, afterProbe, actionInvoked: true, created: false,
            beforeStatus, afterStatus: target, target);
    }

    /// <summary>快照写前的有界状态 CAS（同 <see cref="TaskSnapshotStatusService{TItem}.ApplyAsync"/> 口径：
    /// 以最新持久化状态为 from，冲突重读重试 ≤3 次；行不存在 / 已一致 ⇒ 无需迁移）。</summary>
    private async Task ApplyStatusBeforeSnapshotAsync(
        string key, TaskExecutionStatus target, TaskExecutionStatus? beforeStatus, CancellationToken ct)
    {
        var from = beforeStatus;
        for (var attempt = 0; attempt < 3 && from is { } current && current != target; attempt++)
        {
            if (await _persistence.UpdateStatusAsync(key, current, target, ct).ConfigureAwait(false))
            {
                return;
            }

            from = await _status.ReadAsync(key, ct).ConfigureAwait(false);
        }
    }

    private async Task<TaskStatusWriteReceipt> ApplyWithReceiptAsync(
        string key, TaskExecutionStatus target, Action<TItem>? mutate, bool publish, CancellationToken ct)
    {
        var beforeProbe = await _persistence.ProbeAsync(key, ct).ConfigureAwait(false);
        var beforeStatus = await _status.ReadAsync(key, ct).ConfigureAwait(false);
        var applied = await _status.ApplyAsync(key, target, mutate, ct).ConfigureAwait(false);
        var afterProbe = await _persistence.ProbeAsync(key, ct).ConfigureAwait(false);
        var afterStatus = await _status.ReadAsync(key, ct).ConfigureAwait(false);
        if (publish && applied is not null) _publish?.Invoke(applied);
        return BuildReceipt(beforeProbe, afterProbe, actionInvoked: applied is not null, created: false,
            beforeStatus, afterStatus, target);
    }

    private static TaskStatusWriteReceipt BuildReceipt(
        TaskProbe before,
        TaskProbe after,
        bool actionInvoked,
        bool created,
        TaskExecutionStatus? beforeStatus,
        TaskExecutionStatus? afterStatus,
        TaskExecutionStatus target)
    {
        var beforeObserved = created || before.Exists;
        var revisionSupported = created ? after.RevisionSupported : (before.RevisionSupported && after.RevisionSupported);
        var completion = CompletionRules.Judge(CompletionIntent.StateTransition, new CarrierSnapshot(
            ExistsAfter: after.Exists,
            RevisionBefore: created ? 0 : before.Revision,
            RevisionAfter: after.Revision,
            RevisionComparable: revisionSupported,
            StatusAfter: afterStatus?.ToString(),
            TargetStatus: target.ToString(),
            BeforeObserved: beforeObserved));

        return new TaskStatusWriteReceipt(
            before.Exists,
            after.Exists,
            actionInvoked,
            created,
            before.Revision,
            after.Revision,
            revisionSupported,
            beforeStatus,
            afterStatus,
            completion);
    }
}
