namespace Share.Frameworks.Operations;

/// <summary>
/// 子层可消费的窄操作作用域（B0.6 接缝）：只暴露「令牌 / 剩余 / 报阶段 / 报进度 / 报外部证据 / 报已执行」，
/// 不含 Host 装配权与预算写权 —— 领域层只拿本接口，避免再各自建钟或各记一本账。
/// <para>实现 = <see cref="OperationLease"/>；测试可注入假实现（判据载体 = 接口成员，不是执行者叙述）。</para>
/// </summary>
public interface IOperationScope
{
    /// <summary>操作标识（账本主键）。</summary>
    string OperationId { get; }

    /// <summary>操作种类（开放键）。</summary>
    OperationKind Kind { get; }

    /// <summary>作用域键（会话/脚本等归属）。</summary>
    string ScopeKey { get; }

    /// <summary>唯一取消令牌（由预算派生；子层不得再 CancelAfter）。</summary>
    CancellationToken Token { get; }

    /// <summary>剩余预算；无 deadline 时为 <see cref="Timeout.InfiniteTimeSpan"/>。</summary>
    TimeSpan Remaining { get; }

    /// <summary>是否存在 deadline。</summary>
    bool HasDeadline { get; }

    /// <summary>推进阶段（同时推进心跳与账本）。</summary>
    void ReportStage(string stage, string? detail = null);

    /// <summary>推进只增计数（负增量被忽略）。</summary>
    void ReportProgress(string key, long delta);

    /// <summary>跨进程证据（daemon 工具 / 脚本阶段 / 构建阶段）。</summary>
    void NoteExternal(string channel, string detail);

    /// <summary>已执行回执（只允许在确有执行产物后调用）。</summary>
    void ReportExecuted(string capability);
}
