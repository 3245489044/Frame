#nullable enable

using System.Collections.Concurrent;
using System.Collections.Generic;
using Common.Diagnostics;

namespace Common.PlaceholderFramework.Core;

/// <summary>一条事实的台账快照（明细行唯一写者；汇总/诊断只读此快照）。</summary>
public sealed record LogFactLedgerEntry(
    string MsgId, string Subject, long Emitted, long Suppressed, DateTime FirstUtc, DateTime LastUtc);

/// <summary>
/// 事实声明 → 发射行为的**唯一接线层**：把词表里的 <c>role/factKey/dedup</c> 变成运行期判据。
/// <para>为什么不新增声明文件：事实身份字段已在 <see cref="LogMessageDef"/> 的每模块词表里声明
/// （<c>role/factKey/summaryOf/dedup</c>）；再造一份 <c>LogFacts.psd1</c> 会让同一事实有两个写点
/// （Strategy.SingleImplementation）。本类只做「读声明 + 调唯一闸 + 记台账」。</para>
/// <para>执行原语仍是 <see cref="LogEmissionGate"/>（限频/去重的唯一实现）；本类不持有窗口算法。</para>
/// </summary>
public static class LogFactPolicy
{
    /// <summary>shadow = 只记账不抑制；enforce = 按声明抑制（缺省）。</summary>
    public const string ModeEnvironmentVariable = "WF_LOG_FACT_MODE";

    /// <summary>台账容量（有界；超限整表清空，仅重置统计起点）。</summary>
    public const int Capacity = 1024;

    private sealed class LedgerEntry
    {
        public long Emitted;
        public long Suppressed;
        public DateTime FirstUtc = DateTime.UtcNow;
        public DateTime LastUtc = DateTime.UtcNow;
    }

    private static readonly object LedgerGate = new();
    private static readonly Dictionary<string, LedgerEntry> Ledger = new(StringComparer.Ordinal);
    private static long _emittedTotal;
    private static long _factSuppressed;

    /// <summary>
    /// 累计抑制总数（**唯一抑制账本** = <see cref="LogEmissionGate.SuppressedTotal"/>）：
    /// 口径含「声明压下 + 窗口限频 + 作用域一次性 + 显示层折叠 + 内容去重」。
    /// </summary>
    public static long TotalSuppressed => LogEmissionGate.SuppressedTotal;

    /// <summary>
    /// 仅由**事实声明**（<c>dedup</c>）压下的条数。
    /// <para>与 <see cref="TotalSuppressed"/> 分账：过去同名 <c>SuppressedTotal</c> 实指总抑制，
    /// 调用方按「被事实声明压下」解释 ⇒ 名实不符（2026-12-03 分析 E5）。两账独立、总账 = 分账 + 旁路。</para>
    /// </summary>
    public static long FactSuppressedTotal => Interlocked.Read(ref _factSuppressed);

    /// <summary>累计按事实声明放行的条数。</summary>
    public static long EmittedTotal => Interlocked.Read(ref _emittedTotal);

