using System;
using System.Threading;
using System.Threading.Tasks;
using UniversalWorkflowFramework.Relations;

namespace Operation.DataStoreDriven.Graph;

/// <summary>
/// 图存储事务端口实现（K4）：把 provision + edge 包进同一个 LiteDB 事务；body 抛 ⇒ Rollback。
/// <para>唯一事务载体 = <see cref="ReferenceGraphCoordinator"/>（同一 LiteDatabase 句柄 + 同一单写门）；
/// 未装配本端口 ⇒ 聚拢点退回顺序路径并可见化 <c>relation-transaction-unsupported</c>。</para>
/// </summary>
public sealed class GraphRelationTransactionPort : IRelationTransactionPort
{
    private readonly ReferenceGraphCoordinator _coordinator;

    public GraphRelationTransactionPort(ReferenceGraphCoordinator coordinator)
        => _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

    /// <inheritdoc />
    public async Task<RelationTransactionResult> ExecuteAsync(
        Func<CancellationToken, Task> body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);

        try
        {
            await _coordinator.ExecuteInTransactionAsync(body, ct).ConfigureAwait(false);
            return RelationTransactionResult.Committed;
        }
        catch (OperationCanceledException)
        {
            return RelationTransactionResult.RolledBack("relation-transaction-cancelled");
        }
        catch (Exception ex)
        {
            // body 已回滚；返回显式回执，禁把异常当成功/静默吞掉。
            return RelationTransactionResult.RolledBack(
                "relation-transaction-rolled-back:" + ex.GetType().Name + ":" + ex.Message);
        }
    }
}
