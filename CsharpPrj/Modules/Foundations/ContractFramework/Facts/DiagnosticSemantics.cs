#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace ContractFramework.Facts;

/// <summary>
/// 诊断事实的语义类别（与具体原因码文本解耦）。
/// <para>为什么需要：旧实现让「以降级方式兑现」与「真正未兑现」共用同一个原因码
/// （emulated 与 unmet 都写 <c>carrier-unmet</c>），投影侧只能按码文本前缀统计，
/// 于是「已准入」被计入「未兑现」，健康面出现自相矛盾。本类型把语义提升为结构化字段：
/// 码只负责身份，不再承担状态语义。</para>
/// </summary>
public enum DiagnosticKind
{
    /// <summary>条件满足，按声明方式兑现。</summary>
    Admitted = 0,

    /// <summary>条件满足，但以降级方式兑现（如 emulated）。**不是违例**。</summary>
    Degraded = 1,

    /// <summary>条件未满足，真正未兑现。</summary>
    Unmet = 2,

    /// <summary>证据不足，不可判定。不等于通过，也不等于失败。</summary>
    Unknown = 3,
}

/// <summary>诊断严重度（与语义类别正交：Degraded 通常是 Warning，Unmet 通常是 Error）。</summary>
public enum DiagnosticSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>一条带语义的诊断事实。Code 负责可检索身份，Kind 负责可判定语义。</summary>
public readonly record struct DiagnosticFact(
    string Code,
    DiagnosticKind Kind,
    DiagnosticSeverity Severity,
    string Detail);

/// <summary>诊断语义的单一投影与码注册表。</summary>
/// <remarks>
/// 注册律：<c>Code → Kind</c> 一旦登记不得变更。跨语义复用同一个码直接抛异常，
/// 从框架层杜绝「同码不同义」复发（这是本次失败中 18 条假 carrier-unmet 的根因）。
/// </remarks>
public sealed class DiagnosticSemantics
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DiagnosticKind> _codeKinds = new(StringComparer.Ordinal);
    private readonly List<DiagnosticFact> _facts = new();

    /// <summary>登记一个码的语义。同码异义 ⇒ 抛；同码同义 ⇒ 幂等返回 false。</summary>
    public bool Register(string code, DiagnosticKind kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        lock (_gate)
        {
            if (_codeKinds.TryGetValue(code, out var existing))
            {
                if (existing == kind) return false;
                throw new InvalidOperationException(
                    $"诊断码语义冲突：code='{code}' 已登记为 {existing}，不得再登记为 {kind}。" +
                    "请为新语义另立码（码是身份，不承载状态）。");
            }

            _codeKinds.Add(code, kind);
            return true;
        }
    }

    /// <summary>取已登记码的语义；未登记返回 <see cref="DiagnosticKind.Unknown"/>（不猜测）。</summary>
    public DiagnosticKind KindOf(string code)
    {
        lock (_gate)
        {
            return _codeKinds.TryGetValue(code, out var kind) ? kind : DiagnosticKind.Unknown;
        }
    }

    /// <summary>
    /// 追加一条事实。若码已登记，Kind 必须与登记语义一致；未登记的码按 Unknown 处理并保留原 Kind 供诊断。
    /// </summary>
    public void Add(DiagnosticFact fact)
    {
        lock (_gate)
        {
            if (_codeKinds.TryGetValue(fact.Code, out var registered) && registered != fact.Kind)
            {
                throw new InvalidOperationException(
                    $"诊断事实语义冲突：code='{fact.Code}' 登记语义={registered}，事实语义={fact.Kind}。");
            }

            _facts.Add(fact);
        }
    }

    /// <summary>按语义类别筛选快照。调用方必须按 Kind 判断，不得按 Code 文本前缀判断。</summary>
    public IReadOnlyList<DiagnosticFact> OfKind(DiagnosticKind kind)
    {
        lock (_gate)
        {
            return _facts.Where(f => f.Kind == kind).ToArray();
        }
    }

    /// <summary>「未兑现」计数：**唯一**允许统计 Unmet 的入口。</summary>
    public int UnmetCount => OfKind(DiagnosticKind.Unmet).Count;

    /// <summary>「以降级方式兑现」计数：与 Unmet 严格分列，不得合并。</summary>
    public int DegradedCount => OfKind(DiagnosticKind.Degraded).Count;

    /// <summary>快照副本（只读，可枚举导出）。</summary>
    public IReadOnlyList<DiagnosticFact> Snapshot()
    {
        lock (_gate)
        {
            return _facts.ToArray();
        }
    }
}

/// <summary>常用码的语义登记常量（框架层统一定义，避免各域各写一份字面量）。</summary>
public static class StandardDiagnosticCodes
{
    public const string CarrierUnmet = "carrier-unmet";
    public const string CarrierDegraded = "carrier-degraded";
    public const string CarrierUnknown = "carrier-unknown";

    /// <summary>一次性登记标准码语义（幂等）。</summary>
    public static void RegisterInto(DiagnosticSemantics semantics)
    {
        semantics.Register(CarrierUnmet, DiagnosticKind.Unmet);
        semantics.Register(CarrierDegraded, DiagnosticKind.Degraded);
        semantics.Register(CarrierUnknown, DiagnosticKind.Unknown);
    }
}
