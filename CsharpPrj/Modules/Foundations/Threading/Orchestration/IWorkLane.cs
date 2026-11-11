namespace Modules.Threading.Orchestration;

/// <summary>
/// 车道执行契约：业务只提交 <see cref="WorkTicket"/> + 工作体，返回结果事实；
/// 线程/队列/预算/合并由实现拥有。
/// </summary>
public interface IWorkLane
{
    ThreadLane Lane { get; }

    /// <summary>true = 回退态（就地执行，无线程/队列）；用于回退验证与健康摘要。</summary>
    bool IsInline { get; }

    ValueTask<WorkResult> RunAsync(WorkTicket ticket, Func<CancellationToken, ValueTask> body);

    LaneSnapshot Snapshot();
}
