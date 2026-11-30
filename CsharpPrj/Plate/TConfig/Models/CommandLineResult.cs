namespace TConfig;

/// <summary>
/// 命令批次内的单命令执行记录（集中配置于 TConfig，消除各模块本地重复副本）。
/// 语义来源：原 BackEndDriven.Models.CommandLineResult（收敛，RedundancyElimination）。
/// </summary>
public class CommandLineResult
{
    public int LineNumber { get; set; }

    public string? CommandText { get; set; }

    public bool Success { get; set; }

    public string? Message { get; set; }

    public TimeSpan? Duration { get; set; }

    /// <summary>
    /// 失败分型（结构化）：<c>assertion</c>（用例判据不达标）/ <c>execution</c>（函数或命令执行异常）/
    /// <c>timeout</c>（命令级超时）。成功行与未标注路径为 null —— 不默认成 assertion。
    /// </summary>
    public string? FailureClass { get; set; }

    /// <summary>
    /// 失败信封 id（同一失败在根因行与终裁行共用；由失败产生方写入，读方不得重新派生一套）。
    /// </summary>
    public string? FailureId { get; set; }
}
