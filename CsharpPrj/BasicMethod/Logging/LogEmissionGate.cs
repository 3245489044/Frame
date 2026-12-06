using System;
using System.Collections.Generic;
using System.Threading;

namespace Common.Diagnostics;

/// <summary>
/// 日志发射闸（**限频/去重的唯一实现**）：把「同一 key 在窗口内最多打 N 条 / 变化才打 / 每作用域只打一次」
/// 从各发射点手写 <c>HashSet</c>/<c>volatile long</c>/自有窗口逻辑收敛为一个进程级实现。
/// <para>判据（可复算）：<see cref="ShouldEmit(string,int,int)"/> / <see cref="ShouldEmitChanged"/> /
/// <see cref="ShouldEmitOnce"/> 均为纯结构判定（key + 窗口 + 上限 + 指纹 + 作用域），不读执行者叙述；
/// <see cref="ConsumeSuppressed"/> 给出窗口内被折叠的真实条数，使「首见一条 + 计数」不丢发生量
/// （对齐 NoSilentOutlet：不静默省略）。</para>
/// <para>有界：key 数达上限整表清空，仅影响计数起点，不丢事件（事件仍逐条入档）。</para>
/// <para>职责边界：本类只决定「要不要调用日志门面」，不控制台打印、不改级别、不落盘；
/// 显示层折叠仍由 <see cref="LogCollapser"/> 单源承担。</para>
/// </summary>
public static class LogEmissionGate
{
    /// <summary>受控桶上限（有界；超限整表清空）。</summary>
    public const int Capacity = 1024;

    /// <summary>作用域表上限（有界；超限整表清空，仅重置一次性起点）。</summary>
    public const int ScopeCapacity = 256;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, WindowState> States = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<string>> ScopeKeys = new(StringComparer.Ordinal);
    private static long _suppressedTotal;
    private static long _capacityClears;
    private static long _scopeClears;

    /// <summary>累计被本闸抑制的发射次数（口径含窗口折叠与作用域一次性重复）。</summary>
    public static long SuppressedTotal => Interlocked.Read(ref _suppressedTotal);

    /// <summary>因作用域表达上限而整表清空的次数（判据：正常负载下 = 0；非 0 说明作用域无界，如把时间戳拼进了作用域）。</summary>
    public static long ScopeClears => Interlocked.Read(ref _scopeClears);

    /// <summary>
    /// 因受控桶达上限而整表清空的次数（判据：正常负载下 = 0）。
    /// 清空只重置窗口起点，不丢事件；但清空次数非 0 说明 key 空间无界（多半是把 bounds/时间戳放进了 key）。
    /// </summary>
    public static long CapacityClears => Interlocked.Read(ref _capacityClears);

    /// <summary>
    /// 是否允许发射（**周期打印禁令**：声明了窗口的键不再按墙钟重置，改成「首 N 条之后永久抑制」）。
    /// <para>禁令口径：任何「载荷未变、仅因时间窗口到期」的重复发射都必须消失；被压下的条数仍逐条计入
    /// <see cref="SuppressedTotal"/>，保证 NoSilentOutlet（发生量可见）。</para>
    /// </summary>
    /// <param name="key">受控键（建议 <c>{msgId}|{scope}|{subject}</c>；禁把时间戳/bounds 等易变值放进 key）。</param>
    /// <param name="windowMs">仅作「是否启用一次性限流」的开关（&gt;0 启用首 N 条；≤0 不限频）。</param>
    /// <param name="maxPerWindow">该键终生最多发射条数（默认 1）。</param>
    public static bool ShouldEmit(string key, int windowMs, int maxPerWindow = 1)
    {
        if (string.IsNullOrEmpty(key) || windowMs <= 0 || maxPerWindow <= 0) return true;

        lock (Gate)
        {
            if (States.TryGetValue(key, out var state))
            {
                if (state.Emitted >= maxPerWindow)
                {
                    state.Suppressed++;
                    Interlocked.Increment(ref _suppressedTotal);
                    return false;
                }

                state.Emitted++;
                return true;
            }

            if (States.Count >= Capacity)
            {
                States.Clear();
                Interlocked.Increment(ref _capacityClears);
            }

            States[key] = new WindowState { WindowStart = Environment.TickCount64, Emitted = 1 };
            return true;
        }
    }

