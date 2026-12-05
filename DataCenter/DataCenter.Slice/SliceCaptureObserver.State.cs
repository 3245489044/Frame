using System.Data.SQLite;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>捕获适配（单源运行态）：按库一个实例（写 worker 串行）。</summary>
public sealed partial class SliceCaptureObserver
{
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

        public readonly List<(string Table, long RowId)> Pending = new();

        /// <summary>行号 → 键（仅用于删除时恢复键；驱动不提供旧值）。</summary>
        public readonly Dictionary<(string Table, long RowId), string> RowKeys = new();

        /// <summary>已诊断过的未知表（每表一次；禁逐行刷屏）。</summary>
        public readonly HashSet<string> UnknownTables = new(StringComparer.Ordinal);

        /// <summary>已诊断过的未登记提交面（每表一次）。</summary>
        public readonly HashSet<string> UnregisteredTables = new(StringComparer.Ordinal);

        public bool TxOpen;

        public string? TxCommitId;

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

        public long LastMasterScanTicks;
    }
}
