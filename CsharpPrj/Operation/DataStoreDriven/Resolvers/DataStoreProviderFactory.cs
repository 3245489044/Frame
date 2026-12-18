using System;
using Operation.DataStoreDriven.Abstractions;
using UniversalWorkflowFramework.StorageFramework.Abstractions;
using Operation.DataStoreDriven.Configuration;
using UniversalWorkflowFramework.StorageFramework.Configuration;
using Operation.DataStoreDriven.Core;
using UniversalWorkflowFramework.StorageFramework.Core;
using Operation.DataStoreDriven.ReferenceSchema;
using Operation.DataStoreDriven.Sqlite;
using UniversalWorkflowFramework.StorageFramework.Sqlite;
using SqliteConnectionFactory = Operation.DataStoreDriven.Sqlite.SqliteConnectionFactory;
using UniversalWorkflowFramework.Core.Interfaces;

namespace Operation.DataStoreDriven.Resolvers;

/// <summary>
/// 配置驱动动态解析（组合根）：按 <see cref="PersistenceProvider"/> 解析具体 <see cref="IDataStore"/>。
/// 单一写入口：可传入组合根已注入的 <see cref="IPersistenceStore"/> 骨干（<paramref name="sharedBackbone"/>）复用，
/// 避免双骨干/双真相；缺省自建骨干。
/// 数据驱动层（三区 + 持久化端口）门面：统一经 <see cref="FacadeDataStore"/> 装配。
/// Sqlite 注入持久化三区（<see cref="NodeZoneStore"/>，经节点库落为 NodeType 判别节点）与配置
/// （<see cref="Core.NodeConfigStore"/>）；①基础节点库为 SQLite ur_nodes（<see cref="SqliteNodeStore"/>，键名+JSON+入库时间，与骨干同库同连接）。
/// LiteDB/Local/Graph 复用骨干 + 内存三区占位（<see cref="InMemoryZoneStore"/>，重启即失，仅接线/原型；持久化三区待各后端实现）。
/// 切换后端 = 改 <c>Persistence.Provider</c> 配置，零代码改动。
/// </summary>
public static class DataStoreProviderFactory
{
    /// <summary>从配置对象直接构造 <see cref="IDataStore"/>（供 Agent 编排器 / 测试组合根使用）。
    /// 注入 <paramref name="grounding"/>（引用守卫）时，Sqlite 路径先建 <see cref="WriteGuardPort"/>，
    /// 再以其为底层构造 Zone/Config/Checkpoint/nodes——守卫覆盖整库写面（结构保证，非"Zone 恰不需镜像"的巧合）。
    /// <paramref name="nodeStoreDecorator"/> 是可选的分级守卫插入点：由装配方注入
    /// <c>Func&lt;INodeStore, INodeStore&gt;</c> 装饰器，套在写透守卫之外，使 Zone/Config/Checkpoint/nodes
    /// 共用的唯一 <see cref="INodeStore"/> 写入口（<c>PutAsync</c>）均经过该装饰器。
    /// 未注入（<c>null</c>）⇒ 原装配逐位不变；本层不引用任何分级类型。</summary>
    public static IDataStore Create(
        PersistenceOptions options,
        IPersistenceStore? sharedBackbone = null,
        IUniversalReferenceManager? referenceManager = null,
        ICheckpointStore? placeholderCheckpoints = null,
        ISnapshotStore? placeholderSnapshots = null,
        IReferenceTypeRegistry? referenceTypeRegistry = null,
        IGraphGrounding? grounding = null,
        IDocumentCodec? codec = null,
        ITableSchemaSource? schemaSource = null,
        Func<INodeStore, INodeStore>? nodeStoreDecorator = null,
        IDbConnectionFactory? sqliteConnectionFactory = null,
        IDbCommandExecutor? channelExecutor = null,
        ISqliteWriteHost? writeHost = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Provider switch
        {
            PersistenceProvider.Sqlite => BuildSqliteDataStore(options, sharedBackbone, grounding, codec, schemaSource, nodeStoreDecorator, sqliteConnectionFactory, channelExecutor, writeHost),
            PersistenceProvider.LiteDB or PersistenceProvider.Local or PersistenceProvider.Graph
                => BuildFacade(options, sharedBackbone, referenceManager, placeholderCheckpoints, placeholderSnapshots, referenceTypeRegistry),
            _ => throw new NotSupportedException($"未注册的持久化后端: {options.Provider}"),
        };
    }

