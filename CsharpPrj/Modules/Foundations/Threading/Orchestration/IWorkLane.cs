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

    /// <summary>
    /// 释放某合并键的代际记账（键生命周期结束/窗口关闭时调用）。
    /// <para>只清理记账，不取消/不丢弃已入队工作：清理后同键可从任意代际重新开始。
    /// 无键记账的实现（inline/UI）为空操作。</para>
    /// </summary>
    void ForgetKey(string key);

    LaneSnapshot Snapshot();
}
