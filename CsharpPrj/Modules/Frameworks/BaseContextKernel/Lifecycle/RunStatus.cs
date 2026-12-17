namespace Modules.Frameworks.BaseContextKernel;

/// <summary>运行生命周期唯一状态枚举（事实终态来源为 run-complete 事件或 runner 结果）。</summary>
public enum RunStatus
{
    Queued = 0,
    Running = 1,
    Succeeded = 2,
    Partial = 3,
    Failed = 4,
    Canceled = 5,
}

/// <summary>运行状态快照。</summary>
public sealed record RunStateSnapshot
{
    public RunStateSnapshot(RunStatus status, string? reason = null, int revision = 0)
    {
        if (!Enum.IsDefined(status)) throw new ArgumentException("run-status-invalid:" + status, nameof(status));
        if (revision < 0) throw new ArgumentOutOfRangeException(nameof(revision));
        Status = status;
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        Revision = revision;
    }

    public RunStatus Status { get; }

    public string? Reason { get; }

    public int Revision { get; }
}

/// <summary>运行生命周期状态机：唯一终态与合法迁移判定点。</summary>
public static class RunLifecycle
{
    public static RunStateSnapshot CreateQueued() => new(RunStatus.Queued);

    public static bool IsTerminal(RunStatus status)
        => status is RunStatus.Succeeded or RunStatus.Partial or RunStatus.Failed or RunStatus.Canceled;

    public static bool CanTransition(RunStatus from, RunStatus to)
    {
        if (from == to) return true;
        return from switch
        {
            RunStatus.Queued => to is RunStatus.Running or RunStatus.Canceled,
            RunStatus.Running => to is RunStatus.Succeeded or RunStatus.Partial or RunStatus.Failed or RunStatus.Canceled,
            _ => false,
        };
    }

    /// <summary>
    /// 推进状态；相同状态为幂等无变化；终态回退/跳变直接抛错（禁静默修正）。
    /// </summary>
    public static RunStateSnapshot Advance(RunStateSnapshot current, RunStatus next, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (!Enum.IsDefined(next)) throw new ArgumentException("run-status-invalid:" + next, nameof(next));
        if (!CanTransition(current.Status, next))
        {
            throw new InvalidOperationException($"run-transition-invalid:{current.Status}->{next}");
        }

        if (current.Status == next)
        {
            return string.Equals(current.Reason, reason, StringComparison.Ordinal) && reason is null
                ? current
                : new RunStateSnapshot(next, current.Reason ?? reason, current.Revision);
        }

        if (current.Status == RunStatus.Queued && next == RunStatus.Running)
        {
            return new RunStateSnapshot(next, reason, current.Revision + 1);
        }

        if (current.Status == RunStatus.Running && IsTerminal(next))
        {
            return new RunStateSnapshot(next, reason, current.Revision + 1);
        }

        if (current.Status == RunStatus.Queued && next == RunStatus.Canceled)
        {
            return new RunStateSnapshot(next, reason, current.Revision + 1);
        }

        throw new InvalidOperationException($"run-transition-invalid:{current.Status}->{next}");
    }

    /// <summary>从初始状态按事件序列重放，任一非法迁移即抛。</summary>
    public static RunStateSnapshot Replay(RunStatus finalStatus, string? reason = null)
    {
        var state = Advance(CreateQueued(), RunStatus.Running);
        return Advance(state, finalStatus, reason);
    }
}

/// <summary>单次可加总的运行用量（所有字段均非负；用于逐轮事件与最终快照）。</summary>
public sealed record RunUsage
{
    public RunUsage(long inputTokens, long outputTokens, long cacheReadTokens, int rounds)
    {
        if (inputTokens < 0) throw new ArgumentOutOfRangeException(nameof(inputTokens));
        if (outputTokens < 0) throw new ArgumentOutOfRangeException(nameof(outputTokens));
        if (cacheReadTokens < 0) throw new ArgumentOutOfRangeException(nameof(cacheReadTokens));
        if (rounds < 0) throw new ArgumentOutOfRangeException(nameof(rounds));
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        CacheReadTokens = cacheReadTokens;
        Rounds = rounds;
    }

    public static RunUsage Zero { get; } = new(0, 0, 0, 0);

    public long InputTokens { get; }

    public long OutputTokens { get; }

    public long CacheReadTokens { get; }

    public int Rounds { get; }

    public RunUsage Add(RunUsage other)
        => new(InputTokens + other.InputTokens, OutputTokens + other.OutputTokens, CacheReadTokens + other.CacheReadTokens, Rounds + other.Rounds);

    public RunUsage AddRound(long inputTokens, long outputTokens, long cacheReadTokens, int rounds = 1)
        => new(InputTokens + inputTokens, OutputTokens + outputTokens, CacheReadTokens + cacheReadTokens, Rounds + rounds);
}

/// <summary>
/// 用量事件（兼容旧 journal 混合字段）：单次字段可加总；累计字段是快照，只取最后一次，禁止跨事件求和。
/// </summary>
public sealed record RunUsageEvent
{
    public long? InputTokens { get; init; }
    public long? OutputTokens { get; init; }
    public long? CacheReadTokens { get; init; }
    public long? TotalInputTokens { get; init; }
    public long? TotalOutputTokens { get; init; }
    public long? TotalCacheReadTokens { get; init; }
    public int Rounds { get; init; } = 1;

