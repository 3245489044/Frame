using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Share.Conversation.Ports;
using Share.TaskStatusPool.TaskPool;
using UniversalWorkflowFramework.Presence;
using UniversalWorkflowFramework.Relations;

namespace Operation.DataStoreDriven.Core;

/// <summary>
/// 任务池写透守卫（对齐公理 DerivedDataAutoMaintenance，见 Agent/Axioms）：包装 <see cref="ITaskPoolPersistence{TItem}"/>，
/// 入队（<see cref="EnqueueAsync"/>）自动建 task 图资源镜像、删除（<see cref="DeleteAsync"/>）自动级联移除镜像。
/// 任务只建一次图资源镜像（幂等）；状态/载荷更新**不**触达图库（端点已在入队建好，避免任务高频变化导致图抖动/写放大；
/// 端点缺失由一致性守护的对账补齐，见 IStorageConsistencyGuard）。
/// </summary>
public sealed class WriteThroughTaskPoolStore<TItem> : ITaskPoolPersistence<TItem>
    where TItem : ITaskPoolItem
{
    private readonly ITaskPoolPersistence<TItem> _inner;
    // 延迟解析（装配顺序无关）：任务池组合根先于存储/关系段执行是常态，
    // 构建期取实例会把「已装配但稍后注册」误判为缺失（这正是静默降级成裸 store 的成因）。
    private readonly Func<ReferenceGrounding?> _groundingOf;
    private readonly Func<IEntityMaterializer?> _materializerOf;
    // 只读取证端口（与 materializer 同一内核实例；缺省从 materializer 投影，禁第二套探针）。
    private readonly Func<IEntityFaceQuery?> _faceQueryOf;

    public WriteThroughTaskPoolStore(
        ITaskPoolPersistence<TItem> inner, ReferenceGrounding grounding, IEntityMaterializer? materializer = null)
        : this(inner, () => grounding, () => materializer, null)
    {
    }

    /// <summary>延迟解析构造：每次写入时才取落地端口（装配顺序无关；缺端口在首次写入即 fail-fast）。</summary>
    public WriteThroughTaskPoolStore(
        ITaskPoolPersistence<TItem> inner,
        Func<ReferenceGrounding?> groundingOf,
        Func<IEntityMaterializer?> materializerOf,
        Func<IEntityFaceQuery?>? faceQueryOf = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _groundingOf = groundingOf ?? throw new ArgumentNullException(nameof(groundingOf));
        _materializerOf = materializerOf ?? throw new ArgumentNullException(nameof(materializerOf));
        _faceQueryOf = faceQueryOf ?? (() => _materializerOf() as IEntityFaceQuery);
    }

    public Task InitializeAsync(CancellationToken ct = default) => _inner.InitializeAsync(ct);

    /// <summary>入队 → 写透 task 图镜像（Id=taskKey，幂等）；物化端口装配时以回执为唯一判据。</summary>
    public async Task<long> EnqueueAsync(TItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var id = await _inner.EnqueueAsync(item, ct).ConfigureAwait(false);

        // 落地单一实现：行由 inner 写入、端点由 materializer 的同源 repair 建立，
        // 回执 RequireComplete 就是「写后同源回读」断言（row + endpoint 均 Present）。
        // 缺 materializer ⇒ 装配缺陷：禁 endpoint-only 半落地（端点建了行没建同样不满足 required 载体）。
        var materializer = _materializerOf() ?? throw new InvalidOperationException(
            "taskpool-landing-materializer-missing：入队写透必须能解析 IEntityMaterializer，"
            + "禁以 EnsureTaskMirrorAsync 单建端点（半落地不满足 entities.ushar 的 required 载体契约）。");

        var receipt = await materializer
            .MaterializeAsync("task", item.TaskKey, ct)
            .ConfigureAwait(false);
        // 实体可用性唯一判据 = 只读取证（present）：required 载体不齐 ⇒ 立即失败。
        // 判据实现点 = IEntityFaceQuery（与物化同一内核实例），本层不再自行比较载体状态（禁第二判据点）。
        var faceQuery = _faceQueryOf() ?? throw new InvalidOperationException(
            "taskpool-landing-facequery-missing：入队写透必须能解析 IEntityFaceQuery（与 materializer 同实例）。");
        var snapshot = await faceQuery.InspectAsync(
            new EntityRef("task", item.TaskKey), ct).ConfigureAwait(false);
        if (!snapshot.AllRequiredPresent)
        {
            throw new InvalidOperationException(
                "taskpool-landing-required-carrier-unmet：" + string.Join(",", snapshot.UnsatisfiedRequired)
                + "（present: " + snapshot.Outcome + "）");
        }

        // 写后读自证（消费方同一探针 = _inner.ProbeAsync，与 ITaskQuery 读面同源）：
        // 实体面断言通过不蕴含「读面读得到」。本批为 shadow 档：分叉可见化但不阻断入队
        // （MacroFirst：新判据不得把主流程变成硬失败；翻 enforce 由装配显式开启）。
        IWriteReadSelfCheck selfCheckPort = new WriteReadSelfCheck();
        var selfCheck = await selfCheckPort
            .VerifyAsync("task:" + item.TaskKey, new TaskPoolPresenceProbe(_inner.ProbeAsync), item.TaskKey, ct)
            .ConfigureAwait(false);
        if (!selfCheck.Ok)
        {
            Operation.DataStoreDriven.Sqlite.TaskPoolWriteReadDiagnostics.Report(
                selfCheck.ReasonCode ?? WriteReadSelfCheck.DivergedCode, selfCheck.WriteFace);
        }

        return id;
    }

    public Task<IReadOnlyList<TItem>> ListAsync(TaskExecutionStatus status, int limit = 100, CancellationToken ct = default)
        => _inner.ListAsync(status, limit, ct);

    public Task<TItem?> GetAsync(string taskKey, CancellationToken ct = default) => _inner.GetAsync(taskKey, ct);

    /// <summary>状态更新：只写 SQL（不建/不重建图端点；漂移由对账补）。</summary>
    public Task<bool> UpdateStatusAsync(string taskKey, TaskExecutionStatus from, TaskExecutionStatus to, CancellationToken ct = default)
        => _inner.UpdateStatusAsync(taskKey, from, to, ct);

    /// <summary>载荷更新：只写 SQL（轮边界快照图写次数 = 0）。</summary>
    public Task UpdatePayloadAsync(string taskKey, TItem item, CancellationToken ct = default)
        => _inner.UpdatePayloadAsync(taskKey, item, ct);

    /// <summary>删除任务 → 级联移除 task 图镜像（RemoveResourceAsync 级联清边）。</summary>
    public async Task<bool> DeleteAsync(string taskKey, CancellationToken ct = default)
    {
        var removed = await _inner.DeleteAsync(taskKey, ct).ConfigureAwait(false);
        if (removed)
        {
            var grounding = _groundingOf() ?? throw new InvalidOperationException(
                "taskpool-landing-grounding-missing：删除写透必须能解析 ReferenceGrounding，禁静默遗留 task 图镜像。");
            await grounding.RemoveTaskMirrorAsync(taskKey, ct).ConfigureAwait(false);
        }
        return removed;
    }

    public Task<PagedTaskPool<TItem>> GetPageAsync(int offset, int pageSize, TaskExecutionStatus? status = null, CancellationToken ct = default)
        => _inner.GetPageAsync(offset, pageSize, status, ct);

    public Task<TaskProbe> ProbeAsync(string taskKey, CancellationToken ct = default)
        => _inner.ProbeAsync(taskKey, ct);
}
