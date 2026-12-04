#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Modules.Threading.Orchestration;

namespace Strategy.SurfaceHosting;

/// <summary>
/// Surface 工作提交面（消费者唯一可见的票据能力）：帧合成、整窗上屏、刷新踢拍与屏幕求值。
/// <para>消费者拿不到 <see cref="IWorkLane"/>，也无法构造 <c>WorkTicket</c>，因此不能绕过阶段身份
/// 另投第二张同窗口票。实现由组合根唯一装配。</para>
/// </summary>
public interface ISurfaceComposeSubmitter
{
    /// <summary>指定车道是否可用（运行时已装配、未释放且非 inline）。</summary>
    bool IsAvailable(ThreadLane lane);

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

    /// <summary>提交刷新踢拍（Refresh 车道；单飞仍由调用方持有）。</summary>
    ValueTask<WorkResult> SubmitRefreshAsync(
        string windowId,
        string correlationId,
        TimeSpan executionBudget,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default);

    /// <summary>提交屏幕体积求值（Background 车道；MustDeliver，不设执行/新鲜度截止）。</summary>
    ValueTask<WorkResult> SubmitEvalAsync(
        string windowId,
        string correlationId,
        Func<CancellationToken, ValueTask> body,
        CancellationToken ct = default);

    /// <summary>Compose 车道快照（放弃归因读 Superseded/Dropped/Rejected）。</summary>
    LaneSnapshot Snapshot();

    /// <summary>窗口关闭时释放该窗口所有 Surface 阶段的代次记账。</summary>
    void ForgetWindow(string windowId);
}
