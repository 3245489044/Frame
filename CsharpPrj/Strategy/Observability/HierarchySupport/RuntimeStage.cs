using Modules.DeclarativeDataflow.RunState;
using Share.TaskStatusPool.TaskPool;

namespace Share.HierarchySupport;

/// <summary>
/// 运行时快照 stage 的**投影视图**（SingleImplementation）—— 词表本体唯一真源 =
/// <see cref="RunStateStage"/>；本类只把同一组受控词以「快照发布面」的名字重新导出，
/// 不再持有第二份字符串字面量（失败/取消经 <see cref="Failed"/>/<see cref="Cancelled"/> 直通，禁折叠成 idle）。
/// <para>查询端与投影端读同一组词：同一 <c>failed</c>/<c>faulted</c>/<c>cancelled</c> 在两侧得到同一个值。</para>
/// </summary>
public static class RuntimeStage
{
    /// <summary>run 启动边界。</summary>
    public const string Started = RunStateStage.Started;

    /// <summary>循环执行中（每轮 next 边界）。</summary>
    public const string Running = RunStateStage.Running;

    /// <summary>run 终态边界。</summary>
    public const string Completed = RunStateStage.Completed;

    /// <summary>空 / 未运行占位。</summary>
    public const string Idle = RunStateStage.Idle;

    /// <summary>暂停（状态列写入、非循环内）。</summary>
    public const string Paused = RunStateStage.Paused;

    /// <summary>失败终态（与 <see cref="RunStateStage.Failed"/> 同值；禁折叠为 idle）。</summary>
    public const string Failed = RunStateStage.Failed;

    /// <summary>取消终态（与 <see cref="RunStateStage.Cancelled"/> 同值；禁折叠为 idle）。</summary>
    public const string Cancelled = RunStateStage.Cancelled;

    /// <summary>由任务生命周期状态映射 stage（任务池状态列写入路径）：
    /// Completed→completed；Paused→paused；Running→running（含暂停恢复）；Cancelled→cancelled；Faulted→failed；
    /// NotStarted/未知 → 未运行占位 idle。</summary>
    public static string FromStatus(TaskExecutionStatus status) => status switch
    {
        TaskExecutionStatus.Completed => Completed,
        TaskExecutionStatus.Paused => Paused,
        TaskExecutionStatus.Running => Running,
        TaskExecutionStatus.Cancelled => Cancelled,
        TaskExecutionStatus.Faulted => Failed,
        _ => Idle,
    };

    /// <summary>归一任意 stage 字符串到受控词（唯一表 = <see cref="RunStateStage.Normalize"/>：
    /// 识别 started/running/paused/completed/done/failed/faulted/error/cancelled/canceled，未知 → idle）。</summary>
    public static string Normalize(string? stage) => RunStateStage.Normalize(stage);
}
