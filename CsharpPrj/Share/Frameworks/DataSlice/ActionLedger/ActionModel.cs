using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Share.ActionLedger;

/// <summary>
/// 动作终态（受控词，封闭枚举）：<see cref="Pending"/> 只用于 begin 行；所有出口必须写终态。
/// <para>denied / cancelled / timedout / noop 都是合法终态，不得压平为 failed。</para>
/// </summary>
public enum ActionOutcome
{
    Pending = 0,
    Attempted = 1,
    Admitted = 2,
    Denied = 3,
    Accepted = 4,
    Completed = 5,
    Failed = 6,
    Cancelled = 7,
    TimedOut = 8,
    Superseded = 9,
    Noop = 10,
}

/// <summary>
/// 一次可指认行为的账本行（L0 通用形态，零领域词）。
/// <para>同一 <see cref="ActionId"/> 允许出现 begin + terminal 两行（append-only 历史）；判据取最后一行。</para>
/// </summary>
public sealed record ActionRecord
{
    public required string ActionId { get; init; }

    /// <summary>因果父（子步 → 轮次 → 运行）。</summary>
    public string? ParentActionId { get; init; }

    /// <summary>动作词（开放键；业务词由 L3 声明面给出）。</summary>
    public required string Kind { get; init; }

    /// <summary>执行体类别（开放词，由消费方按其词表给出；空 = 未指定）。</summary>
    public string ActorKind { get; init; } = string.Empty;

    public string? ActorId { get; init; }

    public string? ScopeKind { get; init; }

    public string? ScopeKey { get; init; }

    public string? RunId { get; init; }

    public string? ExecutionId { get; init; }

    public int? Round { get; init; }

    public string? Step { get; init; }

    public int? SubOrdinal { get; init; }

    public string? TargetTable { get; init; }

    public string? TargetKey { get; init; }

    public required ActionOutcome Outcome { get; init; }

    public string? ReasonCode { get; init; }

    public long CostMs { get; init; }

    public long? Tokens { get; init; }

    public string? EvidenceRef { get; init; }

    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;

    // LLM 明细（kind=llm.invoke 时使用；不建第二张明细表）
    public string? Route { get; init; }

    public string? Backend { get; init; }

    public string? Model { get; init; }

    public string? PromptHash { get; init; }

    public string? ResponseHash { get; init; }

    public string? RetryOf { get; init; }

    /// <summary>是否终态（Pending/Attempted/Accepted 之外均为终态）。</summary>
    [JsonIgnore]
    public bool IsTerminal => Outcome is not (ActionOutcome.Pending or ActionOutcome.Attempted or ActionOutcome.Accepted);
}

/// <summary>动作写出口（L0 只定义端口；持久化由 L2/L3 适配器承担）。</summary>
public interface IActionSink
{
    void Write(ActionRecord record);
}

/// <summary>未装配出口：只计数（禁静默）。</summary>
public sealed class NullActionSink : IActionSink
{
    public static NullActionSink Instance { get; } = new();

    private int _suppressed;

    public int Suppressed => Volatile.Read(ref _suppressed);

    public void Write(ActionRecord record) => Interlocked.Increment(ref _suppressed);
}

/// <summary>动作出口宿主（装配期设置一次；缺省 = 计数空实现）。</summary>
public static class ActionSinkHost
{
    private static IActionSink _sink = NullActionSink.Instance;

    public static IActionSink Sink
    {
        get => Volatile.Read(ref _sink);
        set => Volatile.Write(ref _sink, value ?? NullActionSink.Instance);
    }

    public static void Write(ActionRecord record) => Sink.Write(record);
}

/// <summary>动作标识文法（单源）。</summary>
public static class ActionIds
{
    public static string ForRun(string runId, long seq) => "act:" + Key(runId) + ":" + seq;

    public static string ForLlm(string runId, long seq) => "llm:" + Key(runId) + ":" + seq;

    public static string ForTool(string runId, long seq) => "tool:" + Key(runId) + ":" + seq;

    private static string Key(string runId)
        => string.IsNullOrWhiteSpace(runId) ? "unknown" : runId.Trim();
}

/// <summary>动作账 JSON 编解码（单源；写侧与读侧共用）。</summary>
public static class ActionRecordJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(ActionRecord record)
        => JsonSerializer.Serialize(record, Options);

    public static ActionRecord? TryDeserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<ActionRecord>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>进程内动作账（测试与假 store 使用；生产出口 = 切片主账适配器）。</summary>
public sealed class InMemoryActionLedger : IActionSink
{
    private readonly ConcurrentQueue<ActionRecord> _records = new();

    public int Count => _records.Count;

    public void Write(ActionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(record.ActionId))
            throw new ArgumentException("ActionId 不可为空。", nameof(record));
        _records.Enqueue(record);
    }

    public IReadOnlyList<ActionRecord> Snapshot() => _records.ToArray();

    /// <summary>按 ActionId 取最后一行（begin/terminal 折叠）。</summary>
    public IReadOnlyDictionary<string, ActionRecord> Latest()
        => Snapshot()
            .GroupBy(static r => r.ActionId, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.Last(), StringComparer.Ordinal);
}
