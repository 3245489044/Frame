using System.Diagnostics;
using System.Threading;

namespace ContractFramework.Time;

/// <summary>
/// 启动阶段计时契约（进程内唯一计时账）：单调时钟 + 阶段键 + 嵌套作用域 + 可枚举导出。
/// <para>
/// 调用点只声明「阶段键 / 种类」并读取作用域时长，不得自行取时间戳再相减；
/// 时间基 = <see cref="Stopwatch"/> 单调时钟（不回拨）。注意：日志行的时间戳是**墙钟**，
/// 与本账的单调毫秒是两件事，不得混用。
/// </para>
/// <para>
/// 嵌套语义：<see cref="Begin"/> 以 AsyncLocal 维护作用域栈，子阶段自动记录父键与深度；
/// 采样在作用域收口时入账，<see cref="Snapshot"/> 提供可枚举导出（按完成顺序）。
/// </para>
/// </summary>
public static class PhaseTimeline
{
    private static readonly object Gate = new();
    private static readonly List<PhaseSample> Samples = new();
    private static readonly AsyncLocal<PhaseNode?> Current = new();
    internal static readonly long Origin = Stopwatch.GetTimestamp();

    /// <summary>
    /// 单调时钟当前刻度。仅用于跨作用域暂存（如探针的 pending 起点）；
    /// 换算时长一律走 <see cref="MillisecondsSince"/>，不在调用点做减法。
    /// </summary>
    public static long Timestamp => Stopwatch.GetTimestamp();

    /// <summary>自 <paramref name="startTimestamp"/> 起经过的毫秒数（单调、不回拨）。</summary>
    public static long MillisecondsSince(long startTimestamp)
        => startTimestamp <= 0 ? 0 : (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

    /// <summary>
    /// 开启一个阶段作用域。<paramref name="kind"/> 区分来源（stage / post-init-hook / lifecycle 等）；
    /// 作用域须被 <c>using</c> 托管，收口后自动入账。
    /// </summary>
    public static PhaseScope Begin(string key, string kind = "phase", string? detail = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var parent = Current.Value;
        var node = new PhaseNode(key, kind, detail, parent, parent is null ? 0 : parent.Depth + 1);
        Current.Value = node;
        return new PhaseScope(node);
    }

    /// <summary>可枚举导出：返回当前账本的快照副本（按完成顺序，只读）。</summary>
    public static IReadOnlyList<PhaseSample> Snapshot()
    {
        lock (Gate)
        {
            return Samples.ToArray();
        }
    }

    internal static void Complete(PhaseNode node, string status, string? detail)
    {
        // 幂等判定与入账同一临界区：多线程同时收口只落一条采样（旧实现判定在锁外）。
        lock (Gate)
        {
            if (node.Completed)
            {
                return;
            }

            // 收口取样一次即冻结；此后 ElapsedMs 读入账值，不再重读时钟。
            node.MarkCompleted(MillisecondsSince(node.StartTimestamp));

            var sample = new PhaseSample(
                node.Key,
                node.Parent?.Key,
                node.Depth,
                node.Kind,
                node.StartMs,
                node.ElapsedMs,
                status,
                detail ?? node.Detail);

            Samples.Add(sample);
        }
    }

    internal static void Restore(PhaseNode? parent) => Current.Value = parent;

    internal static PhaseNode? CurrentNode => Current.Value;
}

/// <summary>一次阶段计时采样（不可变；可枚举导出的行）。</summary>
public sealed record PhaseSample(
    string Key,
    string? ParentKey,
    int Depth,
    string Kind,
    long StartMs,
    long ElapsedMs,
    string Status,
    string? Detail);

/// <summary>
/// 阶段作用域句柄：<see cref="ElapsedMs"/> 即该阶段的单调时长；
/// <see cref="Complete"/> 落账（幂等），未显式收口时由 <see cref="Dispose"/> 以 ok 收口。
/// </summary>
public readonly struct PhaseScope : IDisposable
{
    private readonly PhaseNode? _node;

    internal PhaseScope(PhaseNode node) => _node = node;

    /// <summary>该阶段的单调时长（毫秒）：收口后即入账值（一次取样），未收口时才现读。</summary>
    public long ElapsedMs => _node is null ? 0 : _node.Completed ? _node.ElapsedMs : PhaseTimeline.MillisecondsSince(_node.StartTimestamp);

    /// <summary>同一时长的 <see cref="System.TimeSpan"/> 形态（唯一派生点，不另起计时）。</summary>
    public System.TimeSpan Elapsed => System.TimeSpan.FromMilliseconds(ElapsedMs);

    /// <summary>显式收口（幂等）；重复调用不会重复入账。</summary>
    public void Complete(string status = "ok", string? detail = null)
    {
        if (_node is not null)
        {
            PhaseTimeline.Complete(_node, status, detail);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_node is null)
        {
            return;
        }

        PhaseTimeline.Complete(_node, "ok", null);
        if (ReferenceEquals(PhaseTimeline.CurrentNode, _node))
        {
            PhaseTimeline.Restore(_node.Parent);
        }
    }
}

/// <summary>作用域栈节点（内部可变；对外只暴露不可变 <see cref="PhaseSample"/>）。</summary>
internal sealed class PhaseNode
{
    private long _elapsedMs = -1;

    internal PhaseNode(
        string key, string kind, string? detail, PhaseNode? parent, int depth)
    {
        Key = key;
        Kind = kind;
        Detail = detail;
        Parent = parent;
        Depth = depth;
        StartTimestamp = Stopwatch.GetTimestamp();
        StartMs = (long)Stopwatch.GetElapsedTime(PhaseTimeline.Origin, StartTimestamp).TotalMilliseconds;
    }

    internal string Key { get; }

    internal string Kind { get; }

    internal string? Detail { get; }

    internal PhaseNode? Parent { get; }

    internal int Depth { get; }

    /// <summary>相对计时的起点（创建时读一次，导出行的 <c>startMs</c> 唯一来源）。</summary>
    internal long StartMs { get; }

    internal long StartTimestamp { get; }

    /// <summary>收口时冻结的时长；<c>-1</c> = 未收口（哨兵，非真实时长）。</summary>
    internal long ElapsedMs => Interlocked.Read(ref _elapsedMs);

    internal bool Completed => ElapsedMs >= 0;

    internal void MarkCompleted(long elapsedMs) => Interlocked.Exchange(ref _elapsedMs, elapsedMs);
}
