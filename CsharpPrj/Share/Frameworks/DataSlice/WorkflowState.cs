using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Share.CommitKernel;

namespace Share.DataSlice;

/// <summary>
/// 工作流聚合身份：<c>Kind</c> = 聚合类型（类型级，不含实例状态），<c>Value</c> = 业务稳定键。
/// <para>实例值只允许出现在运行时/账本行，禁止进入状态机定义或声明面。</para>
/// </summary>
public readonly record struct WorkflowAggregateId(string Kind, string Value)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Kind))
            throw new ArgumentException("WorkflowAggregateId.Kind 不可为空。", nameof(Kind));
        if (string.IsNullOrWhiteSpace(Value))
            throw new ArgumentException("WorkflowAggregateId.Value 不可为空。", nameof(Value));
    }

    public override string ToString() => Kind + ":" + Value;
}

/// <summary>
/// 工作流状态快照（当前状态 + 版本 + 事件序号 + 运行槽）。
/// <para>本类型是「读模型」，不是第二状态根：唯一真源 = <see cref="SliceWorkflowStatePort"/> 写的事件账本。</para>
/// </summary>
public sealed record WorkflowStateScope(
    WorkflowAggregateId Aggregate,
    long Version,
    long EventSeq,
    string State,
    IReadOnlyDictionary<string, string> Slots)
{
    public static IReadOnlyDictionary<string, string> EmptySlots { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public static WorkflowStateScope Initial(WorkflowAggregateId aggregate, string state)
        => new(aggregate, 0, 0, state, EmptySlots);

    public void Validate()
    {
        Aggregate.Validate();
        if (Version < 0) throw new ArgumentOutOfRangeException(nameof(Version), Version, "版本不可为负。");
        if (EventSeq < 0) throw new ArgumentOutOfRangeException(nameof(EventSeq), EventSeq, "事件序号不可为负。");
        if (string.IsNullOrWhiteSpace(State)) throw new ArgumentException("State 不可为空。", nameof(State));
    }
}

/// <summary>一条工作流迁移（类型级事实 + 归因）。</summary>
public sealed record WorkflowTransition(
    string From,
    string Event,
    string To,
    string? Step = null,
    string? Cause = null);

/// <summary>工作流提交结果（受控词；Accepted 不属于本端口：提交即落账或拒绝）。</summary>
public sealed record WorkflowCommitResult(
    CommitOutcome Outcome,
    long Version,
    long EventSeq,
    string CommitId,
    string? ReasonCode = null)
{
    public bool IsCommitted => Outcome is CommitOutcome.Committed or CommitOutcome.Replayed;

    public static WorkflowCommitResult Rejected(string commitId, long version, long eventSeq, string reason)
        => new(CommitOutcome.Rejected, version, eventSeq, commitId, reason);
}

/// <summary>
/// 工作流状态端口：唯一写入口。
/// <para>写入 = 领域变更 + 事件行 + 快照行同一次追加；读取 = 快照命中或事件重放。</para>
/// <para>本端口不解释领域语义：表名/键/载荷由调用方给出，内核只保证账本与重放。</para>
/// </summary>
public interface IWorkflowStatePort
{
    /// <summary>读取聚合当前状态；不存在 ⇒ null（不伪造初始状态）。</summary>
    Task<WorkflowStateScope?> LoadAsync(WorkflowAggregateId id, CancellationToken ct = default);

    /// <summary>
    /// 提交一次迁移：乐观并发按 <paramref name="scope"/>.Version 校验；同 <paramref name="idempotencyKey"/> 重放不产生第二条事件。
    /// </summary>
    Task<WorkflowCommitResult> CommitAsync(
        WorkflowStateScope scope,
        WorkflowTransition transition,
        IReadOnlyList<Mutation> mutations,
        IReadOnlyDictionary<string, string>? nextSlots,
        string idempotencyKey,
        CancellationToken ct = default);
}

/// <summary>
/// <see cref="IWorkflowStatePort"/> 的 DataSlice 实现：复用 append-only 账本，不新增第三账本。
/// <para>事件表 <c>workflow.event</c>（append-only，key = aggregateId）；快照表 <c>workflow.snapshot</c>（可重建）。</para>
/// <para>并发：同进程内串行门；跨进程需载体层 CAS（本层不伪装成分布式锁）。</para>
/// </summary>
public sealed class SliceWorkflowStatePort : IWorkflowStatePort
{
    public const string EventTable = "workflow.event";
    public const string SnapshotTable = "workflow.snapshot";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // 读面只依赖只读载体（ISliceReadStore）：生产装配持有 SqlSliceReadStore（只读连接），
    // 写面唯一经 ISliceAppender；ISliceStore 是其子类型，既有调用方不受影响。
    private readonly ISliceReadStore _store;
    private readonly ISliceAppender _appender;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SliceWorkflowStatePort(ISliceReadStore store, ISliceAppender appender, TimeProvider? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _appender = appender ?? throw new ArgumentNullException(nameof(appender));
        _clock = clock ?? TimeProvider.System;
    }

    public Task<WorkflowStateScope?> LoadAsync(WorkflowAggregateId id, CancellationToken ct = default)
    {
        id.Validate();
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(LoadCore(id));
    }

    public async Task<WorkflowCommitResult> CommitAsync(
        WorkflowStateScope scope,
        WorkflowTransition transition,
        IReadOnlyList<Mutation> mutations,
        IReadOnlyDictionary<string, string>? nextSlots,
        string idempotencyKey,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(transition);
        ArgumentNullException.ThrowIfNull(mutations);
        scope.Validate();
        if (string.IsNullOrWhiteSpace(transition.Event))
            throw new ArgumentException("WorkflowTransition.Event 不可为空。", nameof(transition));
        if (string.IsNullOrWhiteSpace(transition.To))
            throw new ArgumentException("WorkflowTransition.To 不可为空。", nameof(transition));
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new ArgumentException("幂等键不可为空。", nameof(idempotencyKey));
        foreach (var mutation in mutations) mutation.Validate();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existingCommit = _store.GetCommit(idempotencyKey);
            if (existingCommit is not null)
            {
                var existing = LoadCore(scope.Aggregate);
                return new WorkflowCommitResult(
                    CommitOutcome.Replayed,
                    existing?.Version ?? 0,
                    existing?.EventSeq ?? 0,
                    idempotencyKey,
                    "workflow-replay");
            }

            var current = LoadCore(scope.Aggregate);
            if (current is null)
            {
                if (scope.Version != 0)
                {
                    return WorkflowCommitResult.Rejected(
                        idempotencyKey, 0, 0, "workflow-unknown-aggregate");
                }

                if (!string.Equals(transition.From, scope.State, StringComparison.Ordinal))
                {
                    return WorkflowCommitResult.Rejected(
                        idempotencyKey, 0, 0, "workflow-from-mismatch");
                }
            }
            else
            {
                if (current.Version != scope.Version)
                {
                    return WorkflowCommitResult.Rejected(
                        idempotencyKey, current.Version, current.EventSeq, "commit-revision-conflict");
                }

                if (!string.Equals(transition.From, current.State, StringComparison.Ordinal))
                {
                    return WorkflowCommitResult.Rejected(
                        idempotencyKey, current.Version, current.EventSeq, "workflow-from-mismatch");
                }
            }

            var nextVersion = (current?.Version ?? 0) + 1;
            var nextEventSeq = (current?.EventSeq ?? 0) + 1;
            var at = _clock.GetUtcNow();
            var slots = nextSlots ?? current?.Slots ?? scope.Slots;
            var aggregate = scope.Aggregate.ToString();

            var eventDto = new EventDto(
                V: 1,
                Kind: scope.Aggregate.Kind,
                Aggregate: aggregate,
                Version: nextVersion,
                EventSeq: nextEventSeq,
                From: transition.From,
                Event: transition.Event,
                To: transition.To,
                Step: transition.Step,
                Cause: transition.Cause,
                At: at,
                Mutations: mutations.Select(static m => new MutationDto(
                    m.Op.ToString(), m.Table, m.Key, m.Next)).ToArray(),
                Slots: slots);

            var snapshotDto = new SnapshotDto(
                V: 1,
                Kind: scope.Aggregate.Kind,
                Aggregate: aggregate,
                Version: nextVersion,
                EventSeq: nextEventSeq,
                State: transition.To,
                Slots: slots);

            var eventJson = JsonSerializer.Serialize(eventDto, JsonOptions);
            var snapshotJson = JsonSerializer.Serialize(snapshotDto, JsonOptions);

            var drafts = new List<ChangeDraft>(mutations.Count + 2);
            foreach (var mutation in mutations)
            {
                var isDelete = mutation.Op == CommitOp.Delete;
                var content = isDelete ? null : mutation.Next;
                drafts.Add(new ChangeDraft(
                    mutation.Table,
                    mutation.Key,
                    isDelete ? ChangeOp.Delete : ChangeOp.Update,
                    content,
                    content is null ? 0 : Encoding.UTF8.GetByteCount(content),
                    at));
            }

            drafts.Add(new ChangeDraft(
                EventTable,
                aggregate,
                ChangeOp.Insert,
                eventJson,
                Encoding.UTF8.GetByteCount(eventJson),
                at));

            drafts.Add(new ChangeDraft(
                SnapshotTable,
                aggregate,
                ChangeOp.Update,
                snapshotJson,
                Encoding.UTF8.GetByteCount(snapshotJson),
                at));

            var commit = new CommitDraft(
                idempotencyKey,
                at,
                transition.Cause,
                Parent: null,
                CommitKind.Normal);

            try
            {
                await _appender.AppendAsync(drafts, commit, ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                return WorkflowCommitResult.Rejected(
                    idempotencyKey, current?.Version ?? 0, current?.EventSeq ?? 0,
                    "workflow-append-rejected:" + ex.Message);
            }

            return new WorkflowCommitResult(
                CommitOutcome.Committed, nextVersion, nextEventSeq, idempotencyKey);
        }
        finally
        {
            _gate.Release();
        }
    }

    private WorkflowStateScope? LoadCore(WorkflowAggregateId id)
    {
        var key = id.ToString();
        var head = _store.GetHead(SnapshotTable, key);
        if (head?.Hash is { } snapshotHash)
        {
            var snapshot = Deserialize<SnapshotDto>(ReadBlob(snapshotHash), SnapshotTable + "/" + key);
            return new WorkflowStateScope(
                id, snapshot.Version, snapshot.EventSeq, snapshot.State,
                snapshot.Slots ?? WorkflowStateScope.EmptySlots);
        }

        var events = _store.GetHistory(EventTable, key);
        if (events.Count == 0) return null;

        WorkflowStateScope? state = null;
        foreach (var change in events)
        {
            if (change.Next is null) continue;
            var evt = Deserialize<EventDto>(ReadBlob(change.Next.Value), EventTable + "/" + key);
            state = new WorkflowStateScope(
                id, evt.Version, evt.EventSeq, evt.To,
                evt.Slots ?? WorkflowStateScope.EmptySlots);
        }

        return state;
    }

    private string ReadBlob(ContentId id)
    {
        var bytes = _store.GetBlob(id)
            ?? throw new InvalidOperationException("workflow-blob-missing:" + id.Hash);
        return Encoding.UTF8.GetString(bytes);
    }

    private static T Deserialize<T>(string json, string where)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions)
                ?? throw new InvalidOperationException("workflow-payload-null:" + where);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("workflow-payload-corrupt:" + where, ex);
        }
    }

    private sealed record MutationDto(string Op, string Table, string Key, string? Next);

    private sealed record EventDto(
        int V,
        string Kind,
        string Aggregate,
        long Version,
        long EventSeq,
        string From,
        string Event,
        string To,
        string? Step,
        string? Cause,
        DateTimeOffset At,
        IReadOnlyList<MutationDto> Mutations,
        IReadOnlyDictionary<string, string>? Slots);

    private sealed record SnapshotDto(
        int V,
        string Kind,
        string Aggregate,
        long Version,
        long EventSeq,
        string State,
        IReadOnlyDictionary<string, string>? Slots);
}



