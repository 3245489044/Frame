using System.Data.Common;

namespace UniversalWorkflowFramework.StorageFramework.Abstractions;

/// <summary>
/// 写连接观察者端口（依赖倒置）：写连接打开完成（PRAGMA 已设）后通知；实现方在此订阅驱动级变更回调，
/// 并在语句/事务边界接收通知。零第三方依赖——只认 <see cref="DbConnection"/>。
/// </summary>
/// <remarks>写连接唯一打开点 = Operation.DataStoreDriven 的写 host；本端口使适配层无需被下伏层引用。</remarks>
public interface IWriteConnectionObserver
{
    /// <summary>写连接打开完成（PRAGMA 已设）后通知。</summary>
    void OnOpened(string sourceKey, DbConnection connection);

    /// <summary>一条语句执行返回后通知（仍在调用方事务内）。</summary>
    void AfterStatement(string sourceKey, DbConnection connection);

    /// <summary>事务门置位（开始一次显式事务）。</summary>
    void OnTransactionOpened(string sourceKey, DbConnection connection);

    /// <summary>事务门清除（显式提交/回滚之后；旧接口无法区分结果，新实现优先响应 <see cref="OnTransactionCompleted"/>）。</summary>
    void OnTransactionIdle(string sourceKey, DbConnection connection);

    /// <summary>
    /// 事务实际收尾结果。仅当原生 Commit 成功返回时为 <see cref="WriteTransactionResult.Committed"/>；
    /// 回滚、释放或 Commit 失败均为 <see cref="WriteTransactionResult.RolledBack"/>（不得补写提交事实）。
    /// 默认转发旧 Idle 通知，保持既有观察者兼容。
    /// </summary>
    void OnTransactionCompleted(string sourceKey, DbConnection connection, WriteTransactionResult result)
        => OnTransactionIdle(sourceKey, connection);
}

/// <summary>写事务最终结果（提交与回滚必须可区分）。</summary>
public enum WriteTransactionResult
{
    /// <summary>原生事务已成功提交。</summary>
    Committed = 0,

    /// <summary>已回滚、未提交，或提交结果不确定；观察者必须丢弃该事务的内存待写状态。</summary>
    RolledBack = 1,
}
