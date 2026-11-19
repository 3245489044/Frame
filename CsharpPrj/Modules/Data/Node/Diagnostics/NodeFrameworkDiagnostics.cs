using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Node.Diagnostics;

public enum NodeDiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>框架诊断条目（来源可辨 N9：缺口不静默，一律可见化）。</summary>
/// <param name="Code">诊断码（唯一词表见 <c>NodeSpecDiagnosticCodes</c> / <c>NodeDiagnosticCodes</c>）。</param>
/// <param name="Severity">自然严重度（**不等于阻断度**；阻断分类见 <c>NodeDiagnosticPolicy</c>）。</param>
/// <param name="Message">可读原因。</param>
/// <param name="Subject">标的（位置 id / 键模板 / 域键等；去重键的一部分）。</param>
public sealed record NodeDiagnostic(
    string Code,
    NodeDiagnosticSeverity Severity,
    string Message,
    string? Subject = null)
{
    /// <summary>
    /// 归属作用域（域键 / <c>shared</c> / <c>framework</c>）；由 <see cref="ScopedDiagnosticsSink"/> 填充。
    /// <para>以 <c>init</c> 属性承载而不是主构造参数：诊断是跨程序集公共契约，主构造签名变更即二进制不兼容
    /// （已编译消费方会 MissingMethod），增量字段必须以属性方式加入。</para>
    /// </summary>
    public string? Scope { get; init; }

    /// <summary>诊断码前缀族（对齐既有 <c>port.*</c> / <c>placement.*</c> / <c>write.*</c> / <c>spec.*</c> 约定）。</summary>
    public string Family => Code.Contains('.', StringComparison.Ordinal) ? Code[..Code.IndexOf('.', StringComparison.Ordinal)] : Code;

    /// <summary>去重键：同一 (码, 严重度, 标的) 在**同一作用域**内只应计一次。</summary>
    public string DistinctKey => $"{Code}\u001f{Severity}\u001f{Subject ?? "-"}\u001f{Scope ?? "-"}";

    public override string ToString() =>
        Subject is null ? $"[{Severity}] {Code}: {Message}" : $"[{Severity}] {Code}: {Message} ({Subject})";
}

/// <summary>诊断出口端口（实例级注入，禁进程静态）。</summary>
public interface INodeDiagnosticsSink
{
    void Report(NodeDiagnostic diagnostic);
}

/// <summary>
/// 诊断账本读面（**单一口径来源**）：原始快照 + 去重快照 + 分账计数。
/// <para>
/// 为什么要读面：装配裁决必须与域级事实同源计数。若一处读收集器、另一处读声明装载器的
/// 私有诊断清单（历史实现），同一事实会出现两个数，且「去重」只在其中一边生效。
/// </para>
/// </summary>
public interface INodeDiagnosticsLedger : INodeDiagnosticsSink
{
    /// <summary>原始快照（不去重；供证据留痕与明细展示）。</summary>
    IReadOnlyList<NodeDiagnostic> Snapshot();

    /// <summary>去重快照（键 = 码 + 严重度 + 标的；跨作用域合并，表示同一事实）。</summary>
    IReadOnlyList<NodeDiagnostic> DistinctSnapshot();

    /// <summary>按作用域 + 严重度计数（去重口径；<paramref name="scope"/> 为 null 时跨作用域合并）。</summary>
    int CountBy(string? scope, NodeDiagnosticSeverity severity);
}

/// <summary>缺省诊断出口：丢弃（用于纯内存/无观测宿主）。</summary>
public sealed class NullDiagnosticsSink : INodeDiagnosticsSink
{
    public static readonly NullDiagnosticsSink Instance = new();

    private NullDiagnosticsSink()
    {
    }

    public void Report(NodeDiagnostic diagnostic)
    {
    }
}

/// <summary>诊断收集器（实例级；跨模块共享经组合根注入，不使用静态可变状态）。</summary>
/// <para>同时是**唯一账本**：原始面（<see cref="Snapshot"/>）保真留痕，去重面（<see cref="DistinctSnapshot"/>）供裁决计数。</para>
public sealed class NodeFrameworkDiagnostics : INodeDiagnosticsLedger
{
    private readonly ConcurrentQueue<NodeDiagnostic> _items = new();

