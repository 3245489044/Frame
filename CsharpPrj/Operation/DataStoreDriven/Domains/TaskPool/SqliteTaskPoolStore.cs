using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Operation.DataStoreDriven.Abstractions;
using Plate.DslMethod.Usharp;
using UniversalWorkflowFramework.StorageFramework.Abstractions;
using Operation.DataStoreDriven.Core;
using UniversalWorkflowFramework.StorageFramework.Core;
using UniversalWorkflowFramework.StorageFramework.Sqlite;
using Share.TaskStatusPool.TaskPool;
using Share.Conversation.Ports;
using UniversalWorkflowFramework.StorageFramework.Delete;

namespace Operation.DataStoreDriven.Sqlite;

/// <summary>
/// Sqlite 任务池持久化存储（②状态集合 ur_tasks 单表，实现 <see cref="ITaskPoolPersistence{TItem}"/>）。
/// 任务 = 状态根：TaskKey 作为 NodeKey（ThreadId 命名空间 "taskpool" 随文档持久化）。
/// <para>
/// 表为**纯 USharp 三列** <c>[Id]/[NodeKey]/[Doc]</c>；真源 <c>[Doc]</c> =
/// <c>[Record] task:&lt;TaskKey&gt;: table=Tasks | key=&lt;TaskKey&gt;</c> 实例规范文本（经 <see cref="IDocumentCodec"/>，注入 USharp codec ⇒ USharp）。
/// ThreadId/Status/__createdAt/__updatedAt 为记录字段（与 TItem 字段扁平同层）；过滤/排序/分页/CAS 经
/// <c>usharp_get([Doc],'$.&lt;field&gt;')</c> 表达式索引在 SQL 侧下推（集中式转换层，施工单 §1.6）——非内存全表解码。
/// </para>
/// </summary>
public sealed class SqliteTaskPoolStore<TItem> : KvJsonStoreBase, ITaskPoolPersistence<TItem>
    where TItem : ITaskPoolItem
{
    /// <summary>任务池状态根的固定 ThreadId 命名空间（随文档持久化；NodeKey=TaskKey 全局唯一）。</summary>
    public const string PoolThreadId = "taskpool";

    private const string TableId = "Tasks";
    private const string FieldThreadId = "ThreadId";
    private const string FieldStatus = "Status";
    private const string FieldCreatedAt = "__createdAt";
    private const string FieldUpdatedAt = "__updatedAt";
    /// <summary>真实版本轴（K3/K6）：每次成功写 +1；缺失（旧行）⇒ 0 = revision-unsupported（禁 mtime 冒充）。</summary>
    private const string FieldRev = "__rev";
    private const string RevPath = "$.__rev";

    private const string ColThreadId = "[ThreadId]";
    private const string ColStatus = "[Status]";
    private const string ColPriority = "[Priority]";

    private readonly IDocumentCodec _codec;

    /// <summary>注入命令执行器 + 表前缀。编解码缺省 = JSON；注入 USharp codec ⇒ 文档 USharp 化。
    /// <paramref name="jsonOptions"/> 保留以兼容旧装配签名（记录实例路径不再经 System.Text.Json）。</summary>
    public SqliteTaskPoolStore(IDbCommandExecutor executor, string tablePrefix, JsonSerializerOptions? jsonOptions = null, IDocumentCodec? codec = null)
        : base(executor, tablePrefix, TableNames.Tasks)
    {
        _codec = codec ?? throw new ArgumentNullException(nameof(codec), "ur_tasks 记录型存储须注入 IDocumentCodec（USharp codec）。");
    }

    public string TableName => Table;

    /// <summary>幂等建表：**纯三列** <c>[Id]/[NodeKey]/[Doc]</c>（与 ur_nodes 同构）。
    /// 旧结构（四列 <c>[IndexJson]</c> / 旧 <c>[Json]</c> / 更老多列）按无视删除口径丢弃重建；
    /// 过滤/排序键经 <c>usharp_get</c> 表达式索引在 SQL 侧下推。</summary>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        KvUsharpTable.EnsureConverged(Executor, Table, TableConvergencePolicy.ResetDropData);
        KvUsharpTable.EnsureCreated(Executor, Table, KvUsharpTable.TaskTableColumns);
        // 增量迁移：已有三列表补显式列，迁移完成后替换旧 usharp_get 表达式索引为普通列索引。
        KvUsharpTable.EnsureColumn(Executor, Table, "ThreadId", "[ThreadId] TEXT");
        KvUsharpTable.EnsureColumn(Executor, Table, "Status", "[Status] TEXT");
        KvUsharpTable.EnsureColumn(Executor, Table, "Priority", "[Priority] INTEGER");
        Exec("UPDATE [" + Table + "] SET " +
             "[ThreadId]=COALESCE(NULLIF([ThreadId],''), usharp_get([Doc],'$.ThreadId'), ''), " +
             "[Status]=COALESCE([Status], usharp_get([Doc],'$.Status'), ''), " +
             "[Priority]=COALESCE([Priority], CAST(COALESCE(usharp_get([Doc],'$.Priority'),'0') AS INTEGER)) " +
             "WHERE [ThreadId] IS NULL OR [Status] IS NULL OR [Priority] IS NULL;");
        KvUsharpTable.ReplaceIndex(Executor, Table, "idx_tasks_status", ColStatus);
        KvUsharpTable.ReplaceIndex(Executor, Table, "idx_tasks_priority", ColPriority);
        KvUsharpTable.ReplaceIndex(Executor, Table, "idx_tasks_threadid", ColThreadId);
        return Task.CompletedTask;
    }

    private void Exec(string sql) => Executor.ExecuteNonQuery(sql);

    public Task<long> EnqueueAsync(TItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ct.ThrowIfCancellationRequested();
        AssertStateConsistent(item);
        var now = PersistenceHelper.NowIso();
        // 读改写：保留既有 __createdAt（首次写入取 now）；Status 快照驱动取载荷内值，否则状态机初始 NotStarted。
        var existing = ReadEnvelope(item.TaskKey);
        var createdAt = string.IsNullOrWhiteSpace(existing.CreatedAt) ? now : existing.CreatedAt!;
        var status = item is IStatusAwareTaskPoolItem sa ? sa.Status.ToString() : TaskExecutionStatus.NotStarted.ToString();
        var rev = existing.Revision > 0 ? existing.Revision + 1 : 1;
        var text = _codec.SerializeRecord(RecordId(item.TaskKey), TableId, item.TaskKey, item, Envelope(status, createdAt, now, rev));
        var priority = PriorityOf(text);
        var id = InsertReturningId(
            $"INSERT INTO [{Table}] ({KvUsharpTable.ColNodeKey},{KvUsharpTable.ColDoc},{ColThreadId},{ColStatus},{ColPriority}) " +
            "VALUES (@k,@d,@t,@s,@p) ON CONFLICT([NodeKey]) DO UPDATE SET " +
            $"{KvUsharpTable.ColDoc}=excluded.{KvUsharpTable.ColDoc},{ColThreadId}=excluded.{ColThreadId},{ColStatus}=excluded.{ColStatus},{ColPriority}=excluded.{ColPriority}",
            Params(("k", item.TaskKey), ("d", text), ("t", PoolThreadId), ("s", status), ("p", priority)));
        // 仅诊断：写后同源复读（区分 H1 跨连接隔离 / H2 NodeKey 未落；判定后删除，不改语义）。
        var after = ReadEnvelope(item.TaskKey);
        System.Diagnostics.Debug.WriteLine(
            $"[taskpool.enqueue.afterwrite] key={item.TaskKey} id={id} readable={after.Status is not null} rev={after.Revision}");
        return Task.FromResult(id);
    }

    public Task<IReadOnlyList<TItem>> ListAsync(TaskExecutionStatus status, int limit = 100, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // 过滤/排序/分页走显式列普通索引（外部 SQLite 工具无需 usharp_get 即可读 schema）。
        var bound = limit > 0 ? $" LIMIT {limit}" : string.Empty;
        var rows = Query(
            $"SELECT {KvUsharpTable.ColDoc} FROM [{Table}] WHERE {ColThreadId}=@t AND {ColStatus}=@s " +
            $"ORDER BY {ColPriority} DESC{bound}",
            Params(("t", PoolThreadId), ("s", status.ToString())));
        var list = new List<TItem>(rows.Count);
        foreach (var row in rows)
        {
            if (TryReadItem(SqliteRows.Str(row, "Doc"), out var item)) list.Add(item!);
        }
        return Task.FromResult<IReadOnlyList<TItem>>(list);
    }

    public Task<TItem?> GetAsync(string taskKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var rows = Query(
            $"SELECT {KvUsharpTable.ColDoc} FROM [{Table}] WHERE {KvUsharpTable.ColNodeKey}=@k AND {ColThreadId}=@t LIMIT 1",
            Params(("k", taskKey), ("t", PoolThreadId)));
        return Task.FromResult(rows.Count > 0 && TryReadItem(SqliteRows.Str(rows[0], "Doc"), out var item) ? item : default);
    }

    public Task<bool> UpdateStatusAsync(string taskKey, TaskExecutionStatus from, TaskExecutionStatus to, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // 读改写真源 [Doc]；CAS 原子性由显式列 WHERE [Status]=@from 守卫（普通索引可命中）。
        var text = ReadDocText(taskKey);
        if (text is null) return Task.FromResult(false);
        if (!_codec.TryDeserializeRecord<TItem>(text, out var item) || item is null) return Task.FromResult(false);
        if (!_codec.TryDeserializeRecord(text, out _, out _, out _, out var body)) return Task.FromResult(false);
        // 状态单源：body 镜像与 envelope 同值后才允许落盘（分叉 ⇒ fail-fast，不写坏快照）。
        if (item is IStatusAwareTaskPoolItem statusItem) statusItem.Status = to;
        AssertStateConsistent(item);
        var createdAt = Str(body, FieldCreatedAt) ?? PersistenceHelper.NowIso();
        var rev = ParseRev(Str(body, FieldRev)) + 1;
        var updated = _codec.SerializeRecord(RecordId(taskKey), TableId, taskKey, item, Envelope(to.ToString(), createdAt, PersistenceHelper.NowIso(), rev));
        var affected = ExecuteNonQuery(
            $"UPDATE [{Table}] SET {KvUsharpTable.ColDoc}=@d,{ColStatus}=@s " +
            $"WHERE {KvUsharpTable.ColNodeKey}=@k AND {ColThreadId}=@t AND {ColStatus}=@from",
            Params(("d", updated), ("s", to.ToString()), ("k", taskKey), ("t", PoolThreadId), ("from", from.ToString())));
        return Task.FromResult(affected > 0);
    }

    /// <summary>更新载荷（含运行时快照字段）+ 刷新 __updatedAt；ThreadId/Status/Priority/MaxRetries 随 TItem 序列化同步。
    /// 非快照驱动条目（无 Status 属性）的 Status 保留既有值（文档内单源）；__createdAt 保留。</summary>
    public Task UpdatePayloadAsync(string taskKey, TItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ct.ThrowIfCancellationRequested();
        AssertStateConsistent(item);
        var existing = ReadEnvelope(taskKey);
        // 状态单写（C3-6：禁载荷驱动 envelope）：envelope 是持久化权威，载荷 item.Status **不得**改写状态列；
        // 状态迁移唯一入口 = UpdateStatusAsync（CAS）。轮内快照的 item.Status 常为初始 NotStarted，
        // 若信载荷会把已迁移的 Running/Paused/... 覆盖回 NotStarted（任务被重复执行）。
        var status = existing.Status ?? TaskExecutionStatus.NotStarted.ToString();
        // 状态单源：body 镜像回到最终 envelope 值（唯一保留的「写」，防「envelope 新 / body 旧」的分叉落盘）。
        if (item is IStatusAwareTaskPoolItem statusItem
            && Enum.TryParse<TaskExecutionStatus>(status, ignoreCase: false, out var parsed))
        {
            statusItem.Status = parsed;
        }
        var createdAt = existing.CreatedAt ?? PersistenceHelper.NowIso();
        var rev = existing.Revision > 0 ? existing.Revision + 1 : 1;
        var text = _codec.SerializeRecord(RecordId(taskKey), TableId, taskKey, item, Envelope(status, createdAt, PersistenceHelper.NowIso(), rev));
        ExecuteNonQuery(
            $"UPDATE [{Table}] SET {KvUsharpTable.ColDoc}=@d,{ColStatus}=@s,{ColPriority}=@p " +
            $"WHERE {KvUsharpTable.ColNodeKey}=@k AND {ColThreadId}=@t",
            Params(("d", text), ("s", status), ("p", PriorityOf(text)), ("k", taskKey), ("t", PoolThreadId)));
        return Task.CompletedTask;
    }

    /// <summary>删除一条任务（持久化清理）：DELETE 该 ur_tasks 状态根行。返回是否命中删除（不存在返回 false）。</summary>
    public Task<bool> DeleteAsync(string taskKey, CancellationToken ct = default)
        => DeleteWithEffectAsync(taskKey, ct).ContinueWith(t => t.Result.Found, ct,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <summary>删除效果（唯一完成证据来源）：0 行删除 ⇒ NotFound。</summary>
    public Task<DeleteEffect> DeleteWithEffectAsync(string taskKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var affected = ExecuteNonQuery(
            $"DELETE FROM [{Table}] WHERE {KvUsharpTable.ColNodeKey}=@k AND {ColThreadId}=@t",
            Params(("k", taskKey), ("t", PoolThreadId)));
        return Task.FromResult(affected > 0 ? DeleteEffect.Applied(revision: 0, affected) : DeleteEffect.NotFound);
    }

    /// <summary>
    /// 存在性 + 真实版本探针（K3）：读 <c>[Doc]</c> 的 <c>__rev</c>。
    /// <para>旧行缺 <c>__rev</c> ⇒ Revision=0（显式 revision-unsupported），禁用 mtime / 重查冒充版本。</para>
    /// </summary>
    public Task<TaskProbe> ProbeAsync(string taskKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(taskKey)) return Task.FromResult(TaskProbe.Absent("task-key-empty"));

        var text = ReadDocText(taskKey);
        if (text is null) return Task.FromResult(TaskProbe.Absent("ur_tasks"));

        var revision = ParseRev(UsharpGet.Extract(text, RevPath));
        // 旧行缺 __rev ⇒ 版本轴不可判定（显式 revision-unsupported），禁以 0 冒充对账通过。
        return Task.FromResult(revision > 0
            ? TaskProbe.Present(revision)
            : new TaskProbe(true, 0, false, "revision-unsupported"));
    }

    /// <summary>分页读取任务（浏览/导出用）：返回一页 <typeparamref name="TItem"/> 与总数。status 非空时按状态过滤；排序/过滤/分页 SQL 侧下推。</summary>
    public Task<PagedTaskPool<TItem>> GetPageAsync(int offset, int pageSize, TaskExecutionStatus? status = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (where, ps) = BuildPoolWhere(status);
        var total = Scalar($"SELECT COUNT(*) FROM [{Table}] WHERE {where}", ps);
        ps["@lim"] = Math.Max(0, pageSize);
        ps["@off"] = Math.Max(0, offset);
        var rows = Query(
            $"SELECT {KvUsharpTable.ColDoc} FROM [{Table}] WHERE {where} " +
            $"ORDER BY {ColPriority} DESC, {KvUsharpTable.ColId} ASC LIMIT @lim OFFSET @off",
            ps);
        var items = new List<TItem>(rows.Count);
        foreach (var row in rows)
        {
            if (TryReadItem(SqliteRows.Str(row, "Doc"), out var item)) items.Add(item!);
        }
        return Task.FromResult(new PagedTaskPool<TItem>(items, total is null ? 0 : Convert.ToInt32(total, System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>分页读取原始行视图（浏览 UI / md 渲染用）：含 Id/CreatedAt/UpdatedAt 与原始文档，展示全字段。
    /// Priority/MaxRetries/Status/CreatedAt/UpdatedAt 经 usharp_get 从 [Doc] 派生（无镜像列）。总数经 COUNT 查询。</summary>
    public Task<PagedTaskPool<TaskPoolRowView>> GetPageRowsAsync(int offset, int pageSize, TaskExecutionStatus? status = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (where, ps) = BuildPoolWhere(status);
        var select =
            $"SELECT {KvUsharpTable.ColId},{KvUsharpTable.ColNodeKey},{KvUsharpTable.ColDoc}, " +
            $"{ColPriority} AS [Priority], {Extract(UsharpRecordPaths.MaxRetries)} AS [MaxRetries], " +
            $"{ColStatus} AS [Status], {Extract(UsharpRecordPaths.EnvelopeCreatedAt)} AS [CreatedAt], " +
            $"{Extract(UsharpRecordPaths.EnvelopeUpdatedAt)} AS [UpdatedAt] FROM [{Table}]";
        var total = Scalar($"SELECT COUNT(*) FROM [{Table}] WHERE {where}", ps);
        ps["@lim"] = Math.Max(0, pageSize);
        ps["@off"] = Math.Max(0, offset);
        var rows = Query($"{select} WHERE {where} ORDER BY {KvUsharpTable.ColId} ASC LIMIT @lim OFFSET @off", ps);
        var views = new List<TaskPoolRowView>(rows.Count);
        foreach (var row in rows)
        {
            views.Add(new TaskPoolRowView(
                SqliteRows.Long(row, "Id"),
                SqliteRows.Str(row, "NodeKey"),
                (int)SqliteRows.Long(row, "Priority", 0),
                (int)SqliteRows.Long(row, "MaxRetries", 0),
                SqliteRows.Nullable(row, "Status") ?? string.Empty,
                SqliteRows.Nullable(row, "Doc"),
                SqliteRows.Nullable(row, "CreatedAt"),
                SqliteRows.Nullable(row, "UpdatedAt")));
        }
        return Task.FromResult(new PagedTaskPool<TaskPoolRowView>(views, total is null ? 0 : Convert.ToInt32(total, System.Globalization.CultureInfo.InvariantCulture)));
    }

    // ---- 内部：记录实例读写 + usharp_get 下推 ----

    /// <summary>轻量键枚举（清理/诊断）：只读 NodeKey 列，不反序列化任务载荷。</summary>
    public Task<IReadOnlyList<string>> ListKeysAsync(int limit, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (where, ps) = BuildPoolWhere(status: null);
        ps["@lim"] = Math.Clamp(limit <= 0 ? 500 : limit, 1, 5000);
        var rows = Query(
            $"SELECT {KvUsharpTable.ColNodeKey} FROM [{Table}] WHERE {where} ORDER BY {KvUsharpTable.ColId} LIMIT @lim",
            ps);
        var keys = rows
            .Select(r => SqliteRows.Str(r, KvUsharpTable.NodeKeyName))
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .ToList();
        return Task.FromResult<IReadOnlyList<string>>(keys);
    }

    /// <summary>记录 ID（<c>task:&lt;TaskKey&gt;</c>）。</summary>
    private static string RecordId(string taskKey) => RecordEnvelope.RecordId("task", taskKey);

    /// <summary>记录头字段（与 TItem 字段扁平同层，供 usharp_get 过滤/排序）。</summary>
    private static IReadOnlyList<KeyValuePair<string, UsharpValue>> Envelope(string status, string createdAt, string updatedAt, long revision) => new[]
    {
        new KeyValuePair<string, UsharpValue>(FieldThreadId, UsharpScalar.Str(PoolThreadId)),
        new KeyValuePair<string, UsharpValue>(FieldStatus, UsharpScalar.Str(status)),
        new KeyValuePair<string, UsharpValue>(FieldCreatedAt, UsharpScalar.Str(createdAt)),
        new KeyValuePair<string, UsharpValue>(FieldUpdatedAt, UsharpScalar.Str(updatedAt)),
        new KeyValuePair<string, UsharpValue>(FieldRev, new UsharpScalar(UsharpScalarKind.Int, revision.ToString(System.Globalization.CultureInfo.InvariantCulture))),
    };

    /// <summary>usharp_get 表达式（与表达式索引逐字一致）。</summary>
    private static string Extract(string path) => KvUsharpTable.UsharpExtract(path);

    private static int PriorityOf(string docText)
        => int.TryParse(UsharpGet.Extract(docText, UsharpRecordPaths.Priority), out var p) ? p : 0;

    /// <summary>任务池行过滤的公共 WHERE（固定 ThreadId 命名空间 + 可选 Status）与参数字典。</summary>
    private (string Where, Dictionary<string, object> Ps) BuildPoolWhere(TaskExecutionStatus? status)
    {
        var where = $"{ColThreadId}=@t";
        var ps = Params(("t", PoolThreadId));
        if (status is not null) { where = $"{where} AND {ColStatus}=@s"; ps["@s"] = status.Value.ToString(); }
        return (where, ps);
    }

    /// <summary>
    /// 读侧判据与写侧同键：删除/探针/信封读取只认本池命名空间（ThreadId=taskpool），
    /// 与 <see cref="DeleteAsync"/> 的 WHERE 谓词一致。
    /// <para>
    /// 只按 NodeKey 读会与删除面分叉：同键异 ThreadId 的行删不掉却被探针读到 ⇒
    /// 删除恒判 <c>revision-unsupported</c>（`DeleteFabric` 的完成判据永不成立）。
    /// </para>
    /// </summary>
    private string? ReadDocText(string taskKey)
    {
        var rows = Query(
            $"SELECT {KvUsharpTable.ColDoc} FROM [{Table}] WHERE {KvUsharpTable.ColNodeKey}=@k AND {ColThreadId}=@t LIMIT 1",
            Params(("k", taskKey), ("t", PoolThreadId)));
        return rows.Count == 0 ? null : SqliteRows.Nullable(rows[0], "Doc");
    }

    private bool TryReadItem(string doc, out TItem? item)
    {
        item = default;
        if (string.IsNullOrWhiteSpace(doc))
        {
            // 坏行可见化：空白文档不再静默跳过（计数 + 原因 + 订阅出口）。
            TaskPoolReadDiagnostics.Report("doc-empty");
            return false;
        }

        if (!_codec.TryDeserializeRecord<TItem>(doc, out item) || item is null)
        {
            TaskPoolReadDiagnostics.Report("doc-unreadable");
            return false;
        }
        // envelope Status 为持久化权威：旧行的 body 分叉（嵌套/平铺镜像）在读取末尾一次性纠正。
        var envelopeStatus = UsharpGet.Extract(doc, UsharpRecordPaths.Status);
        if (item is IStatusAwareTaskPoolItem statusItem
            && !string.IsNullOrWhiteSpace(envelopeStatus)
            && Enum.TryParse<TaskExecutionStatus>(envelopeStatus, ignoreCase: false, out var parsed))
        {
            statusItem.Status = parsed;
        }
        // 行版本与写侧同一值域：读到的 __rev 直接回填（缺 __rev ⇒ 0 = revision-unsupported）。
        if (item is IRevisionedTaskPoolItem revisioned)
        {
            revisioned.Revision = ParseRev(UsharpGet.Extract(doc, RevPath));
        }
        return true;
    }

    /// <summary>写前状态一致性守卫（B3a）：内存镜像分叉 ⇒ fail-fast（不落盘坏快照）。</summary>
    private static void AssertStateConsistent(TItem item)
    {
        if (item is ITaskStateConsistency consistency && consistency.TryGetStateDivergence(out var detail))
            throw new InvalidOperationException(detail);
    }

    private (string? Status, string? CreatedAt, long Revision) ReadEnvelope(string taskKey)
    {
        var text = ReadDocText(taskKey);
        if (text is null || !_codec.TryDeserializeRecord(text, out _, out _, out _, out var body)) return (null, null, 0);
        return (Str(body, FieldStatus), Str(body, FieldCreatedAt), ParseRev(Str(body, FieldRev)));
    }

    /// <summary>版本文本 → 数值（缺失/非法 ⇒ 0 = revision-unsupported；禁猜值）。</summary>
    private static long ParseRev(string? text)
        => long.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : 0;

    private static string? Str(UsharpRecord body, string name)
        => KvPayloadReader.ReadScalarText(body, name);
}
