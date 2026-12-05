using System;
using System.Threading;
using System.Threading.Tasks;

namespace UniversalWorkflowFramework.Relations;

/// <summary>关系写事务结果（三态；<see cref="Unsupported"/> = 载体无事务能力，禁当成功）。</summary>
public enum RelationTransactionStatus
{
    /// <summary>已提交。</summary>
    Committed = 0,

    /// <summary>已回滚（body 抛或载体失败）。</summary>
    RolledBack = 1,

    /// <summary>载体不支持事务（显式降级；调用方不得当原子成功）。</summary>
    Unsupported = 2,
}

/// <summary>关系写事务回执。</summary>
public sealed record RelationTransactionResult(RelationTransactionStatus Status, string? Reason = null)
{
    /// <summary>已提交。</summary>
    public static RelationTransactionResult Committed { get; } = new(RelationTransactionStatus.Committed);

    /// <summary>已回滚。</summary>
    public static RelationTransactionResult RolledBack(string reason) => new(RelationTransactionStatus.RolledBack, reason);

    /// <summary>载体不支持事务。</summary>
    public static RelationTransactionResult Unsupported(string reason) => new(RelationTransactionStatus.Unsupported, reason);

    /// <summary>是否已提交。</summary>
    public bool IsCommitted => Status == RelationTransactionStatus.Committed;
}

/// <summary>
/// 关系写事务端口（K4）：把「端点 provision + 边写」包进同一事务，失败整组回滚。
/// <para>实现方 = 图存储层（持有同一连接/事务）；未装配 ⇒ 聚拢点退回顺序路径并可见化
/// <c>relation-transaction-unsupported</c>（禁以顺序调用冒充原子）。</para>
/// </summary>
public interface IRelationTransactionPort
{
    /// <summary>执行事务体；body 抛 ⇒ 回滚（载体支持时）。</summary>
    Task<RelationTransactionResult> ExecuteAsync(Func<CancellationToken, Task> body, CancellationToken ct = default);
}