    /// <summary>当前模式：shadow 只记账；其余值一律按 enforce 处理。</summary>
    public static bool IsShadow
        => string.Equals(
            Environment.GetEnvironmentVariable(ModeEnvironmentVariable), "shadow", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 事实级发射判定：未声明 <c>dedup</c> ⇒ 直接放行（零行为变化，兼容存量键）。
    /// <para>判据载体 = 声明字段 + 载荷字段值（结构事实）；不读正文、不读执行者叙述。</para>
    /// </summary>
    public static bool ShouldEmit(
        LogMessageDef def,
        string keyPrefix,
        string msgId,
        IReadOnlyDictionary<string, object?>? raw,
        out long suppressed)
    {
        suppressed = 0;
        if (def.Dedup is not { Fields.Count: > 0 } dedup) return true;

        var subject = LogValueText.SubjectOf(dedup.Fields, raw);
        var key = LogFactKey.Of(keyPrefix, msgId, subject);

        bool emit;
        if (dedup.WindowMs <= 0)
        {
            emit = LogEmissionGate.ShouldEmitOnce(keyPrefix + LogFactKey.Separator + msgId, subject);
        }
        else
        {
            emit = LogEmissionGate.ShouldEmit(key, dedup.WindowMs, 1);
            if (emit) suppressed = LogEmissionGate.ConsumeSuppressed(key);
        }

        // 计数口径：每次未放行即记 1 条（抑制数不丢）；放行时不再把已记过的抑制量二次累加。
        Record(msgId, subject, emit, emit ? 0 : 1);
        if (!emit)
        {
            // 抑制计数由发射闸单源记账（LogEmissionGate.SuppressedTotal）；
            // 本类只另记「声明压下」分账（FactSuppressedTotal），不写第二本总账。
            Interlocked.Increment(ref _factSuppressed);
            return IsShadow;
        }

        Interlocked.Increment(ref _emittedTotal);
        return true;
    }

    /// <summary>
    /// 记一次「已发射」（供不经 <see cref="ShouldEmit"/> 的发射点共用：聚合行、未被声明压制的消息）。
    /// <para>为什么必须公开：聚合分支在 <see cref="ShouldEmit"/> 之后（未声明 dedup ⇒ 直接放行、不留账），
    /// 若不在聚合侧补记，聚合键在台账里永远没有 <c>Emitted</c>（2026-12-03 分析 E4）。</para>
    /// </summary>
    public static void NoteEmitted(string msgId, string subject)
    {
        Record(msgId, subject, emitted: true, suppressed: 0);
        Interlocked.Increment(ref _emittedTotal);
    }

    /// <summary>
    /// 记一次「实例发生但未单独发射」（聚合路径）：明细并入窗口，最终由聚合行代表。
    /// <para>只留发生痕迹（台账条目 + LastUtc），不增加 Emitted —— 发射数仍与「日志里出现几行」对账。</para>
    /// </summary>
    public static void NoteAggregated(
        LogMessageDef def, string keyPrefix, string msgId, IReadOnlyDictionary<string, object?>? raw)
        => Record(msgId, LogValueText.SubjectOf(def.FactKeyFields, raw), emitted: false, suppressed: 0);

    /// <summary>
    /// 事实键（供折叠器按事实分桶）：未声明 <c>dedup</c> ⇒ null（保持既有「msgId + 正文」口径）。
    /// <para>折叠键 = <c>keyPrefix|msgId|subject</c>，与发射判定的 key 同源，禁第二套拼法。</para>
    /// </summary>
    public static string? CollapseKeyOf(
        LogMessageDef def, string keyPrefix, string msgId, IReadOnlyDictionary<string, object?>? raw)
    {
        if (def.Dedup is not { Fields.Count: > 0 } dedup) return null;
        return LogFactKey.Of(keyPrefix, msgId, LogValueText.SubjectOf(dedup.Fields, raw));
    }

    /// <summary>事实键（factId 派生用；无 <c>factKey</c> 声明 ⇒ null）。</summary>
    public static string? FactKeyOf(
        LogMessageDef def, string keyPrefix, string msgId, IReadOnlyDictionary<string, object?>? raw)
    {
        if (def.FactKeyFields.Count == 0) return null;
        return LogFactKey.Of(keyPrefix, msgId, LogValueText.SubjectOf(def.FactKeyFields, raw));
    }

    private static readonly object ChangedGate = new();
    private static readonly Dictionary<string, string> ChangedFingerprints = new(StringComparer.Ordinal);

    /// <summary>
    /// 变化驱动（O4）：<c>factKey</c> 只决定指纹格的主体，<c>changeFields</c> 或完整排序载荷决定内容。
    /// 未声明 <c>factKey</c> ⇒ 恒 true（无可判身份，不伪造“未变化”）；首次见到某身份 ⇒ true。
    /// </summary>
    public static bool IsChanged(
        LogMessageDef def, string keyPrefix, string msgId, IReadOnlyDictionary<string, object?>? raw)
    {
        if (def.FactKeyFields.Count == 0) return true;

        var subject = LogValueText.SubjectOf(def.FactKeyFields, raw);
        var fingerprint = ContentFingerprint(def, raw);
        var key = LogFactKey.Of(keyPrefix, msgId, subject);

        lock (ChangedGate)
        {
            if (ChangedFingerprints.TryGetValue(key, out var previous)
                && string.Equals(previous, fingerprint, StringComparison.Ordinal))
            {
                return false;
            }

            if (ChangedFingerprints.Count >= Capacity) ChangedFingerprints.Clear();
            ChangedFingerprints[key] = fingerprint;
            return true;
        }
    }

    private static string ContentFingerprint(LogMessageDef def, IReadOnlyDictionary<string, object?>? raw)
    {
        if (def.ChangeFields.Count > 0)
            return LogValueText.SubjectOf(def.ChangeFields, raw);
        if (raw is null || raw.Count == 0) return string.Empty;

        // 字典可能来自匿名对象或大小写不敏感副本；排序后再投影，避免参数声明顺序制造伪变化。
        // 时间与调用上下文不是“事实内容”，否则 elapsedMs/tickId 会让完整载荷指纹每次都不同。
        var pairs = new List<KeyValuePair<string, object?>>(raw);
        pairs.RemoveAll(static pair => IsTimingOrContextField(pair.Key));
        pairs.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
        var builder = new System.Text.StringBuilder();
        foreach (var pair in pairs)
        {
            if (builder.Length > 0) builder.Append('\u001e');
            builder.Append(pair.Key).Append('\u001f').Append(LogValueText.Of(pair.Value));
        }
        return builder.ToString();
    }

    private static bool IsTimingOrContextField(string name)
        => name.Equals("elapsedMs", StringComparison.OrdinalIgnoreCase)
           || name.Equals("durationMs", StringComparison.OrdinalIgnoreCase)
           || name.Equals("timestamp", StringComparison.OrdinalIgnoreCase)
           || name.Equals("ts", StringComparison.OrdinalIgnoreCase)
           || name.Equals("tickId", StringComparison.OrdinalIgnoreCase)
           || name.Equals("trace", StringComparison.OrdinalIgnoreCase)
           || name.Equals("spanId", StringComparison.OrdinalIgnoreCase)
           || name.Equals("opId", StringComparison.OrdinalIgnoreCase);

    /// <summary>台账快照（按 MsgId + Subject 排序；供汇总行 / 健康快照读取）。</summary>
    public static IReadOnlyCollection<LogFactLedgerEntry> Snapshot()
    {
        lock (LedgerGate)
        {
            var list = new List<LogFactLedgerEntry>(Ledger.Count);
            foreach (var pair in Ledger)
            {
                var entry = pair.Value;
                var sep = pair.Key.IndexOf('\u001f');
                var msgId = sep < 0 ? pair.Key : pair.Key[..sep];
                var subject = sep < 0 ? string.Empty : pair.Key[(sep + 1)..];
                list.Add(new LogFactLedgerEntry(
                    msgId, subject, entry.Emitted, entry.Suppressed, entry.FirstUtc, entry.LastUtc));
            }

            list.Sort(static (a, b) =>
            {
                var byId = string.CompareOrdinal(a.MsgId, b.MsgId);
                return byId != 0 ? byId : string.CompareOrdinal(a.Subject, b.Subject);
            });
            return list;
        }
    }

    /// <summary>清空台账与计数（测试/批次边界）。</summary>
    public static void Reset()
    {
        lock (LedgerGate) Ledger.Clear();
        lock (ChangedGate) ChangedFingerprints.Clear();
        Interlocked.Exchange(ref _emittedTotal, 0);
        Interlocked.Exchange(ref _factSuppressed, 0);
    }

    private static void Record(string msgId, string subject, bool emitted, long suppressed)
    {
        var now = DateTime.UtcNow;
        var key = msgId + "\u001f" + subject;
        lock (LedgerGate)
        {
            if (!Ledger.TryGetValue(key, out var entry))
            {
                if (Ledger.Count >= Capacity) Ledger.Clear();
                entry = new LedgerEntry();
                Ledger[key] = entry;
            }

            if (emitted) entry.Emitted++;
            if (suppressed > 0) entry.Suppressed += suppressed;
            entry.LastUtc = now;
        }
    }
}
