using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Usharp.Semantics;

/// <summary>
/// 静态事实种类（闭集）。新增种类须同步 <see cref="StaticFactBuilder"/>（唯一产出点），
/// 以及消费该种类的规则条目 —— 事实种类是静态内核的坐标轴，不是随手可加的标签。
/// </summary>
public enum StaticFactKind
{
    /// <summary>键端口（<c>[KeySpace]</c> 的 <c>port</c> 行）。</summary>
    Port = 0,

    /// <summary>键族（<c>family</c> 行）。</summary>
    Family = 1,

    /// <summary>键面（<c>surface &lt;family&gt;/&lt;name&gt;</c> 行）。</summary>
    Surface = 2,

    /// <summary><c>[Node]</c> 声明（端口 + 执行体归属）。</summary>
    Node = 3,

    /// <summary><c>[Flow]</c> 声明。</summary>
    Flow = 4,

    /// <summary><c>[Flow]</c> 的步骤（流内坐标）。</summary>
    Step = 5,

    /// <summary><c>[Relation]</c> 关系操作声明。</summary>
    Relation = 6,

    /// <summary><c>[Edge]</c> 边类型声明。</summary>
    Edge = 7,

    /// <summary>
    /// 实现面函数（<c>functions.facts.json</c> 的一条 <c>functions[]</c>）：标识 = 函数名，
    /// 与 <c>[Node] fn=</c> 同坐标 —— 声明与实现的交叉判据靠这条事实成立。
    /// </summary>
    Impl = 8,

    /// <summary>
    /// 实现面产出键：标识 = <c>{fn}/{key}</c>，每个 return 分支贡献一条。
    /// 闭环判据的终点集合（<c>outports ⊆ ImplKey</c>）。
    /// </summary>
    ImplKey = 9,

    /// <summary>
    /// 实现面 return 分支：标识 = <c>{fn}/{branchId}</c>，字段 <c>keys</c> = 该分支产出的键集。
    /// <para>
    /// 为什么必须有分支粒度：引擎按**实际走到的那个分支**的信封判端口缺失
    /// （<c>exec.port-missing</c>），所以「键并集里有」不等于「运行时一定有」——
    /// <c>entity_purge</c> 正是主分支有 <c>status</c>、早退分支没有，才在第 16 条命令炸。
    /// 判据必须是全称量词（每个分支都要有），不是并集存在性。
    /// </para>
    /// </summary>
    ImplBranch = 10,

    /// <summary>
    /// 实现面**抽取盲区**：抽取器看见了函数描述符但未能产出分支事实（返回变量、目标类型 <c>new(...)</c>、
    /// 同名多实现等）。标识 = <c>{file}:{line}</c>，字段 <c>reason</c> = 原因、<c>fn</c> = 函数名（可缺）。
    /// <para>
    /// 为何必须显式存在：判据对「无事实」的既有语义是**跳过**（不能把缺事实判成缺产出），
    /// 若盲区不落事实，则「事实文件没抽这个函数」与「这个函数被完整覆盖且合规」在输出上完全同形 ——
    /// 这就是框架层最大的假绿来源。盲区事实把「跳过」变成「显式可见的跳过」。
    /// </para>
    /// </summary>
    ImplSkip = 11,
}

/// <summary>事实引用（种类 + 标识）：闭包/存在性判据的端点坐标。</summary>
/// <param name="Kind">事实种类。</param>
/// <param name="Id">事实标识（种类内唯一口径由对应规则裁决，本结构不做去重）。</param>
public readonly record struct StaticFactRef(StaticFactKind Kind, string Id)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Kind}:{Id}";
}

/// <summary>
/// 一条静态事实：种类 + 标识 + 声明位置 + 字段袋（值均为声明原文，**不归一**）。
/// <para>字段袋只装声明面已有的事实；缺省字段不回填默认值（缺省与「声明为空」不得混同）。</para>
/// </summary>
/// <param name="Kind">事实种类。</param>
/// <param name="Id">事实标识。</param>
/// <param name="File">声明文件（诊断归因）。</param>
/// <param name="Line">声明行号（诊断归因）。</param>
/// <param name="Fields">字段袋（键大小写不敏感；空值不入袋）。</param>
public sealed record StaticFact(
    StaticFactKind Kind,
    string Id,
    string File,
    int Line,
    IReadOnlyDictionary<string, string> Fields)
{
    /// <summary>取标量字段（未声明/空白 ⇒ null）。</summary>
    public string? Field(string name)
        => Fields.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    /// <summary>取集合字段（逗号分隔；声明序保留，空项剔除）。</summary>
    public IReadOnlyList<string> Set(string name)
        => Field(name) is { } value
            ? value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : Array.Empty<string>();
}

