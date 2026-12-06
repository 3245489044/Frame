using System;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace Share.DataSlice;

/// <summary>
/// 写放大计量（W0 基线）：进程内计数；不解释业务语义、不参与判据。
/// <para>采样点 = 数据网关提交 / 切片追加 / Turn 事件账 / refs；输出由调用方决定（默认不落盘）。</para>
/// </summary>
public static class WriteMeter
{
    private static long _businessWrites;
    private static long _ledgerWrites;
    private static long _journalWrites;
    private static long _sliceChanges;
    private static long _sliceBytes;
    private static long _refWrites;
    private static long _llmCalls;
    private static long _toolCalls;
    private static long _retries;
    private static long _netNoop;

    public static void CountBusiness(int count = 1) => Interlocked.Add(ref _businessWrites, count);

    public static void CountLedger(int count = 1) => Interlocked.Add(ref _ledgerWrites, count);

    public static void CountJournal(int count = 1) => Interlocked.Add(ref _journalWrites, count);

    public static void CountSlice(int changes, long bytes)
    {
        Interlocked.Add(ref _sliceChanges, changes);
        Interlocked.Add(ref _sliceBytes, bytes);
    }

    public static void CountRef(int count = 1) => Interlocked.Add(ref _refWrites, count);

    public static void CountLlm(int count = 1) => Interlocked.Add(ref _llmCalls, count);

    public static void CountTool(int count = 1) => Interlocked.Add(ref _toolCalls, count);

    public static void CountRetry(int count = 1) => Interlocked.Add(ref _retries, count);

    public static void CountNetNoop(int count = 1) => Interlocked.Add(ref _netNoop, count);

    public static WriteMeterSnapshot Snapshot() => new(
        DateTimeOffset.UtcNow,
        Interlocked.Read(ref _businessWrites),
        Interlocked.Read(ref _ledgerWrites),
        Interlocked.Read(ref _journalWrites),
        Interlocked.Read(ref _sliceChanges),
        Interlocked.Read(ref _sliceBytes),
        Interlocked.Read(ref _refWrites),
        Interlocked.Read(ref _llmCalls),
        Interlocked.Read(ref _toolCalls),
        Interlocked.Read(ref _retries),
        Interlocked.Read(ref _netNoop));

    public static void Reset()
    {
        Interlocked.Exchange(ref _businessWrites, 0);
        Interlocked.Exchange(ref _ledgerWrites, 0);
        Interlocked.Exchange(ref _journalWrites, 0);
        Interlocked.Exchange(ref _sliceChanges, 0);
        Interlocked.Exchange(ref _sliceBytes, 0);
        Interlocked.Exchange(ref _refWrites, 0);
        Interlocked.Exchange(ref _llmCalls, 0);
        Interlocked.Exchange(ref _toolCalls, 0);
        Interlocked.Exchange(ref _retries, 0);
        Interlocked.Exchange(ref _netNoop, 0);
    }

    /// <summary>落一份基线快照（目录不存在则创建；失败上抛，禁静默）。</summary>
    public static string WriteSnapshot(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(Snapshot(), new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
        return path;
    }
}

/// <summary>写放大快照（字段名与设计 §W0 一致）。</summary>
public readonly record struct WriteMeterSnapshot(
    DateTimeOffset At,
    long BusinessWrites,
    long LedgerWrites,
    long JournalWrites,
    long SliceChanges,
    long SliceBytes,
    long RefWrites,
    long LlmCalls,
    long ToolCalls,
    long Retries,
    long NetNoop);