    private static IDataStore BuildFacade(
        PersistenceOptions options,
        IPersistenceStore? sharedBackbone,
        IUniversalReferenceManager? referenceManager,
        ICheckpointStore? placeholderCheckpoints,
        ISnapshotStore? placeholderSnapshots,
        IReferenceTypeRegistry? referenceTypeRegistry)
    {
        var backbone = sharedBackbone
            ?? PersistenceProviderFactory.Create(options, referenceManager, placeholderCheckpoints, placeholderSnapshots, referenceTypeRegistry);
        // 三区内存占位：非 Sqlite 后端的数据驱动三区暂不持久化（重启即失），待各后端实现持久化三区。
        return new FacadeDataStore(backbone, new InMemoryZoneStore(), new SnapshotPersistencePort(backbone.Snapshots),
            disposeBackbone: sharedBackbone is null);
    }

    private static IDataStore BuildSqliteDataStore(PersistenceOptions options, IPersistenceStore? sharedBackbone, IGraphGrounding? grounding, IDocumentCodec? codec, ITableSchemaSource? schemaSource, Func<INodeStore, INodeStore>? nodeStoreDecorator = null, IDbConnectionFactory? sqliteConnectionFactory = null, IDbCommandExecutor? channelExecutor = null, ISqliteWriteHost? writeHost = null)
    {
        // 连接工厂优先取组合根持有的实例（同库同一写权来源）；未注入 ⇒ 自建（测试/独立入口）。
        var factory = sqliteConnectionFactory ?? SqliteConnectionFactory.FromOptions(options);
        var backbone = sharedBackbone ?? new SqlitePersistenceStore(factory, options, codec, schemaSource);
        // 三库收敛：①基础节点库为 SQLite ur_nodes（与 Sqlite 骨干同库同连接），极简「键名 + 一个 JSON + 入库时间」，
        //   config/keymapping/checkpoint/input/output/event 均经节点库承载（NodeType 判别），不再单独建 SQL ur_config 等表；
        //   任务（ur_tasks）落同一 SQL 库文件；引用关系真源为 LiteDB 图库（ReferenceGraphCoordinator，组合根独立装配）。
        // 节点库经 AmbientTransactionAwareCommandExecutor 纳入骨干 SQLite 环境事务，与 ur_tasks 单库原子（跨介质隐患消除）。
        var prefix = PersistenceHelper.ResolveTablePrefix(options.TablePrefix);
        // 架构 I2（每库单写通道）：agent 数据驱动基础节点库（ur_nodes，Sqlite 路径即 agent.db）写经 SqliteChannelSession
        // 走 SqliteWriteChannel 单写连接，与 ur_tasks(TaskPoolHosting)/SqliteTransaction(持久化事务) 共用同一 agent.db 写权，
        // 消除 ur_nodes 经 DataUniversal 新连接与节点持久化事务互撞（运行期写锁长持根因）。
        // 单写会话来源：组合根经 IStorageKernelProvider.CreateChannelExecutor() 注入（与本库同一写权）；
        // 未注入（测试 / 独立入口）⇒ 仍以同一 factory 自建，行为逐位不变。
        var executor = channelExecutor ?? new SqliteChannelSession(writeHost ?? ThreadingSqliteWriteHost.Shared, factory);
        var nodes = new SqliteNodeStore(executor, prefix + TableNames.Nodes, codec, schemaSource);
        // 装配顺序修正（消除"绕组装漂移"）：注入引用守卫时，先建写透守卫，再以守卫为底层构造
        // Zone/Config/Checkpoint/nodes——守卫覆盖整库写面（R2 结构保证），判别类型镜像与否由守卫白名单裁决。
        INodeStore bottom = grounding is null ? nodes : new WriteGuardPort(nodes, grounding);
        // 分级守卫插入点（可选）：装饰器最外层，先裁决再落盘；由装配方注入，本层只认识 Func<INodeStore, INodeStore>。
        // 未注入 ⇒ bottom 原样，写入路径与改前逐位一致。
        if (nodeStoreDecorator is not null) bottom = nodeStoreDecorator(bottom);
        return new FacadeDataStore(
            backbone,
            new NodeZoneStore(bottom),
            new SnapshotPersistencePort(backbone.Snapshots),
            config: new NodeConfigStore(bottom),
            disposeBackbone: sharedBackbone is null,
            nodes: bottom,
            // 快照图：.SnapshotGraph 无运行时消费方，缺省回落 InMemorySnapshotGraphStore。
            checkpoints: new NodeCheckpointStore(bottom));
    }
}