    /// <summary>
    /// 带「本条必发」的窗口判定：<paramref name="force"/>=true 表示该事实本次必须在日志里可见
    /// （首 N 帧 / 慢帧 / 变化），本条放行**并把窗口起点重置到本次**——「刚发过」就是下一次兜底的新锚点。
    /// <para>调用点因此不必再自持 <c>_lastXxxLogMs</c> 与 <c>now - last &gt;= 窗口</c> 的比较。</para>
    /// </summary>
    /// <param name="key">受控键。</param>
    /// <param name="windowMs">兜底窗口毫秒（≤0 视作不限频）。</param>
    /// <param name="maxPerWindow">窗口内最多发射条数（默认 1）。</param>
    /// <param name="force">true ⇒ 本条必发。</param>
    public static bool ShouldEmit(string key, int windowMs, int maxPerWindow, bool force)
    {
        if (string.IsNullOrEmpty(key) || windowMs <= 0 || maxPerWindow <= 0) return true;
        if (!force) return ShouldEmit(key, windowMs, maxPerWindow);

        // 周期打印禁令：force 只放宽到「该键终生 maxPerWindow 条」，不再重置窗口（禁止逐拍重复）。
        if (States.TryGetValue(key, out var state))
        {
            if (state.Emitted >= maxPerWindow)
            {
                state.Suppressed++;
                Interlocked.Increment(ref _suppressedTotal);
                return false;
            }

            state.Emitted++;
            return true;
        }

        if (States.Count >= Capacity)
        {
            States.Clear();
            Interlocked.Increment(ref _capacityClears);
        }

        States[key] = new WindowState { WindowStart = Environment.TickCount64, Emitted = 1 };
        return true;
    }

    /// <summary>
    /// 「变化必发 + 窗口兜底」的唯一实现：指纹与该键上次放行的指纹不同 ⇒ 必发；
    /// 相同 ⇒ 按窗口兜底（<paramref name="windowMs"/> ≤ 0 ⇒ 纯「变化才发」，无兜底）。
    /// <para>所有放行都把窗口起点重置到本次，因此节流状态（上次指纹 / 上次放行时刻）只存在于本闸，
    /// 调用点不再自持签名比较或时间戳字段。</para>
    /// </summary>
    /// <param name="key">受控键。</param>
    /// <param name="fingerprint">内容指纹（null = 无指纹，退化为纯窗口判定）。</param>
    /// <param name="windowMs">兜底窗口毫秒（≤0 ⇒ 无兜底）。</param>
    /// <param name="force">true ⇒ 本条必发（并记下本次指纹）。</param>
    /// <param name="minIntervalMs">
    /// 变化分支也必须守住的最小间隔（≤0 ⇒ 变化即发）。用于「状态逐帧来回跳」的帧驱动事实：
    /// 这类键的变化是测量噪声，不是新结论；被压下的变化仍计入抑制数（<see cref="ConsumeSuppressed"/>）。
    /// </param>
    public static bool ShouldEmitChanged(string key, string? fingerprint, int windowMs, bool force = false, int minIntervalMs = 0)
        => ShouldEmitChanged(key, fingerprint, windowMs, force, minIntervalMs, out _, out _);

    /// <summary>
    /// 同 <see cref="ShouldEmitChanged(string,string?,int,bool,int)"/>，放行时取出本键自上次放行后的抑制数。
    /// 未放行时 <paramref name="suppressed"/> 为 0，计数继续累计；调用方不得在提前返回时消费它。
    /// </summary>
    public static bool ShouldEmitChanged(
        string key, string? fingerprint, int windowMs, bool force, int minIntervalMs, out long suppressed)
        => ShouldEmitChanged(key, fingerprint, windowMs, force, minIntervalMs, out suppressed, out _);

