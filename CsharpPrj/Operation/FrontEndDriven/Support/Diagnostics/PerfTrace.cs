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

    /// <summary>
    /// 是否记录分段/按类型耗时（**启动期开关**：进程内首次触达本类型时读一次环境变量，此后恒定；
    /// 默认开，关闭 = 不取时间戳、不聚合、不格式化）。
    /// <para>运行期不可切换：消费方（<c>LayoutSystem</c> / <c>LayoutProjector</c>）在构造期捕获本值，
    /// 切换需重启进程——旧文档暗示「可运行期切换」，与实现不符，此处如实声明。</para>
    /// </summary>
    public static readonly bool TimingEnabled = ReadSwitch("FILEDRIVEN_PERF_TIMING", defaultValue: true);

    /// <summary>
    /// 是否记录逐控件判定四字段取证（**启动期开关**：同上，进程内只读一次；默认开，<c>FILEDRIVEN_PERF_TRACE=0</c> 关闭）。
    /// <para>模板级别为 Debug：与既有逐控件取证同一观察窗口，INFO 级常态运行不增行；开启时它替代旧的逐控件双发射点。</para>
    /// </summary>
    public static readonly bool DecisionTraceEnabled = ReadSwitch("FILEDRIVEN_PERF_TRACE", defaultValue: true);

    /// <summary>高精度时间戳（无分配）。</summary>
    public static long Timestamp() => Stopwatch.GetTimestamp();

    /// <summary>时间戳差值 → 毫秒（无分配）。</summary>
    public static double ElapsedMs(long startedTicks)
        => (Stopwatch.GetTimestamp() - startedTicks) * 1000.0 / Stopwatch.Frequency;

    /// <summary>
    /// 构造一次性计时作用域（起点由本方法读取）：<paramref name="accumulator"/> 为 null（关闭态）时返回空作用域，
    /// 既不取时间戳，Dispose 也不做任何工作。
    /// </summary>
    public static TimingScope Measure(string? type, TypeTimingAccumulator? accumulator)
        => accumulator is null ? default : Measure(type, accumulator, Stopwatch.GetTimestamp());

    /// <summary>
    /// 构造一次性计时作用域（**起点由调用方提供**）：同一段代码还需要起点本身（如判定取证的 <c>ms</c>）时，
    /// 复用同一个时间戳——旧实现是「累加器内部取一次 + 调用方再取一次」，同一控件两个起点。
    /// </summary>
    public static TimingScope Measure(string? type, TypeTimingAccumulator? accumulator, long startedTicks)
        => accumulator is null
            ? default
            : new TimingScope(accumulator, type ?? "unknown", startedTicks);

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
/// <para>容器用有序字典：键序即发射序（类型名升序、同一输入输出稳定可 diff），
/// 发射路径因此不再「每次新建 List 再排序」；累加路径对同一键只做一次查找。</para>
/// </summary>
public sealed class TypeTimingAccumulator
{
    /// <summary>类型桶溢出后的归并键（「发生过类型溢出」的结构事实，不丢总量）。</summary>
    private const string OverflowType = "<other>";

