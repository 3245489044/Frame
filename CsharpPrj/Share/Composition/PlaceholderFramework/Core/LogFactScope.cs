#nullable enable

using System.Collections.Concurrent;
using Common.PlaceholderFramework.Integrated.Handlers;

namespace Common.PlaceholderFramework.Core;

/// <summary>一个事实在日志层的快照（仅用于下游引用；不是业务状态）。</summary>
public sealed record LogFactSnapshot(string FactId, string FactKey, string? Subject, int TerminalCount, int DetailCount);

/// <summary>
/// 事实作用域：把“同一根因/同一业务对象”的明细与终裁收敛到一次可检索的会话。
/// <para>
/// 纪律：<see cref="Terminal"/> 在作用域内恰一次；<see cref="Detail"/> 对同一
/// <c>(msgId, subject, reason, stage, scope)</c> 只保留首样本，其余只计数。
/// 计数与样本同源，摘要不再由调用方手写第二套。
/// </para>
/// </summary>
public sealed class LogFactScope : IDisposable
{
    private readonly string _moduleName;
    private readonly string _keyPrefix;
    private readonly Action<string, object?>? _emitter;
    private readonly LogScope _scope;
    private readonly ConcurrentDictionary<string, int> _details = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _samples = new(StringComparer.Ordinal);
    private bool _terminalWritten;
    private bool _disposed;
    private string? _summaryMsgId;
    private object? _summaryPayload;

    private LogFactScope(string factKey, string? subject, string moduleName, string keyPrefix,
        string? traceId, Action<string, object?>? emitter)
    {
        FactKey = factKey;
        Subject = subject;
        _moduleName = moduleName;
        _keyPrefix = keyPrefix;
        _emitter = emitter;
        _scope = LogScope.Begin(phase: "fact", subject: subject, traceId: traceId).SetFact(factKey);
        FactId = $"{_scope.TraceId}:{factKey}";
        LogFacts.Register(new LogFactSnapshot(FactId, FactKey, Subject, 0, 0));
    }

    public string FactId { get; }

    public string FactKey { get; }

    public string? Subject { get; }

    public string TraceId => _scope.TraceId;

    public int TerminalCount { get; private set; }

    public int DetailCount { get; private set; }

    public static LogFactScope Begin(string factKey, string? subject, string moduleName, string keyPrefix,
        string? traceId = null, Action<string, object?>? emitter = null)
    {
        if (string.IsNullOrWhiteSpace(factKey))
            throw new ArgumentException("factKey 不得为空。", nameof(factKey));
        if (string.IsNullOrWhiteSpace(moduleName))
            throw new ArgumentException("moduleName 不得为空。", nameof(moduleName));
        return new LogFactScope(factKey, subject, moduleName, keyPrefix, traceId, emitter);
    }

    private void Emit(string msgId, object? payload)
        => (_emitter ?? ((id, data) => LogPlaceholderHandlerBase.Log(id, _moduleName, _keyPrefix, data)))(msgId, payload);

    /// <summary>登记一条明细；首样本按词表级别输出，后续只计数（不静默：计数在摘要/快照可见）。</summary>
    public void Detail(string msgId, object? payload = null, string? reason = null, string? stage = null,
        string? scope = null)
    {
        var key = $"{msgId}|{Subject}|{reason}|{stage}|{scope}";
        var count = _details.AddOrUpdate(key, 1, static (_, current) => current + 1);
        DetailCount++;
        LogFacts.Register(new LogFactSnapshot(FactId, FactKey, Subject, TerminalCount, DetailCount));

        if (count != 1) return;
        _samples[key] = msgId;
        Emit(msgId, payload);
    }

    /// <summary>
    /// 写终裁；同一作用域第二次调用被拒绝（只递增 <see cref="TerminalCount"/>，不打印）。
    /// 返回值 = 本次是否真正写出终裁。
    /// </summary>
    public bool Terminal(string msgId, object? payload = null)
    {
        TerminalCount++;
        LogFacts.Register(new LogFactSnapshot(FactId, FactKey, Subject, TerminalCount, DetailCount));

        if (_terminalWritten) return false;
        _terminalWritten = true;
        Emit(msgId, payload);
        return true;
    }

    /// <summary>声明摘要消息；Dispose 时若未显式写摘要则自动落一条（空事实也可输出）。</summary>
    public void Summarize(string summaryMsgId, object? payload = null)
    {
        _summaryMsgId = summaryMsgId;
        _summaryPayload = payload;
    }

    /// <summary>摘要行（同源计数 + 首样本键；调用方 payload 决定正文，计数由 <see cref="DetailCount"/> 提供）。</summary>
    public void Complete(string? summaryMsgId = null, object? payload = null)
    {
        var id = summaryMsgId ?? _summaryMsgId;
        if (string.IsNullOrWhiteSpace(id)) return;

        var body = payload ?? _summaryPayload;
        Emit(id!, body);
        _summaryMsgId = null;
        _summaryPayload = null;
    }

    public IReadOnlyDictionary<string, int> DetailCounts => _details;

    public IReadOnlyCollection<string> FirstSamples => _samples.Values;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (!string.IsNullOrWhiteSpace(_summaryMsgId))
        {
            Complete();
        }

        _scope.Dispose();
    }
}

/// <summary>事实快照的有界缓存（供下游按 <c>factId</c> 引用；不承担业务状态）。</summary>
public static class LogFacts
{
    public const int Capacity = 256;

    private static readonly ConcurrentDictionary<string, LogFactSnapshot> Snapshots = new(StringComparer.Ordinal);

    public static void Register(LogFactSnapshot snapshot)
    {
        if (Snapshots.Count >= Capacity)
        {
            Snapshots.Clear();
        }
        Snapshots[snapshot.FactId] = snapshot;
    }

    public static bool TryGet(string factId, out LogFactSnapshot? snapshot)
        => Snapshots.TryGetValue(factId, out snapshot);

    public static IReadOnlyCollection<LogFactSnapshot> Snapshot()
        => Snapshots.Values.OrderBy(static item => item.FactId, StringComparer.Ordinal).ToArray();

    public static void Reset() => Snapshots.Clear();
}