    public bool HasPerCallField => InputTokens.HasValue || OutputTokens.HasValue || CacheReadTokens.HasValue;
    public bool HasCumulativeField => TotalInputTokens.HasValue || TotalOutputTokens.HasValue || TotalCacheReadTokens.HasValue;
}

/// <summary>
/// 用量累加器（唯一累加语义）：每个桶优先采用单次字段逐事件加总；仅当该桶从未出现单次字段时回退到最后一次累计快照。
/// <para>这修复了旧实现中 cacheReadTokens 被最后一次覆盖、以及累计总输入被逐条求和的语义混用。</para>
/// </summary>
public sealed class RunUsageAccumulator
{
    private long _inputPerCall;
    private long _outputPerCall;
    private long _cachePerCall;
    private bool _inputPerCallSeen;
    private bool _outputPerCallSeen;
    private bool _cachePerCallSeen;
    private long? _lastTotalInput;
    private long? _lastTotalOutput;
    private long? _lastTotalCache;
    private int _rounds;
    private int _events;

    public int Events => _events;

    public bool HasData => _events > 0;

    /// <summary>开始新一次运行前清空账本（同 taskKey 复用状态容器时使用）。</summary>
    public void Reset()
    {
        _inputPerCall = 0;
        _outputPerCall = 0;
        _cachePerCall = 0;
        _inputPerCallSeen = false;
        _outputPerCallSeen = false;
        _cachePerCallSeen = false;
        _lastTotalInput = null;
        _lastTotalOutput = null;
        _lastTotalCache = null;
        _rounds = 0;
        _events = 0;
    }

    public void Add(RunUsageEvent usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        if (!usage.HasPerCallField && !usage.HasCumulativeField)
        {
            throw new ArgumentException("run-usage-event-empty", nameof(usage));
        }

        ValidateNonNegative(usage.InputTokens, nameof(usage.InputTokens));
        ValidateNonNegative(usage.OutputTokens, nameof(usage.OutputTokens));
        ValidateNonNegative(usage.CacheReadTokens, nameof(usage.CacheReadTokens));
        ValidateNonNegative(usage.TotalInputTokens, nameof(usage.TotalInputTokens));
        ValidateNonNegative(usage.TotalOutputTokens, nameof(usage.TotalOutputTokens));
        ValidateNonNegative(usage.TotalCacheReadTokens, nameof(usage.TotalCacheReadTokens));
        if (usage.Rounds < 0) throw new ArgumentOutOfRangeException(nameof(usage), "rounds must be non-negative");

        if (usage.InputTokens.HasValue)
        {
            _inputPerCall += usage.InputTokens.Value;
            _inputPerCallSeen = true;
        }

        if (usage.OutputTokens.HasValue)
        {
            _outputPerCall += usage.OutputTokens.Value;
            _outputPerCallSeen = true;
        }

        if (usage.CacheReadTokens.HasValue)
        {
            _cachePerCall += usage.CacheReadTokens.Value;
            _cachePerCallSeen = true;
        }

        if (usage.TotalInputTokens.HasValue) _lastTotalInput = usage.TotalInputTokens;
        if (usage.TotalOutputTokens.HasValue) _lastTotalOutput = usage.TotalOutputTokens;
        if (usage.TotalCacheReadTokens.HasValue) _lastTotalCache = usage.TotalCacheReadTokens;

        _rounds += usage.Rounds;
        _events++;
    }

    public void AddRound(long inputTokens, long outputTokens, long cacheReadTokens)
    {
        Add(new RunUsageEvent
        {
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            CacheReadTokens = cacheReadTokens,
            Rounds = 1,
        });
    }

    /// <summary>应用一个已知累计快照（如恢复 checkpoint 时）；不参与逐轮加总。</summary>
    public void ObserveCumulative(long totalInputTokens, long totalOutputTokens, long totalCacheReadTokens)
    {
        ValidateNonNegative(totalInputTokens, nameof(totalInputTokens));
        ValidateNonNegative(totalOutputTokens, nameof(totalOutputTokens));
        ValidateNonNegative(totalCacheReadTokens, nameof(totalCacheReadTokens));
        _lastTotalInput = totalInputTokens;
        _lastTotalOutput = totalOutputTokens;
        _lastTotalCache = totalCacheReadTokens;
        _events++;
    }

    /// <summary>当前唯一累计快照：单次字段按桶优先，只有未出现过单次字段的桶才回退到最后累计值。</summary>
    public RunUsage Snapshot()
        => new(
            _inputPerCallSeen ? _inputPerCall : _lastTotalInput ?? 0,
            _outputPerCallSeen ? _outputPerCall : _lastTotalOutput ?? 0,
            _cachePerCallSeen ? _cachePerCall : _lastTotalCache ?? 0,
            _rounds);

    public static RunUsage SumEvents(IEnumerable<RunUsageEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var accumulator = new RunUsageAccumulator();
        foreach (var e in events) accumulator.Add(e);
        return accumulator.Snapshot();
    }

    private static void ValidateNonNegative(long? value, string name)
    {
        if (value is < 0) throw new ArgumentOutOfRangeException(name, "usage must be non-negative");
    }
}
