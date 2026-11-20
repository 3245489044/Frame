using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Modules.KeySpace.Abstractions;
using Modules.KeySpace.Diagnostics;
using Modules.KeySpace.Model;
using Modules.KeySpace.Parsing;

namespace WorkFlowMethod.KeySpace.Adapters;

/// <summary>键集解析结果：成员 + 规划（含空集策略/理由）+ 可见诊断。</summary>
public sealed record KeySetParseResult(
    IReadOnlyList<string> Members,
    KeySetPlan Plan,
    KeyDiagnostic? Diagnostic)
{
    public bool IsEmpty => Members.Count == 0;
}

/// <summary>
/// A2：键集文本 → 成员 + <see cref="KeySetPlan"/> 的唯一解析入口。
/// <para>
/// 解析失败不再静默返回空集：产出 <see cref="KeyReasonCodes.Unparsable"/> 诊断，
/// 并以 <see cref="EmptySetPolicy.Report"/> 规划（空集必须带策略与理由）。
/// 非 JSON 的历史逗号形态作为兼容输入，保留 <see cref="KeyReasonCodes.LegacyForm"/> 诊断。
/// </para>
/// </summary>
public static class KeySetParse
{
    /// <summary>
    /// 解析键集文本（实现单源 = <see cref="KeySetParser"/>，L2 通用件）；
    /// 声明来自当前组合根注入的节点端口契约宿主，仅做结果契约映射。
    /// </summary>
    public static KeySetParseResult Parse(string? raw, string family)
    {
        var parsed = KeySetParser.Parse(raw, family, KeySpaceDeclarationHolder.Current);
        return new KeySetParseResult(parsed.Members, parsed.Plan, parsed.Diagnostic);
    }
}

/// <summary>诊断汇：把键空间诊断投影到统一日志（单一出口，禁止各调用点静默丢弃）。</summary>
public sealed class WorkflowKeyDiagnosticsSink : Modules.KeySpace.Abstractions.IKeyDiagnosticsSink
{
    public static readonly WorkflowKeyDiagnosticsSink Instance = new();

    /// <summary>同因聚合窗口（与 <c>RunIdentity_Missing</c> 同口径：窗口内首条落盘 + 抑制计数）。</summary>
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    private sealed class Slot
    {
        public long LastTicksUtc;
        public long Suppressed;
    }

    private static readonly ConcurrentDictionary<string, Slot> Slots = new(StringComparer.Ordinal);

    private static int _sweepTicks;

    public void Report(KeyDiagnostic diagnostic)
    {
        if (diagnostic is null) return;

        // 同因聚合：键 = (诊断码, 键名)，禁含可变载荷；Error 不节流（失败必须逐条可见）。
        var suppressed = 0L;
        if (diagnostic.Severity != KeyDiagnosticSeverity.Error
            && !TryAcquire(ThrottleKey(diagnostic), out suppressed))
        {
            return;
        }

        var message = suppressed > 0
            ? $"{diagnostic.Message}（窗口内抑制 {suppressed} 次）"
            : diagnostic.Message;

        var payload = new
        {
            code = diagnostic.Code,
            severity = diagnostic.Severity.ToString(),
            resolution = diagnostic.Resolution.ToString(),
            key = diagnostic.Key?.Value,
            message,
        };

        switch (diagnostic.Severity)
        {
            case KeyDiagnosticSeverity.Error:
                WorkFlowMethod.Diagnostics.WorkFlowMethodLog.Error("keyspace.diagnostic", message);
                break;
            case KeyDiagnosticSeverity.Warning:
                WorkFlowMethod.Diagnostics.WorkFlowMethodLog.Warn(
                    "keyspace.diagnostic", message, diagnostic.Key?.Value);
                break;
            default:
                WorkFlowMethod.Diagnostics.WorkFlowMethodLog.Log("keyspace.diagnostic", payload);
                break;
        }
    }

    private static string ThrottleKey(KeyDiagnostic diagnostic)
        => diagnostic.Code + "|" + (diagnostic.Key?.Value ?? string.Empty);

    /// <summary>
    /// 判定本次诊断是否应落盘：首个窗口 ⇒ true；窗口内 ⇒ false（计数 +1）；窗口外 ⇒ true 并带出被抑制条数。
    /// </summary>
    private static bool TryAcquire(string key, out long suppressed)
    {
        suppressed = 0;
        var now = DateTimeOffset.UtcNow.UtcTicks;
        var slot = Slots.GetOrAdd(key, static _ => new Slot());

        lock (slot)
        {
            if (slot.LastTicksUtc == 0 || now - slot.LastTicksUtc >= Window.Ticks)
            {
                suppressed = slot.Suppressed;
                slot.Suppressed = 0;
                slot.LastTicksUtc = now;
            }
            else
            {
                slot.Suppressed++;
                return false;
            }
        }

        // 有界驻留：窗口过期条目周期清理，避免键空间随任务数增长而无界驻留。
        if (Interlocked.Increment(ref _sweepTicks) % 256 == 0) Sweep(now);
        return true;
    }

    private static void Sweep(long nowTicksUtc)
    {
        var idleTicks = Math.Max(Window.Ticks * 4, TimeSpan.FromMinutes(2).Ticks);
        foreach (var pair in Slots)
        {
            if (nowTicksUtc - Volatile.Read(ref pair.Value.LastTicksUtc) > idleTicks)
                Slots.TryRemove(pair.Key, out _);
        }
    }
}