    /// <summary>
    /// 同 <see cref="ShouldEmitChanged(string,string?,int,bool,int)"/>，并给出本次放行是「形状变化」还是「心跳兜底」。
    /// <para><paramref name="changed"/>=true 仅当放行由新指纹（或 force）触发；心跳放行与抑制均为 false。
    /// 调用方据此注入 <c>__changed</c>，不再自持第二本指纹账（SingleImplementation）。</para>
    /// </summary>
    public static bool ShouldEmitChanged(
        string key, string? fingerprint, int windowMs, bool force, int minIntervalMs,
        out long suppressed, out bool changed)
    {
        suppressed = 0;
        changed = false;
        if (string.IsNullOrEmpty(key)) { changed = true; return true; }

        // 周期打印禁令：心跳兜底一律关闭（windowMs 只作兼容参数，不再按时钟重复）。
        windowMs = 0;

        var now = Environment.TickCount64;
        lock (Gate)
        {
            if (!States.TryGetValue(key, out var state))
            {
                if (States.Count >= Capacity)
                {
                    States.Clear();
                    Interlocked.Increment(ref _capacityClears);
                }

                States[key] = new WindowState { WindowStart = now, Emitted = 1, Fingerprint = fingerprint };
                changed = true;
                return true;
            }

            if (force || !string.Equals(state.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                // Fingerprint 只记录“已放行”的状态；被最小间隔压下的新状态保留为待发差异，
                // 否则下一次相同状态会被误判为未变化，windowMs=0 时可能永久丢失状态迁移。
                if (!force && minIntervalMs > 0 && now - state.WindowStart < minIntervalMs)
                {
                    state.Suppressed++;
                    Interlocked.Increment(ref _suppressedTotal);
                    return false;
                }

                state.Fingerprint = fingerprint;
                state.WindowStart = now;
                state.Emitted = 1;
                suppressed = TakeSuppressed(state);
                changed = true;
                return true;
            }

            if (windowMs > 0 && now - state.WindowStart >= windowMs)
            {
                state.WindowStart = now;
                state.Emitted = 1;
                suppressed = TakeSuppressed(state);
                return true;
            }

            state.Suppressed++;
            Interlocked.Increment(ref _suppressedTotal);
            return false;
        }
    }

    /// <summary>
    /// 作用域一次性：同一 (<paramref name="scope"/>, <paramref name="key"/>) 只放行一次。
    /// <para>作用域释放（<see cref="ReleaseScope"/>）后回收 ⇒「重新挂载 = 新的一次性起点」，
    /// 与手写布尔标志「新实例即新标志」等价；调用点不再自持 <c>*Reported</c> 字段。</para>
    /// <para>键空间 = 作用域 × 事实码，两者都由调用方受控 ⇒ 有界（见 <see cref="ScopeCapacity"/>）。</para>
    /// </summary>
    /// <param name="scope">作用域键（一次生命周期一个；禁把时间戳拼进来）。</param>
    /// <param name="key">事实码（同一作用域内的受控键）。</param>
    public static bool ShouldEmitOnce(string scope, string key)
    {
        if (string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(key)) return true;

        lock (Gate)
        {
            if (!ScopeKeys.TryGetValue(scope, out var emitted))
            {
                if (ScopeKeys.Count >= ScopeCapacity)
                {
                    ScopeKeys.Clear();
                    Interlocked.Increment(ref _scopeClears);
                }

                emitted = new HashSet<string>(StringComparer.Ordinal);
                ScopeKeys[scope] = emitted;
            }

            if (emitted.Add(key)) return true;
            Interlocked.Increment(ref _suppressedTotal);
            return false;
        }
    }

    /// <summary>释放作用域的一次性状态（作用域销毁时调用；重挂同一作用域即可再报一次）。</summary>
    /// <param name="scope">作用域键（空 ⇒ 无操作）。</param>
    public static void ReleaseScope(string scope)
    {
        if (string.IsNullOrEmpty(scope)) return;
        lock (Gate) ScopeKeys.Remove(scope);
    }

    /// <summary>
    /// 记一次外部抑制（唯一抑制账本的唯一入口）：显示层折叠/内容去重等旁路抑制也并入同一账，
    /// 避免「抑制条数」出现第二本账（<c>Strategy.SingleImplementation</c>）。
    /// </summary>
    public static void NoteSuppressed() => Interlocked.Increment(ref _suppressedTotal);

    /// <summary>取走并清零该 key 的抑制计数（用于「首见一条 + 折叠 N 条」汇总行）。</summary>
    public static long ConsumeSuppressed(string key)
    {
        if (string.IsNullOrEmpty(key)) return 0;
        lock (Gate)
        {
            if (!States.TryGetValue(key, out var state)) return 0;
            return TakeSuppressed(state);
        }
    }

    /// <summary>活跃结论集合的差异：进入的码（新增）与退出的码（消失）。</summary>
    public readonly record struct CodeSetDelta(IReadOnlyList<string> Added, IReadOnlyList<string> Removed)
    {
        public static CodeSetDelta Empty { get; } = new(Array.Empty<string>(), Array.Empty<string>());

        public bool HasChange => Added.Count > 0 || Removed.Count > 0;
    }

    /// <summary>
    /// 「活跃结论集合」判定：对每个 <paramref name="key"/> 保存**当前活跃码集合**，而不是单个指纹。
    /// <para>为什么需要它：同一 subject 上的两个结论交替出现（<c>{A,B}→{B}→{A,B}</c>）时，
    /// 单值指纹每次都算「形状变化」⇒ 同一原文被反复落盘。<see cref="ShouldEmitChangedSet"/>
    /// 把「进入/退出」表达为集合差异，A 的重新进入不再被误判为新事实（且仍受最小间隔约束）。</para>
    /// <para>与 <see cref="ShouldEmitChanged"/> 同族：状态（上次码集合 / 上次放行时刻）只存在于本闸；
    /// 调用点只提交本次活跃码，不自行比较。</para>
    /// </summary>
    /// <param name="key">受控键（建议 <c>{msgId}|{scope}</c>；禁把时间戳/bounds 放进 key）。</param>
    /// <param name="codes">本次活跃码集合（空集合是合法状态，表示「无结论」，不得用 null 表示未知）。</param>
    /// <param name="windowMs">未变化时的兜底窗口（≤0 ⇒ 无心跳兜底）。</param>
    /// <param name="force">true ⇒ 本条必发（并记下本次集合）。</param>
    /// <param name="minIntervalMs">变化分支也必须守住的最小间隔（≤0 ⇒ 变化即发）；被压下的变化计入抑制数。</param>
    /// <param name="delta">放行时给出集合差异；未放行 ⇒ <see cref="CodeSetDelta.Empty"/>。</param>
    public static bool ShouldEmitChangedSet(
        string key,
        IReadOnlyList<string>? codes,
        int windowMs,
        bool force,
        int minIntervalMs,
        out CodeSetDelta delta)
    {
        delta = CodeSetDelta.Empty;
        if (string.IsNullOrEmpty(key)) return true;

        // 周期打印禁令：集合未变化时不再按窗口兜底重复发射。
        windowMs = 0;

        var now = Environment.TickCount64;
        var current = NormalizeCodes(codes);

        lock (Gate)
        {
            if (!States.TryGetValue(key, out var state))
            {
                if (States.Count >= Capacity)
                {
                    States.Clear();
                    Interlocked.Increment(ref _capacityClears);
                }

                States[key] = new WindowState
                {
                    WindowStart = now,
                    Emitted = 1,
                    Fingerprint = FingerprintOf(current),
                    Codes = current,
                };
                delta = new CodeSetDelta(current, Array.Empty<string>());
                return true;
            }

            var previous = state.Codes ?? Array.Empty<string>();
            var added = Difference(current, previous);
            var removed = Difference(previous, current);
            var changed = added.Count > 0 || removed.Count > 0;

            if (force || changed)
            {
                if (!force && minIntervalMs > 0 && now - state.WindowStart < minIntervalMs)
                {
                    state.Fingerprint = FingerprintOf(current);
                    state.Codes = current;
                    state.Suppressed++;
                    Interlocked.Increment(ref _suppressedTotal);
                    return false;
                }

                state.Fingerprint = FingerprintOf(current);
                state.Codes = current;
                state.WindowStart = now;
                state.Emitted = 1;
                delta = new CodeSetDelta(added, removed);
                return true;
            }

            if (windowMs > 0 && now - state.WindowStart >= windowMs)
            {
                state.WindowStart = now;
                state.Emitted = 1;
                return true;
            }

            state.Suppressed++;
            Interlocked.Increment(ref _suppressedTotal);
            return false;
        }
    }

    private static string[] NormalizeCodes(IReadOnlyList<string>? codes)
    {
        if (codes is null || codes.Count == 0) return Array.Empty<string>();

        var set = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var code in codes)
        {
            if (!string.IsNullOrWhiteSpace(code)) set.Add(code);
        }

        return set.Count == 0 ? Array.Empty<string>() : new List<string>(set).ToArray();
    }

    private static string FingerprintOf(string[] codes)
        => codes.Length == 0 ? string.Empty : string.Join("\u001f", codes);

    private static List<string> Difference(string[] left, string[] right)
    {
        if (left.Length == 0) return new List<string>();
        var rightSet = new HashSet<string>(right, StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var item in left)
        {
            if (!rightSet.Contains(item)) result.Add(item);
        }

        return result;
    }

    /// <summary>清空全部窗口、作用域与计数（测试/批次边界）。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            States.Clear();
            ScopeKeys.Clear();
        }
        Interlocked.Exchange(ref _suppressedTotal, 0);
        Interlocked.Exchange(ref _capacityClears, 0);
        Interlocked.Exchange(ref _scopeClears, 0);
    }

    private static long TakeSuppressed(WindowState state)
    {
        var value = state.Suppressed;
        state.Suppressed = 0;
        return value;
    }

    private sealed class WindowState
    {
        public long WindowStart;

        public int Emitted;

        public long Suppressed;

        public string? Fingerprint;

        /// <summary>上次放行时的活跃码集合（仅 <see cref="ShouldEmitChangedSet"/> 使用）。</summary>
        public string[]? Codes;
    }
}