    private readonly SortedDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);

    /// <summary>尚无样本（不发射空行）。</summary>
    public bool IsEmpty => _buckets.Count == 0;

    /// <summary>清空样本（同一实例复用于下一次调用时使用）。</summary>
    public void Reset() => _buckets.Clear();

    /// <summary>累加一次样本（单位 = Stopwatch 时间戳 tick）。</summary>
    public void Add(string type, long elapsedTicks)
    {
        // 常见路径：一条样本一次查找（旧实现先 ContainsKey 再 TryGetValue，同一键两次哈希）。
        if (_buckets.TryGetValue(type, out var bucket))
        {
            Accumulate(ref bucket, elapsedTicks);
            _buckets[type] = bucket;
            return;
        }

        // 有界：桶数达上限后，新类型统一并入 <other>（<other> 行即「发生过类型溢出」的结构事实）。
        var key = _buckets.Count >= PerfTrace.MaxTypeBuckets ? OverflowType : type;
        if (_buckets.TryGetValue(key, out bucket))
        {
            Accumulate(ref bucket, elapsedTicks);
            _buckets[key] = bucket;
            return;
        }

        _buckets[key] = new Bucket { Count = 1, TotalTicks = elapsedTicks, MaxTicks = elapsedTicks };
    }

    private static void Accumulate(ref Bucket bucket, long elapsedTicks)
    {
        bucket.Count++;
        bucket.TotalTicks += elapsedTicks;
        if (elapsedTicks > bucket.MaxTicks)
            bucket.MaxTicks = elapsedTicks;
    }

    /// <summary>
    /// 「逐类型明细」的详略阈值（毫秒）：本段**合计**耗时达到本值才逐类型出行，否则折成一条合计行。
    /// <para>取值依据（单一来源，勿与预算常量互相借用）：实测慢段 215/378/507ms、快段 1.3/~60ms，
    /// 200ms 是这两簇之间的分界；与 <c>GatherDeadlineMs</c>（聚拢预算，语义是「超时即放弃等待」）
    /// 数值相同属巧合，两者无推导关系——调聚拢预算不得连带改变本日志行为。</para>
    /// <para>折叠后的行仍是同一模板：<c>type=&lt;all&gt;</c>，count/totalMs/avgMs/maxMs 为该段全类型合计，
    /// 信息不丢（段总量仍可跨版本 diff），只是不再逐类型展开。</para>
    /// </summary>
    internal const int SlowSegmentLogMs = 200;

    /// <summary>折叠行的类型占位（与既有 <c>&lt;other&gt;</c> 溢出桶同词表风格；非控件名，不会与真实类型冲突）。</summary>
    internal const string AggregateType = "<all>";

    /// <summary>
    /// 发射按类型聚合行（一种类型一行；类型名升序，保证同一输入输出稳定可 diff）。
    /// <para>调用方必须保证本方法只在开关开启时可达。</para>
    /// <para>详略判据：段合计 ≥ <see cref="SlowSegmentLogMs"/> ⇒ 逐类型展开（值得定位热点）；
    /// 否则一行 <c>type=&lt;all&gt;</c> 合计（快段的逐类型行只是噪声）。</para>
    /// </summary>
    /// <param name="scope">作用域名。</param>
    /// <param name="call">窗口内第几次调用（1 基；用于区分首轮/次轮）。</param>
    /// <param name="stage">阶段受控词：<c>compute</c>（布局结算）| <c>project</c>（物理投影）。</param>
    public void Emit(string scope, int call, string stage)
    {
        if (_buckets.Count == 0)
            return;

        var ticksToMs = 1000.0 / Stopwatch.Frequency;

        long totalTicks = 0;
        foreach (var bucket in _buckets.Values)
            totalTicks += bucket.TotalTicks;

        // 零贡献段不产出计时行：`LayoutProjection_summary` 已声明 totalChanged=0，
        // 再打一条 count=N/totalMs=0 只是纯噪声（同一事实的第二出口，且无诊断价值）。
        // 零贡献 ≠ 未观测：该趟事实仍由 summary 行承载。
        if (totalTicks == 0)
            return;

        var totalMs = totalTicks * ticksToMs;

        // 汇总行（Info，每段恰好一条）：逐类型明细降 Debug 后，「本段多慢 / 慢在哪几类」
        // 仍需一条可复算的常态行；topTypes 只取前 3（完整类型表在 Debug 档）。
        FrontEndDrivenLog.Log("Layout_timing_summary", new
        {
            scope,
            call,
            stage,
            typeCount = _buckets.Count,
            totalMs = Math.Round(totalMs, 1),
            topTypes = TopTypesOf(ticksToMs, 3),
        });

        // 逐类型明细：仅慢段（段合计 ≥ SlowSegmentLogMs）展开，且模板级别为 Debug（默认不打印）。
        // 快段的逐类型行是噪声；段总量已由上面的汇总行承载。
        if (totalMs < SlowSegmentLogMs)
            return;

        foreach (var pair in _buckets)
        {
            var bucket = pair.Value;
            FrontEndDrivenLog.Log("Layout_timing_by_type", new
            {
                scope,
                call,
                stage,
                type = pair.Key,
                count = bucket.Count,
                totalMs = Math.Round(bucket.TotalTicks * ticksToMs, 1),
                avgMs = Math.Round(bucket.TotalTicks * ticksToMs / bucket.Count, 1),
                maxMs = Math.Round(bucket.MaxTicks * ticksToMs, 1),
            });
        }
    }

    /// <summary>
    /// 最慢的 <paramref name="take"/> 个类型（按段内合计降序；同值按类型名升序保证稳定）：
    /// 汇总行只带「慢在哪」，完整表在 Debug 档（有界：取 3 个，不构造整个排序表）。
    /// </summary>
    private string TopTypesOf(double ticksToMs, int take)
    {
        var top = new List<KeyValuePair<string, Bucket>>(take);
        foreach (var pair in _buckets)
        {
            var insertAt = top.Count;
            while (insertAt > 0)
            {
                var prev = top[insertAt - 1];
                var worse = prev.Value.TotalTicks < pair.Value.TotalTicks
                            || (prev.Value.TotalTicks == pair.Value.TotalTicks
                                && string.CompareOrdinal(prev.Key, pair.Key) > 0);
                if (!worse) break;
                insertAt--;
            }

            if (insertAt >= take) continue;
            top.Insert(insertAt, pair);
            if (top.Count > take) top.RemoveAt(top.Count - 1);
        }

        var parts = new string[top.Count];
        for (var i = 0; i < top.Count; i++)
            parts[i] = $"{top[i].Key}={Math.Round(top[i].Value.TotalTicks * ticksToMs, 1)}";
        return string.Join(",", parts);
    }

    private struct Bucket
    {
        public int Count;
        public long TotalTicks;
        public long MaxTicks;
    }
}

/// <summary>
/// 诊断字段「对象标签」单源：空名 → 占位词的判定只有这一处实现。
/// <para>背景：布局侧（<c>LayoutSystem.ControlNameOf</c>，输入=实体）与投影侧（<c>LayoutProjector.DisplayName</c>，
/// 输入=物理控件）各自维护了一份 <c>IsNullOrEmpty → 占位</c> 逻辑，且占位字面量在模块内散落多处；
/// 同一对象在两条日志里可能得到不同标签。</para>
/// <para>吸收范围 = 空名判定与占位字面量；回落域由调用方声明（实体侧回落实体标识以便定位，
/// 控件侧回落 <see cref="Unnamed"/>），这是两个域的真实差异，不是第二份实现。</para>
/// </summary>
public static class DiagnosticLabel
{
    /// <summary>无名对象标签（唯一字面量）。</summary>
    public const string Unnamed = "<unnamed>";

    /// <summary>名字非空即原样返回；空/null 返回调用方声明的回落值。</summary>
    public static string Or(string? name, string fallback)
        => string.IsNullOrEmpty(name) ? fallback : name;
}