/// <summary>
/// 事实间的一条有向引用（闭包因）：<c>Type</c> 是引用语义名（如 <c>step-target</c>），
/// 不作为判据载体 —— 判据读事实字段，链路只用于可视化与后续图算法（<c>Acyclic</c>）。
/// </summary>
public sealed record StaticLink(string Type, StaticFactRef From, StaticFactRef To);

/// <summary>
/// 一次编译的静态事实集（**只读产出物**）：闸A 各规则共读同一实例，禁止各自重新解析声明文本。
/// <para>
/// 同一 <c>(Kind, Id)</c> 可出现多次（如 <c>port status</c> 同时存在于 In/Out 方向）：
/// 集合语义按「任一条命中」判定，重复可见性由 <see cref="Unique"/> 类规则显式报出，
/// 本结构不做静默合并 —— 静默首胜正是要消灭的缺陷类型。
/// </para>
/// </summary>
public sealed class StaticFactSet
{
    private readonly List<StaticFact> _facts = new();
    private readonly List<StaticLink> _links = new();

    /// <summary>登记一条事实。</summary>
    public void Add(StaticFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        _facts.Add(fact);
    }

    /// <summary>登记一条引用边。</summary>
    public void Link(string type, StaticFactRef from, StaticFactRef to)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        _links.Add(new StaticLink(type, from, to));
    }

    /// <summary>某类事实（声明序）。</summary>
    public IReadOnlyList<StaticFact> All(StaticFactKind kind)
        => _facts.Where(f => f.Kind == kind).ToList();

    /// <summary>某类事实的标识集合（重复保留一次）。</summary>
    public IReadOnlySet<string> Ids(StaticFactKind kind)
        => _facts.Where(f => f.Kind == kind).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>首个匹配事实（重复声明时取声明序首个，与既有闸A「首个胜」口径一致）。</summary>
    public StaticFact? First(StaticFactKind kind, string id)
        => _facts.FirstOrDefault(f => f.Kind == kind && string.Equals(f.Id, id, StringComparison.Ordinal));

    /// <summary>存在性判定（任一条命中即存在）。</summary>
    public bool Has(StaticFactKind kind, string id)
        => !string.IsNullOrWhiteSpace(id)
           && _facts.Any(f => f.Kind == kind && string.Equals(f.Id, id, StringComparison.Ordinal));

    /// <summary>引用边（按语义名过滤；空名 ⇒ 全部）。</summary>
    public IReadOnlyList<StaticLink> Links(string? type = null)
        => type is null
            ? _links
            : _links.Where(l => string.Equals(l.Type, type, StringComparison.Ordinal)).ToList();

    /// <summary>
    /// 事实集指纹（FNV-1a，序无关）：供生成物新鲜度判据（<c>Fresh</c>）与增量缓存键使用。
    /// 只覆盖事实与链路，不含诊断 —— 同一事实集恒得同一指纹。
    /// </summary>
    public string Fingerprint()
    {
        var sb = new StringBuilder();
        foreach (var fact in _facts
                     .OrderBy(f => (int)f.Kind)
                     .ThenBy(f => f.Id, StringComparer.Ordinal)
                     .ThenBy(f => f.File, StringComparer.Ordinal)
                     .ThenBy(f => f.Line))
        {
            sb.Append((int)fact.Kind).Append('|').Append(fact.Id).Append('|').Append(fact.File)
              .Append(':').Append(fact.Line).Append('|');
            foreach (var pair in fact.Fields.OrderBy(p => p.Key, StringComparer.Ordinal))
                sb.Append(pair.Key).Append('=').Append(pair.Value).Append(';');
            sb.Append('\n');
        }

        foreach (var link in _links
                     .OrderBy(l => l.Type, StringComparer.Ordinal)
                     .ThenBy(l => l.From.ToString(), StringComparer.Ordinal)
                     .ThenBy(l => l.To.ToString(), StringComparer.Ordinal))
            sb.Append("L|").Append(link.Type).Append('|').Append(link.From).Append("->").Append(link.To).Append('\n');

        return Fnv1a(sb.ToString());
    }

    private static string Fnv1a(string text)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset;
        foreach (var ch in text)
        {
            hash ^= ch;
            hash *= prime;
        }

        return hash.ToString("x16");
    }
}
