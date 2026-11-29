#nullable enable

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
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
    private static long _suppressedTotal;
    private static long _emittedTotal;

    /// <summary>累计被事实声明压下的条数（供健康快照读取；不丢发生量）。</summary>
    public static long SuppressedTotal => Interlocked.Read(ref _suppressedTotal);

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

        var subject = SubjectOf(dedup.Fields, raw);
        var scope = keyPrefix + "|" + msgId;
        var key = scope + "|" + subject;

        bool emit;
        if (dedup.WindowMs <= 0)
        {
            emit = LogEmissionGate.ShouldEmitOnce(scope, subject);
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
            Interlocked.Increment(ref _suppressedTotal);
            return IsShadow;
        }

        Interlocked.Increment(ref _emittedTotal);
        return true;
    }

    /// <summary>
    /// 事实键（供折叠器按事实分桶）：未声明 <c>dedup</c> ⇒ null（保持既有「msgId + 正文」口径）。
    /// <para>折叠键 = <c>keyPrefix|msgId|subject</c>，与发射判定的 key 同源，禁第二套拼法。</para>
    /// </summary>
    public static string? CollapseKeyOf(
        LogMessageDef def, string keyPrefix, string msgId, IReadOnlyDictionary<string, object?>? raw)
    {
        if (def.Dedup is not { Fields.Count: > 0 } dedup) return null;
        return keyPrefix + "|" + msgId + "|" + SubjectOf(dedup.Fields, raw);
    }

    /// <summary>事实键（factId 派生用；无 <c>factKey</c> 声明 ⇒ null）。</summary>
    public static string? FactKeyOf(
        LogMessageDef def, string keyPrefix, string msgId, IReadOnlyDictionary<string, object?>? raw)
    {
        if (def.FactKeyFields.Count == 0) return null;
        return keyPrefix + "|" + msgId + "|" + SubjectOf(def.FactKeyFields, raw);
    }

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
        Interlocked.Exchange(ref _suppressedTotal, 0);
        Interlocked.Exchange(ref _emittedTotal, 0);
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

    /// <summary>
    /// 主体取值：声明字段逐个取（缺值 ⇒ <see cref="LogAbsent.Token"/>，绝不静默成空串/0）。
    /// 值形态与日志正文同口径（布尔 true/false、数值不变、字符串原样、集合按逗号）。
    /// </summary>
    private static string SubjectOf(IReadOnlyList<string> fields, IReadOnlyDictionary<string, object?>? raw)
    {
        if (fields.Count == 0) return "global";
        var parts = new string[fields.Count];
        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            if (raw is null || !raw.TryGetValue(field, out var value)) parts[i] = LogAbsent.Token;
            else parts[i] = ValueText(value);
        }

        return string.Join("|", parts);
    }

    private static string ValueText(object? value)
    {
        switch (value)
        {
            case null:
                return LogAbsent.Token;
            case string text:
                return LogAbsent.Coerce(text);
            case bool flag:
                return flag ? "true" : "false";
            case IEnumerable<string> strings:
                return string.Join(",", strings);
            case System.Collections.IEnumerable enumerable:
                var sb = new StringBuilder();
                foreach (var item in enumerable)
                {
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(ValueText(item));
                }
                return sb.ToString();
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? LogAbsent.Token;
        }
    }
}
