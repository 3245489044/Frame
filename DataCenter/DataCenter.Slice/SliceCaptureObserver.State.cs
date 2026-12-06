using System.Data.SQLite;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>捕获适配（单源运行态）：按库一个实例（写 worker 串行）。</summary>
public sealed partial class SliceCaptureObserver
{
    /// <summary>批内待落账行：表 + 行号 + 驱动操作类型（历史由驱动事实表达，禁由最终行状态反推）。</summary>
    private readonly record struct PendingRow(string Table, long RowId, ChangeOp Op);

    private sealed class SourceState
    {
        public SourceState(string key, SQLiteConnection connection)
        {
            Key = key;
            Connection = connection;
            Store = new SqlSliceStore(connection);
            Appender = new SliceAppender(Store, key);
        }

        public string Key { get; }

        public SQLiteConnection Connection { get; }

        public SqlSliceStore Store { get; }

        public SliceAppender Appender { get; }

        public SQLiteUpdateEventHandler? Handler { get; set; }

        /// <summary>待落账行（仅写 worker 线程访问；用 Sync 保护）。</summary>
        public readonly object Sync = new();

        public readonly List<PendingRow> Pending = new();

        /// <summary>行号 → 键（仅用于删除时恢复键；驱动不提供旧值）。</summary>
        public readonly Dictionary<(string Table, long RowId), string> RowKeys = new();

        /// <summary>事务开始前的行键快照；回滚时恢复，防止已回滚插入的 rowid/key 污染后续删除。</summary>
        public Dictionary<(string Table, long RowId), string>? TxRowKeysBefore;

        /// <summary>已诊断过的未知表（每表一次；禁逐行刷屏）。</summary>
        public readonly HashSet<string> UnknownTables = new(StringComparer.Ordinal);

        /// <summary>已诊断过的未登记提交面（每表一次）。</summary>
        public readonly HashSet<string> UnregisteredTables = new(StringComparer.Ordinal);

        /// <summary>待登记覆盖缺口（表 → cause；每表去重，Flush 时落 slice_coverage_gap，禁在回调内写库）。</summary>
        public readonly Dictionary<string, string> UnregisteredPending = new(StringComparer.Ordinal);

        /// <summary>单表采集策略缓存（每表只求值一次；禁回调与 flush 各自求值导致结论漂移）。</summary>
        public readonly Dictionary<string, SliceCaptureMode?> CaptureCache = new(StringComparer.Ordinal);

        public bool TxOpen;

        public string? TxCommitId;

        /// <summary>本事务分配的持久化提交序号；回滚后用于保证号段不复用。</summary>
        public long TxCommitOrdinal;

        public long TxSeqLo;

        public long TxSeqHi;

        public CommitKind TxKind = CommitKind.Normal;

        public string? LastCommitId;

        /// <summary>最近一次尝试的提交号（失败诊断的身份载体；成功不要求等于 <see cref="LastCommitId"/>）。</summary>
        public volatile string? LastAttemptCommitId;

        public int CommitCount;

        /// <summary>连续 flush 失败次数（达上限才放弃草稿并显式记账，禁一次失败即丢弃）。</summary>
        public int FlushFailures;

        public string MasterDigest = string.Empty;

        /// <summary>事务开始前的结构摘要；旧宿主判定为回滚时恢复，避免把回滚前摘要误当当前结构。</summary>
        public string? TxMasterDigestBefore;

        /// <summary>旧宿主无法判定事务结果时停止该源捕获，防止后续写入混入不确定事务。</summary>
        public bool CaptureSuspended;

        public long LastMasterScanTicks;
    }
}