    public void Report(NodeDiagnostic diagnostic) => _items.Enqueue(diagnostic);

    /// <summary>原始快照（不去重；明细/证据用）。</summary>
    public IReadOnlyList<NodeDiagnostic> Snapshot() => _items.ToArray();

    /// <summary>原始条目（兼容既有读点；等价 <see cref="Snapshot"/>）。</summary>
    public IReadOnlyList<NodeDiagnostic> Items => Snapshot();

    /// <summary>原始条目数（不去重）。</summary>
    public int Count => _items.Count;

    public bool HasErrors => _items.Any(d => d.Severity == NodeDiagnosticSeverity.Error);

    /// <summary>去重快照：同一 (码, 严重度, 标的, 作用域) 只保留首条。</summary>
    public IReadOnlyList<NodeDiagnostic> DistinctSnapshot()
        => _items.GroupBy(d => d.DistinctKey, StringComparer.Ordinal).Select(g => g.First()).ToArray();

    /// <summary>按作用域 + 严重度计数（去重口径）。</summary>
    public int CountBy(string? scope, NodeDiagnosticSeverity severity)
        => DistinctSnapshot().Count(d =>
            d.Severity == severity &&
            (scope is null || string.Equals(d.Scope, scope, StringComparison.Ordinal)));

    public IReadOnlyList<NodeDiagnostic> OfCode(string code) =>
        _items.Where(d => string.Equals(d.Code, code, StringComparison.Ordinal)).ToArray();

    public IReadOnlyList<NodeDiagnostic> OfFamily(string family) =>
        _items.Where(d => string.Equals(d.Family, family, StringComparison.Ordinal)).ToArray();

    public void Clear() => _items.Clear();
}

/// <summary>
/// 作用域标记出口：把某域上报的诊断统一打上域键，再落入唯一账本。
/// <para>
/// 为什么用包装而不是在每条诊断上手填域：域键是**装配期上下文**，不是诊断本身的语义；
/// 让产生点各自填会漏填（漏填即失去域级归因），由装配侧统一标记则结构上不可能漏。
/// </para>
/// <para>本类同时实现 <see cref="INodeDiagnosticsLedger"/>：装配流水线可直接以「本域账本」读计数，
/// 不必回读声明装载器的私有诊断清单（消除第二本账）。</para>
/// </summary>
public sealed class ScopedDiagnosticsSink : INodeDiagnosticsLedger
{
    private readonly INodeDiagnosticsLedger _ledger;
    private readonly string _scope;

    /// <param name="ledger">唯一账本（通常为 <see cref="NodeFrameworkDiagnostics"/>）。</param>
    /// <param name="scope">作用域键（域键 / 共享面名）。</param>
    public ScopedDiagnosticsSink(INodeDiagnosticsLedger ledger, string scope)
    {
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        if (string.IsNullOrWhiteSpace(scope))
        {
            throw new ArgumentException("作用域键不得为空（空作用域会让计数无法归因）", nameof(scope));
        }

        _scope = scope;
    }

    /// <summary>本出口绑定的作用域键。</summary>
    public string Scope => _scope;

    /// <inheritdoc />
    public void Report(NodeDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        _ledger.Report(diagnostic.Scope is null ? diagnostic with { Scope = _scope } : diagnostic);
    }

    /// <inheritdoc />
    public IReadOnlyList<NodeDiagnostic> Snapshot()
        => _ledger.Snapshot()
            .Where(d => string.Equals(d.Scope, _scope, StringComparison.Ordinal))
            .ToArray();

    /// <inheritdoc />
    public IReadOnlyList<NodeDiagnostic> DistinctSnapshot()
        => Snapshot().GroupBy(d => d.DistinctKey, StringComparer.Ordinal).Select(g => g.First()).ToArray();

    /// <inheritdoc />
    public int CountBy(string? scope, NodeDiagnosticSeverity severity)
        => DistinctSnapshot().Count(d => d.Severity == severity);
}
