using System;
using Operation.DataStoreDriven.Abstractions;
using Operation.DataStoreDriven.Sqlite;
using UniversalWorkflowFramework.StorageFramework.Abstractions;
using UniversalWorkflowFramework.StorageFramework.Configuration;
using UniversalWorkflowFramework.StorageFramework.Core;
using UniversalWorkflowFramework.StorageFramework.Sqlite;
using SqliteConnectionFactory = Operation.DataStoreDriven.Sqlite.SqliteConnectionFactory;

namespace Operation.DataStoreDriven.Core;

/// <summary>
/// 存储内核提供者（Frame 产物端口）：把「持久化选项 → 连接工厂 / 连接串 / 库路径 / 单写会话 / 内核上下文」
/// 收成单一提供者，供上层按端口取用，消除每个消费方各按 <see cref="PersistenceOptions"/> 重建连接。
/// </summary>
public interface IStorageKernelProvider
{
    /// <summary>连接工厂（Sqlite 专用；非 Sqlite 取用即抛）。</summary>
    IDbConnectionFactory ConnectionFactory { get; }

    /// <summary>连接串（Sqlite 专用；非 Sqlite 取用即抛）。</summary>
    string ConnectionString { get; }

    /// <summary>解析出的库文件路径（仅在提供 DatabasePath 且未显式给 ConnectionString 时有值）。</summary>
    string? DatabasePath { get; }

    /// <summary>当前持久化后端是否为 Sqlite。</summary>
    bool IsSqlite { get; }

    /// <summary>库级单写 host（组合根注入实例；实例目录/会话/骨干共用同一写权，禁各自取静态槽）。</summary>
    ISqliteWriteHost WriteHost { get; }

    /// <summary>每次返回一个新的 channel executor（同库同写权；只为会话亲和，不新建连接配置）。</summary>
    IDbCommandExecutor CreateChannelExecutor();

    /// <summary>内核上下文（Sqlite 专用；非 Sqlite 取用即抛）。</summary>
    StorageKernelContext CreateKernel(string? directory = null, ITableSchemaSource? schema = null);
}

/// <summary>
/// 存储内核宿主：只做「一次构造、多处取用」的接线，不持有生命周期释放（连接归单写 host 管），
/// 不复刻连接/单写/内核/会话实现（全部复用 Frame 既有原料）。
/// </summary>
public sealed class StorageKernelHost : IStorageKernelProvider
{
    private readonly PersistenceOptions _options;
    private readonly IDocumentCodec? _codec;
    private readonly ISqliteWriteHost _writeHost;
    private readonly Lazy<SqliteConnectionFactory>? _factory;

    public StorageKernelHost(
        PersistenceOptions options,
        IDocumentCodec? codec = null,
        ISqliteWriteHost? writeHost = null,
        string? basePath = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _codec = codec;
        _writeHost = writeHost ?? ThreadingSqliteWriteHost.Shared;
        IsSqlite = options.Provider == PersistenceProvider.Sqlite;
        if (IsSqlite)
            _factory = new Lazy<SqliteConnectionFactory>(() => SqliteConnectionFactory.FromOptions(options, basePath));
    }

    /// <inheritdoc />
    public IDbConnectionFactory ConnectionFactory => Factory;

    /// <inheritdoc />
    public string ConnectionString => Factory.ConnectionString;

    /// <summary>解析出的库文件路径（仅 Sqlite 且提供 DatabasePath、未显式给 ConnectionString 时有值）；
    /// 与连接工厂同一推导，非 Sqlite 恒为 null（禁「有路径但不是 Sqlite」的矛盾状态）。</summary>
    public string? DatabasePath => IsSqlite ? Factory.DatabasePath : null;

    /// <inheritdoc />
    public bool IsSqlite { get; }

    /// <inheritdoc />
    public ISqliteWriteHost WriteHost => _writeHost;

    /// <inheritdoc />
    public IDbCommandExecutor CreateChannelExecutor()
    {
        _ = Factory;
        return new SqliteChannelSession(_writeHost, Factory);
    }

    /// <inheritdoc />
    public StorageKernelContext CreateKernel(string? directory = null, ITableSchemaSource? schema = null)
        => StorageKernelContextFactory.From(
            CreateChannelExecutor(),
            _options.TablePrefix,
            _codec ?? throw new InvalidOperationException("[StorageKernel] 需注入 IDocumentCodec（USharp codec）。"),
            directory,
            schema);

    private SqliteConnectionFactory Factory => _factory?.Value
        ?? throw new NotSupportedException($"[StorageKernel] 非 Sqlite 后端（{_options.Provider}）不提供连接工厂。");
}
