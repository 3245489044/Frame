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

    /// <summary>事务门清除（显式提交/回滚之后）。</summary>
    void OnTransactionIdle(string sourceKey, DbConnection connection);
}
