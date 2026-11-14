#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace Common.PlaceholderFramework.Core;

/// <summary>违例种类（**封闭三类**：只由日志绑定的三个事实推出，不设第四类）。</summary>
public enum LogContractViolationKind
{
    /// <summary>模板缺失：msgId 未登记 ⇒ 该条业务消息零输出（比字段未绑定更严重）。</summary>
    TemplateMissing,

    /// <summary>字段未绑定：模板要求、调用点未提供 ⇒ 该行存在但字段值不可信。</summary>
    PlaceholderUnbound,

    /// <summary>
    /// 字段未引用：调用点提供、模板未写占位符 ⇒ 该字段在绑定期即被丢弃（调用方以为写进去了）。
    /// <para>模板若要保留「恒定随行但故意不渲染」的字段，必须在消息定义的 <c>carried</c> 节点逐字段声明；
    /// 未声明的一律按本类登记，不存在默认放过。</para>
    /// </summary>
    PayloadUnused,
}

/// <summary>一条日志契约违例（键 = 种类 + keyPrefix + msgId + 未绑定集）。</summary>
public sealed class LogContractViolation
{
    private int _occurrences;

    /// <summary>违例种类。</summary>
    public LogContractViolationKind Kind { get; init; }

    /// <summary>消息键。</summary>
    public string MsgId { get; init; } = string.Empty;

    /// <summary>日志模块前缀（同一 msgId 在不同模块可以各自登记）。</summary>
    public string KeyPrefix { get; init; } = string.Empty;

    /// <summary>模板要求但载荷未提供的占位符名（模板缺失时为空）。</summary>
    public IReadOnlyList<string> Unbound { get; init; } = Array.Empty<string>();

    /// <summary>载荷提供但模板未引用的键（仅作定位参考，不单独构成违例）。</summary>
    public IReadOnlyList<string> Unused { get; init; } = Array.Empty<string>();

    /// <summary>首次出现时的调用点（`类型.方法() [程序集] in 文件:行`；只由 <see cref="LogContractViolations.Register"/> 写一次）。</summary>
    public string CallSite { get; internal set; } = string.Empty;

    /// <summary>同一违例键被观察到的次数（单调递增，唯一写者是 <see cref="LogContractViolations.Register"/>）。</summary>
    public int Occurrences => Volatile.Read(ref _occurrences);

    internal int Increment() => Interlocked.Increment(ref _occurrences);

    /// <summary>稳定单行描述（异常消息与快照共用）。</summary>
    public string Describe()
        => $"{Kind} msgId='{MsgId}' keyPrefix='{KeyPrefix}'"
           + (Unbound.Count == 0 ? string.Empty : $" unbound=[{string.Join(",", Unbound)}]")
           + (Unused.Count == 0 ? string.Empty : $" unused=[{string.Join(",", Unused)}]")
           + $" occurrences={Occurrences} site={CallSite}";
}

/// <summary>
/// 日志契约违例的**唯一登记处**（可失败判据的载体）。
/// <para>为什么必须有它：未绑定占位符此前只是"渲染成 {x:unbound} + 一条 WARN"，没有任何可判红的出口，
/// 于是「日志看起来完整、字段全空」可以长期存在（2026-11-14 实证）；同一时期「调用方给了、模板没写占位符」
/// 只打一条 INFO，字段静默消失且无人知晓。本类把三个事实
/// （模板缺失 / 字段未绑定 / 字段未引用）登记为**可计数、可断言**的违例，并提供 <see cref="AssertClean"/>：
/// 任何门禁/测试调用它即失败，脚本也可按 <see cref="Marker"/> 直接判红。</para>
/// <para>为什么不存"键名清单"：行内容**只**来自 <see cref="Register"/> 收到的绑定结果
/// （msgId / 未绑定集 / 未使用集），本类不维护任何手写词表，因此不会与模板文件漂移成第二份清单。</para>
/// </summary>
public static class LogContractViolations
{
    /// <summary>稳定可 grep 的判红锚：任何违例行正文都含该串，脚本按它计数即可判红。</summary>
    public const string Marker = "log-contract.violation";

