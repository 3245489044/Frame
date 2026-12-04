#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Modules.Frameworks.WorkIdentity;
using Modules.Threading.Orchestration;
using Strategy.SurfaceHosting;

namespace FrontEndDriven.Pipeline;

/// <summary>
/// Surface 工作提交面实现（**唯一车道解析点**；票据经内核 <see cref="WorkTicketIssuer"/> 发券）。
/// <para>四类工作共享窗口作用域，但用途/阶段不同：frame、present、refresh.kick、eval.screen
/// 不会落进同一代次命名空间。消费者只拿到接口与 <see cref="WorkResult"/>，无法构造票据。</para>
/// <para>每个 <see cref="IThreadingRuntime"/> 至多注册一个实例；不同 runtime（测试/宿主重建）互不影响。</para>
/// </summary>
public sealed class SurfaceComposeSubmitter : ISurfaceComposeSubmitter
{
    private static readonly object InstanceGate = new();
    private static readonly ConditionalWeakTable<IThreadingRuntime, SurfaceComposeSubmitter> Instances = new();

    private readonly IThreadingRuntime _runtime;
    private readonly IWorkLane _composeLane;
    private readonly IWorkLane _refreshLane;
    private readonly IWorkLane _evalLane;
    private readonly WorkIdentityAuthority _identity = new();

    /// <summary>内核唯一发券点：本提交面不直接构造票据（跨程序集构造能力已封）。</summary>
    private readonly WorkTicketIssuer _issuer = new();

    /// <summary>构造提交面并登记到 runtime；同一 runtime 的第二实例直接拒绝。</summary>
    public SurfaceComposeSubmitter(IThreadingRuntime runtime)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _composeLane = runtime.Lane(ThreadLane.Compose);
        _refreshLane = runtime.Lane(ThreadLane.Refresh);
        _evalLane = runtime.Lane(ThreadLane.Background);

        lock (InstanceGate)
        {
            if (Instances.TryGetValue(runtime, out _))
                throw new InvalidOperationException("同一 IThreadingRuntime 只能装配一个 SurfaceComposeSubmitter（禁止第二套代次账/写票点）");
            Instances.Add(runtime, this);
        }
    }

    /// <summary>是否属于指定 runtime（组合根据此区分幂等复用与 runtime 重建）。</summary>
    internal bool Owns(IThreadingRuntime runtime) => ReferenceEquals(_runtime, runtime);

    /// <inheritdoc />
    public bool IsAvailable(ThreadLane lane)
        => !_runtime.IsDisposed && ResolveLane(lane) is { IsInline: false };

    /// <inheritdoc />
    public ValueTask<WorkResult> SubmitFrameAsync(
        string windowId,
        string correlationId,
        TimeSpan executionBudget,
        TimeSpan freshnessBudget,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default)
        => SubmitAsync(
            ThreadLane.Compose, "surface.compose:frame:", purpose: "surface.frame.compose",
            "surface.compose", "frame", WorkCost.High,
            executionBudget, freshnessBudget, windowId, correlationId, body, ct);

    /// <inheritdoc />
    public ValueTask<WorkResult> SubmitPresentAsync(
        string windowId,
        string correlationId,
        TimeSpan executionBudget,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default)
        => SubmitAsync(
            ThreadLane.Compose, "surface.compose:present:", purpose: "surface.frame.present",
            "surface.compose", "present", WorkCost.High,
            executionBudget, null, windowId, correlationId, body, ct);

    /// <inheritdoc />
    public ValueTask<WorkResult> SubmitRefreshAsync(
        string windowId,
        string correlationId,
        TimeSpan executionBudget,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default)
        => SubmitAsync(
            ThreadLane.Refresh, "surface.refresh:", purpose: "surface.refresh.kick",
            "surface.refresh", "kick", WorkCost.High,
            executionBudget, null, windowId, correlationId, body, ct);

    /// <inheritdoc />
    public ValueTask<WorkResult> SubmitEvalAsync(
        string windowId,
        string correlationId,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default)
        => SubmitAsync(
            ThreadLane.Background, "surface.eval:", purpose: "surface.frame.screen_eval",
            "surface.eval", "screen", WorkCost.MustDeliver,
            null, null, windowId, correlationId, body, ct);

    /// <inheritdoc />
    public LaneSnapshot Snapshot() => _composeLane.Snapshot();

    /// <inheritdoc />
    public void ForgetWindow(string windowId)
    {
        if (string.IsNullOrWhiteSpace(windowId)) return;

        foreach (var identity in new[]
                 {
                     ("surface.compose", "frame"),
                     ("surface.compose", "present"),
                     ("surface.refresh", "kick"),
                     ("surface.eval", "screen"),
                 })
        {
            _identity.Forget(Key(windowId, identity.Item1, identity.Item2));
        }

        // 车道账本同样按 Scope.Id 清理；三条车道互不共享 _latest。
        _composeLane.ForgetKey(windowId);
        _refreshLane.ForgetKey(windowId);
        _evalLane.ForgetKey(windowId);
    }

    private IWorkLane? ResolveLane(ThreadLane lane) => lane switch
    {
        ThreadLane.Compose => _composeLane,
        ThreadLane.Refresh => _refreshLane,
        ThreadLane.Background => _evalLane,
        _ => null,
    };

    private async ValueTask<WorkResult> SubmitAsync(
        ThreadLane laneId,
        string idPrefix,
        string purpose,
        string keyPurpose,
        string stage,
        WorkCost cost,
        TimeSpan? executionBudget,
        TimeSpan? freshnessBudget,
        string windowId,
        string correlationId,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct)
    {
        var lane = ResolveLane(laneId);
        if (lane is null || _runtime.IsDisposed || lane.IsInline)
        {
            return WorkResult.Rejected(
                0, WorkReasonCode.LaneUnavailable, $"surface-{stage}-lane-unavailable",
                Environment.CurrentManagedThreadId);
        }

        var key = Key(windowId, keyPurpose, stage);
        using var lease = _identity.Acquire(key);

        var ticket = _issuer.Issue(new WorkTicketSpec
        {
            Id = idPrefix + windowId,
            Purpose = purpose,
            Lane = laneId,
            Affinity = WorkAffinity.Background,
            Cost = cost,
            Generation = lease.Generation,
            FreshnessDeadline = freshnessBudget,
            ExecutionDeadline = executionBudget,
            AllowDrop = true,
            CorrelationId = correlationId,
            Key = key,
        });

        return await lane.RunAsync(ticket, body, ct).ConfigureAwait(false);
    }

    private static WorkKey Key(string windowId, string purpose, string stage)
    {
        if (string.IsNullOrWhiteSpace(windowId))
            throw new ArgumentException("windowId 不能为空（Surface 工作键需要稳定作用域）", nameof(windowId));

        return new WorkKey(
            new WorkScope("surface.window", windowId),
            new WorkPurpose(purpose),
            stage);
    }
}
