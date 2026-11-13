#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace FrontEndDriven.Diagnostics;

/// <summary>
/// 性能埋点开关与有界累加器（布局/构造期共用单一实现）。
/// <para>两条正交开关：<see cref="TimingEnabled"/> = 按控件类型聚合耗时（默认开，<c>FILEDRIVEN_PERF_TIMING=0</c> 关闭）；
/// <see cref="DecisionTraceEnabled"/> = 逐控件判定的 call/pass/skipped/marker 四字段单源取证（默认开，<c>FILEDRIVEN_PERF_TRACE=0</c> 关闭）。</para>
/// <para>关闭态零开销：调用方必须先判开关，再构造累加器与类型名；关闭时不会调用日志门面，
/// 因此不产生字符串格式化、匿名对象分配或时间戳读取。</para>
/// <para>日志量上界：类型桶上限 <see cref="MaxTypeBuckets"/>（超出并入 <c>&lt;other&gt;</c>，不丢总量）；
/// 发射次数由调用方按 scope 窗口限定（见 LayoutProjector / LayoutSystem 的前两次调用窗口）。</para>
/// </summary>
public static class PerfTrace
{
    /// <summary>按类型聚合行的上限（超出的类型并入 <c>&lt;other&gt;</c>，保证单次发射行数有界）。</summary>
    public const int MaxTypeBuckets = 64;

    /// <summary>是否记录分段/按类型耗时（默认开；关闭 = 不取时间戳、不聚合、不格式化）。</summary>
    public static readonly bool TimingEnabled = ReadSwitch("FILEDRIVEN_PERF_TIMING", defaultValue: true);

    /// <summary>是否记录逐控件判定四字段取证（默认开；<c>FILEDRIVEN_PERF_TRACE=0</c> 关闭）。
    /// 模板级别为 Debug：与既有逐控件取证同一观察窗口，INFO 级常态运行不增行；开启时它替代旧的逐控件双发射点。</summary>
    public static readonly bool DecisionTraceEnabled = ReadSwitch("FILEDRIVEN_PERF_TRACE", defaultValue: true);

    /// <summary>高精度时间戳（无分配）。</summary>
    public static long Timestamp() => Stopwatch.GetTimestamp();

    /// <summary>时间戳差值 → 毫秒（无分配）。</summary>
    public static double ElapsedMs(long startedTicks)
        => (Stopwatch.GetTimestamp() - startedTicks) * 1000.0 / Stopwatch.Frequency;

    /// <summary>构造一次性计时作用域：<paramref name="accumulator"/> 为 null（关闭态）时返回空作用域，Dispose 不做任何工作。</summary>
    public static TimingScope Measure(string? type, TypeTimingAccumulator? accumulator)
        => accumulator is null
            ? default
            : new TimingScope(accumulator, type ?? "unknown", Stopwatch.GetTimestamp());

    private static bool ReadSwitch(string name, bool defaultValue)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw))
            return defaultValue;

        if (raw.Equals("1", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("on", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (raw.Equals("0", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("off", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return defaultValue;
    }
}

/// <summary>
/// 一次性计时作用域（<c>ref struct</c>，无堆分配）：<c>using var m = PerfTrace.Measure(type, acc);</c>
/// 在作用域退出（含 <c>continue</c>/<c>return</c>）时把耗时累加到类型桶。
/// </summary>
public readonly ref struct TimingScope
{
    private readonly TypeTimingAccumulator? _accumulator;
    private readonly string _type;
    private readonly long _startedTicks;

    internal TimingScope(TypeTimingAccumulator accumulator, string type, long startedTicks)
    {
        _accumulator = accumulator;
        _type = type;
        _startedTicks = startedTicks;
    }

    public void Dispose()
    {
        if (_accumulator is null)
            return;

        _accumulator.Add(_type, Stopwatch.GetTimestamp() - _startedTicks);
    }
}

/// <summary>
/// 按控件类型聚合耗时（有界）：一次布局/投影调用内累加，结束时每种类型发一条汇总。
/// <para>发射格式单源在本类：模板占位符 = scope/call/stage/type/count/totalMs/avgMs/maxMs，
/// 与 <c>fde_log_messages.json</c> 的 <c>Layout_timing_by_type</c> 逐字段对应（检查7 双向一致）。</para>
/// </summary>
public sealed class TypeTimingAccumulator
{
    private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);

    /// <summary>尚无样本（不发射空行）。</summary>
    public bool IsEmpty => _buckets.Count == 0;

    /// <summary>清空样本（同一实例复用于下一次调用时使用）。</summary>
    public void Reset() => _buckets.Clear();

    /// <summary>累加一次样本（单位 = Stopwatch 时间戳 tick）。</summary>
    public void Add(string type, long elapsedTicks)
    {
        var key = type;

        // 有界：桶数达上限后，新类型统一并入 <other>（<other> 行即「发生过类型溢出」的结构事实）。
        if (_buckets.Count >= PerfTrace.MaxTypeBuckets && !_buckets.ContainsKey(key))
            key = "<other>";

        if (_buckets.TryGetValue(key, out var bucket))
        {
            bucket.Count++;
            bucket.TotalTicks += elapsedTicks;
            if (elapsedTicks > bucket.MaxTicks)
                bucket.MaxTicks = elapsedTicks;
            _buckets[key] = bucket;
            return;
        }

        _buckets[key] = new Bucket { Count = 1, TotalTicks = elapsedTicks, MaxTicks = elapsedTicks };
    }

    /// <summary>
    /// 发射按类型聚合行（一种类型一行；类型名升序，保证同一输入输出稳定可 diff）。
    /// <para>调用方必须保证本方法只在开关开启时可达。</para>
    /// </summary>
    /// <param name="scope">作用域名。</param>
    /// <param name="call">窗口内第几次调用（1 基；用于区分首轮/次轮）。</param>
    /// <param name="stage">阶段受控词：<c>compute</c>（布局结算）| <c>project</c>（物理投影）。</param>
    public void Emit(string scope, int call, string stage)
    {
        if (_buckets.Count == 0)
            return;

        var keys = new List<string>(_buckets.Keys);
        keys.Sort(StringComparer.Ordinal);

        var ticksToMs = 1000.0 / Stopwatch.Frequency;
        foreach (var key in keys)
        {
            var bucket = _buckets[key];
            FrontEndDrivenLog.Log("Layout_timing_by_type", new
            {
                scope,
                call,
                stage,
                type = key,
                count = bucket.Count,
                totalMs = Math.Round(bucket.TotalTicks * ticksToMs, 1),
                avgMs = Math.Round(bucket.TotalTicks * ticksToMs / bucket.Count, 1),
                maxMs = Math.Round(bucket.MaxTicks * ticksToMs, 1),
            });
        }
    }

    private struct Bucket
    {
        public int Count;
        public long TotalTicks;
        public long MaxTicks;
    }
}