    private static readonly ConcurrentDictionary<string, LogContractViolation> _rows =
        new(StringComparer.Ordinal);

    private static int _total;

    /// <summary>累计违例**次数**（每次 Register +1，含重复；脚本判红用 value&gt;0）。</summary>
    public static int Total => Volatile.Read(ref _total);

    /// <summary>不同违例**键**数（去重后；用于"每键一次"的告警节流）。</summary>
    public static int Count => _rows.Count;

    /// <summary>
    /// 登记一次违例。唯一写者：所有计数都在此递增。
    /// </summary>
    /// <returns>该违例键的累计出现次数；<c>1</c> = 首次（调用方据此只打一条 ERROR，避免启动期刷屏）。</returns>
    public static int Register(
        LogContractViolationKind kind,
        string msgId,
        string keyPrefix,
        IReadOnlyList<string>? unbound,
        IReadOnlyList<string>? unused,
        Func<string>? callSiteFactory = null)
    {
        var unboundKeys = Normalize(unbound);
        var unusedKeys = Normalize(unused);

        var key = string.Concat(
            kind.ToString(), "|", keyPrefix, "|", msgId, "|",
            string.Join(",", unboundKeys), "|", string.Join(",", unusedKeys));

        var row = _rows.GetOrAdd(key, _ => new LogContractViolation
        {
            Kind = kind,
            MsgId = msgId,
            KeyPrefix = keyPrefix,
            Unbound = unboundKeys,
            Unused = unusedKeys,
        });

        var occurrences = row.Increment();
        Interlocked.Increment(ref _total);

        // 调用点回溯只在首现时付一次代价（StackTrace 不便宜）。
        if (occurrences == 1 && callSiteFactory is not null) row.CallSite = callSiteFactory();
        return occurrences;
    }

    /// <summary>当前快照（按种类、msgId 排序，便于逐行比对）。</summary>
    public static IReadOnlyList<LogContractViolation> Snapshot()
        => _rows.Values
            .OrderBy(row => row.Kind)
            .ThenBy(row => row.MsgId, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// 可失败判据：存在任何违例即抛 <see cref="LogContractViolationException"/>。
    /// <para>供门禁/测试在进程内或启动完成后调用；日志子系统自身不替业务决定是否中断运行。</para>
    /// </summary>
    /// <param name="context">调用场景（写进异常消息，便于定位是谁在断言）。</param>
    public static void AssertClean(string context)
    {
        if (Total == 0) return;

        var snapshot = Snapshot();
        var text = new StringBuilder();
        text.Append(context).Append("：日志契约违例 ").Append(Total)
            .Append(" 次 / ").Append(snapshot.Count).Append(" 键")
            .Append("（脚本可按 '").Append(Marker).Append("' 判红）");
        foreach (var row in snapshot) text.Append('\n').Append("  - ").Append(row.Describe());
        throw new LogContractViolationException(text.ToString(), snapshot);
    }

    /// <summary>清空登记（仅测试/重置用；运行期不清，累计值用于判红）。</summary>
    public static void Reset()
    {
        _rows.Clear();
        Interlocked.Exchange(ref _total, 0);
    }

    private static IReadOnlyList<string> Normalize(IReadOnlyList<string>? keys)
    {
        if (keys is null || keys.Count == 0) return Array.Empty<string>();
        return keys.Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal).ToArray();
    }
}

/// <summary>日志契约违例（<see cref="LogContractViolations.AssertClean"/> 抛出）。</summary>
public sealed class LogContractViolationException : Exception
{
    /// <summary>断言时的违例快照。</summary>
    public IReadOnlyList<LogContractViolation> Violations { get; }

    /// <summary>构造。</summary>
    /// <param name="message">含逐行违例说明的消息。</param>
    /// <param name="violations">违例快照。</param>
    public LogContractViolationException(string message, IReadOnlyList<LogContractViolation> violations)
        : base(message)
        => Violations = violations;
}
