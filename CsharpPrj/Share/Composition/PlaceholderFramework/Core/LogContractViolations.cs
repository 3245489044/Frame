#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Common.Diagnostics;

namespace Common.PlaceholderFramework.Core;

/// <summary>违例种类（**封闭四类**：模板/绑定/字段/登记合法性；新增须有对应结构事实）。</summary>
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

    /// <summary>登记非法：角色/级别组合不合法（如 <c>fact.detail + Info</c>）⇒ 登记即拒绝发射。</summary>
    RoleLevelConflict,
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

    /// <summary>有界载荷样本（模板缺失/未绑定时保留“丢了什么”，供台账按引用取回）。</summary>
    public string? PayloadSample { get; internal set; }

    /// <summary>登记合法性违例的稳定原因码（仅 <see cref="LogContractViolationKind.RoleLevelConflict"/> 使用）。</summary>
    public string? Detail { get; internal set; }

    /// <summary>同一违例键被观察到的次数（单调递增，唯一写者是 <see cref="LogContractViolations.Register"/>）。</summary>
    public int Occurrences => Volatile.Read(ref _occurrences);

    internal int Increment() => Interlocked.Increment(ref _occurrences);

    /// <summary>稳定单行描述（异常消息与快照共用）。</summary>
    public string Describe()
        => $"{Kind} msgId='{MsgId}' keyPrefix='{KeyPrefix}'"
           + (Unbound.Count == 0 ? string.Empty : $" unbound=[{string.Join(",", Unbound)}]")
           + (Unused.Count == 0 ? string.Empty : $" unused=[{string.Join(",", Unused)}]")
           + (string.IsNullOrEmpty(Detail) ? string.Empty : $" detail={Detail}")
           + (string.IsNullOrEmpty(PayloadSample) ? string.Empty : $" sample=[{PayloadSample}]")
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
/// <para>cross-ref（D8 正交登记，不合并）：<c>DataCenter.Slice.SliceDiagnostics</c> 复用同一「首现 + 周期汇总 +
/// 退出钩子」骨架，但输入域不相交（日志模板契约 vs 切片捕获失败）、聚合键/阈值/出口不同、无共用参数面；
/// 合并会引入跨所有权依赖链且不消除任何第二真值。</para>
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
        Func<string>? callSiteFactory = null,
        string? payloadSample = null,
        string? detail = null)
    {
        var unboundKeys = Normalize(unbound);
        var unusedKeys = Normalize(unused);

        var key = string.Concat(
            kind.ToString(), "|", keyPrefix, "|", msgId, "|",
            string.Join(",", unboundKeys), "|", string.Join(",", unusedKeys), "|", detail ?? string.Empty);

        var row = _rows.GetOrAdd(key, _ => new LogContractViolation
        {
            Kind = kind,
            MsgId = msgId,
            KeyPrefix = keyPrefix,
            Unbound = unboundKeys,
            Unused = unusedKeys,
            Detail = detail,
        });

        if (row.PayloadSample is null && !string.IsNullOrEmpty(payloadSample))
        {
            row.PayloadSample = payloadSample.Length <= 512 ? payloadSample : payloadSample[..512] + "…";
        }

        var occurrences = row.Increment();
        Interlocked.Increment(ref _total);

        // 调用点回溯只在首现时付一次代价（StackTrace 不便宜）。
        if (occurrences == 1 && callSiteFactory is not null) row.CallSite = callSiteFactory();
        ScheduleSummary();
        return occurrences;
    }

    /// <summary>当前快照（按种类、msgId 排序，便于逐行比对）。</summary>
    public static IReadOnlyList<LogContractViolation> Snapshot()
        => _rows.Values
            .OrderBy(row => row.Kind)
            .ThenBy(row => row.MsgId, StringComparer.Ordinal)
            .ToArray();

    private static System.Threading.Timer? _summaryTimer;
    private static int _summaryScheduled;
    private static string _lastFlushedSignature = string.Empty;

    /// <summary>
    /// 启动末尾/周期汇总：把逐键 WARN 收敛为一条台账行，保留可 grep 的 <see cref="Marker"/>。
    /// 为什么不在每次 Register 时打印：一条模板缺失会把业务正文整条吞掉，却只留下十几条
    /// “模板缺失”噪声；汇总行让“丢了什么”集中可查（样本按 msgId 列出）。
    /// <para>
    /// 去重口径 = **键集合变化**（不是出现次数变化）：同一键重复只会推高 occurrences，
    /// 旧实现每次都把整张总账重打一遍（2026-11-30 一次启动打了 5 遍）。
    /// </para>
    /// </summary>
    public static void FlushSummary() => FlushSummary(force: false);

    /// <summary>
    /// 汇总实现。<paramref name="force"/>=true 时忽略「键集合未变化」的去重（进程退出/收尾自检用），
    /// 保证最后一次观测到的计数一定落盘，而不是停在首次汇总的快照上。
    /// </summary>
    public static void FlushSummary(bool force)
    {
        var rows = Snapshot();
        if (rows.Count == 0) return;

        var signature = string.Join(";", rows.Select(row =>
                row.Kind + ":" + row.KeyPrefix + ":" + row.MsgId + ":"
                + string.Join("/", row.Unbound.OrderBy(field => field, StringComparer.Ordinal)) + ":"
                + string.Join("/", row.Unused.OrderBy(field => field, StringComparer.Ordinal)) + ":"
                + row.Detail)
            .OrderBy(identity => identity, StringComparer.Ordinal));
        var unchanged = string.Equals(
            signature, Volatile.Read(ref _lastFlushedSignature), StringComparison.Ordinal);
        if (unchanged && !force) return;

        Volatile.Write(ref _lastFlushedSignature, signature);

        var total = Total;
        var builder = new StringBuilder();
        builder.Append('[').Append(Marker).Append("] summary: keys=")
            .Append(rows.Count).Append(", occurrences=").Append(total);

        if (unchanged)
        {
            // 重复 force/退出 flush 只更新总计数，不重复长键表；完整明细仍在 Snapshot()/AssertClean。
            builder.Append(", changed=false, detail=use-snapshot");
            LogRepository.Write("WARN", "System", "LogContract", builder.ToString(), msgId: null,
                collapseKey: $"{Marker}|summary");
            LogConsistencyViolations.FlushSummary();
            return;
        }

        // 全量可枚举（2026-11-30）：旧实现 Take(8) 使 14 键中 6 键的 msgId 永远不可见，
        // 现场无法回答「还坏了哪些」。现按上界列全，超出部分显式给出差额与 artifact 提示。
        const int MaxSummaryKeys = 64;
        var keysText = string.Join("; ", rows.Take(MaxSummaryKeys).Select(row =>
        {
            var fields = row.Unbound.Count == 0 ? string.Empty : $" unbound={string.Join("/", row.Unbound)}";
            var unused = row.Unused.Count == 0 ? string.Empty : $" unused={string.Join("/", row.Unused)}";
            var detail = string.IsNullOrEmpty(row.Detail) ? string.Empty : $" detail={row.Detail}";
            return $"{row.Kind}:{row.MsgId}{fields}{unused}{detail}:x{row.Occurrences}";
        }));
        if (rows.Count > MaxSummaryKeys)
            keysText += $"…(+{rows.Count - MaxSummaryKeys} keys，按 '{Marker}' 在档案逐条查回)";
        // 单行预算：超长时显式截断（保留前段可枚举面，其余按 Marker 查档案），不让一条汇总爆掉通道。
        const int MaxSummaryChars = 800;
        if (keysText.Length > MaxSummaryChars)
            keysText = keysText.Substring(0, MaxSummaryChars) + $"…[truncated keys chars={keysText.Length}]";
        builder.Append(", keys=[").Append(keysText).Append(']');

        LogRepository.Write("WARN", "System", "LogContract", builder.ToString(), msgId: null,
            collapseKey: $"{Marker}|summary");

        LogConsistencyViolations.FlushSummary();
    }

    private static void ScheduleSummary()
    {
        // 首次登记后 5s 汇总一次；新违例到来时重新计时（同一进程不在主流程刷屏）。
        if (Interlocked.Exchange(ref _summaryScheduled, 1) == 1)
        {
            _summaryTimer?.Change(5000, Timeout.Infinite);
            return;
        }

        _summaryTimer = new System.Threading.Timer(_ => FlushSummary(), null, 5000, Timeout.Infinite);
        // 退出前强制落一次最终账（byte 级计数不再停在首次汇总）。
        AppDomain.CurrentDomain.ProcessExit += static (_, _) => FlushSummary(force: true);
    }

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
        Volatile.Write(ref _lastFlushedSignature, string.Empty);
        Interlocked.Exchange(ref _summaryScheduled, 0);
        _summaryTimer?.Dispose();
        _summaryTimer = null;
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
