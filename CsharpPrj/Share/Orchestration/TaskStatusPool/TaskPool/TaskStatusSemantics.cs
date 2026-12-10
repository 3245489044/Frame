using System;

namespace Share.TaskStatusPool.TaskPool;

/// <summary>
/// 任务状态语义单源（终态 / 可激活 / 可出队 / 受控词解析 / 调度触发器映射）。
/// <para>终态集合只有一处实现；展示矩阵与 HSM 终态由 <c>TaskStatusParity</c> 门禁对账。</para>
/// </summary>
public static class TaskStatusSemantics
{
    /// <summary>终态唯一集合（Completed / Faulted / Cancelled）。</summary>
    public static bool IsTerminal(TaskExecutionStatus status)
        => status is TaskExecutionStatus.Completed
            or TaskExecutionStatus.Faulted
            or TaskExecutionStatus.Cancelled;

    /// <summary>在途（运行中/暂停中）：编辑、删除、重复入队守卫的唯一判据。</summary>
    public static bool IsInFlight(TaskExecutionStatus status)
        => status is TaskExecutionStatus.Running or TaskExecutionStatus.Paused;

    /// <summary>激活标志是否可置位：终态不得再被唤醒消费。</summary>
    public static bool IsActiveAllowed(TaskExecutionStatus status) => !IsTerminal(status);

    /// <summary>可出队候选：仅「未开始 ∧ 已激活」（消费门唯一判据）。</summary>
    public static bool IsDequeuable(TaskExecutionStatus status, bool active)
        => status == TaskExecutionStatus.NotStarted && active;

    /// <summary>受控词解析：未知 / 空 ⇒ false（禁默认、禁自造别名）。</summary>
    public static bool TryParse(string? value, out TaskExecutionStatus status)
    {
        status = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        return Enum.TryParse(value.Trim(), ignoreCase: true, out status)
            && Enum.IsDefined(typeof(TaskExecutionStatus), status);
    }

    /// <summary>受控词解析（失败即抛；调用方须显式处理未知词，禁静默改写）。</summary>
    public static TaskExecutionStatus Parse(string? value)
        => TryParse(value, out var status)
            ? status
            : throw new ArgumentException($"未知任务状态词：{value}", nameof(value));

    /// <summary>状态词归一（大小写 / 下划线 / 连字符无关；未知 ⇒ 空串）。</summary>
    public static string Normalize(string? value)
        => (value ?? string.Empty).Trim().ToLowerInvariant().Replace("_", string.Empty).Replace("-", string.Empty);

    /// <summary>调度镜像触发器唯一映射（池状态 + 先前状态 ⇒ 根机触发器；null = 无触发器）。</summary>
    public static string? MapTrigger(string? status, string? prior)
        => Normalize(status) switch
        {
            "running" => Normalize(prior) == "paused" ? "resume" : "start",
            "paused" => "pause",
            "completed" => "complete",
            "faulted" => "fault",
            "cancelled" => "cancel",
            // 显式重入 = 同键从终态再次入队（池入队复位后发布 notstarted）⇒ 触发根机 Terminal→Accepted。
            "notstarted" => Normalize(prior) is "completed" or "faulted" or "cancelled" ? "retry" : null,
            _ => null,
        };
}
