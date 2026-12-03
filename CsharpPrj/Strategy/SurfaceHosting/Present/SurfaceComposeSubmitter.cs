#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Modules.Frameworks.WorkIdentity;
using Modules.Threading.Orchestration;
using Share.SurfacePaint.Hosting;

namespace Strategy.SurfaceHosting.Present;

/// <summary>
/// 表面合成提交面（**唯一写票点**）：帧合成与整窗上屏两个阶段只能经此提交到 Compose 车道。
/// <para>为什么不给消费者 <c>IWorkLane</c>：拿到车道就能自己拼第二张同窗口票，重新制造
/// 「两阶段共用命名空间」的互判重复（2026-12-03 R1）。本接口把「键 + 代次 + 票」收在一个实现里，
/// 消费者只交工作体，构造不出第二张票。</para>
/// </summary>
public interface ISurfaceComposeSubmitter
{
    /// <summary>车道是否可用（运行时已装配且 Compose 车道非 inline）；false ⇒ 调用方走就地合成回退。</summary>
    bool IsAvailable { get; }

    /// <summary>提交帧合成阶段（产物 = 快照：页场 + 逐卡面）。</summary>
    ValueTask<WorkResult> SubmitFrameAsync(
        string windowId,
        string correlationId,
        TimeSpan executionBudget,
        TimeSpan freshnessBudget,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default);

    /// <summary>提交整窗上屏合成阶段（产物 = 最终整窗位图）。</summary>
    ValueTask<WorkResult> SubmitPresentAsync(
        string windowId,
        string correlationId,
        TimeSpan executionBudget,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default);

    /// <summary>Compose 车道快照（放弃归因读 Superseded/Dropped/Rejected）。</summary>
    LaneSnapshot Snapshot();

    /// <summary>窗口关闭时释放该窗口两个阶段的代次记账。</summary>
    void ForgetWindow(string windowId);
}

/// <summary>
/// 合成提交面实现（进程级单实例，由组合根装配一次）。
/// <para>代次单源 = 内部 <see cref="WorkIdentityAuthority"/>；票构造是本类型私有实现，
/// 消费者拿到的只有 <see cref="WorkResult"/>，无法影响键或代次。</para>
/// </summary>
public sealed class SurfaceComposeSubmitter : ISurfaceComposeSubmitter
{
    private readonly IThreadingRuntime _runtime;
    private readonly IWorkLane _lane;
    private readonly WorkIdentityAuthority _identity = new();

    /// <summary>构造提交面（组合根持有；运行时须已完成车道装配）。</summary>
    public SurfaceComposeSubmitter(IThreadingRuntime runtime)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _lane = runtime.Lane(ThreadLane.Compose);
    }

    /// <inheritdoc />
    public bool IsAvailable => !_runtime.IsDisposed && !_lane.IsInline;

    /// <inheritdoc />
    public ValueTask<WorkResult> SubmitFrameAsync(
        string windowId,
        string correlationId,
        TimeSpan executionBudget,
        TimeSpan freshnessBudget,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default)
        => SubmitAsync(
            SurfaceWorkKey.Frame, "surface.compose:frame:", "surface.frame.compose",
            windowId, correlationId, executionBudget, freshnessBudget, body, ct);

    /// <inheritdoc />
    public ValueTask<WorkResult> SubmitPresentAsync(
        string windowId,
        string correlationId,
        TimeSpan executionBudget,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default)
        => SubmitAsync(
            SurfaceWorkKey.Present, "surface.compose:present:", "surface.frame.present",
            windowId, correlationId, executionBudget, null, body, ct);

    /// <inheritdoc />
    public LaneSnapshot Snapshot() => _lane.Snapshot();

    /// <inheritdoc />
    public void ForgetWindow(string windowId)
    {
        if (string.IsNullOrWhiteSpace(windowId)) return;

        _identity.Forget(SurfaceWorkKey.Frame(windowId));
        _identity.Forget(SurfaceWorkKey.Present(windowId));
    }

    private async ValueTask<WorkResult> SubmitAsync(
        Func<string, WorkKey> keyOf,
        string idPrefix,
        string purpose,
        string windowId,
        string correlationId,
        TimeSpan executionBudget,
        TimeSpan? freshnessBudget,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct)
    {
        if (!IsAvailable)
            return WorkResult.Rejected(
                0, WorkReasonCode.LaneUnavailable, "compose-submitter-unavailable",
                Environment.CurrentManagedThreadId);

        var key = keyOf(windowId);
        using var lease = _identity.Acquire(key);

        var ticket = new WorkTicket(
            Id: idPrefix + windowId,
            Purpose: purpose,
            Lane: ThreadLane.Compose,
            Affinity: WorkAffinity.Background,
            Cost: WorkCost.High,
            Generation: lease.Generation,
            FreshnessDeadline: freshnessBudget,
            ExecutionDeadline: executionBudget,
            AllowDrop: true,
            CorrelationId: correlationId,
            Key: key);

        return await _lane.RunAsync(ticket, body, ct).ConfigureAwait(false);
    }
}
