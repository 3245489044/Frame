using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UniversalWorkflowFramework.StorageFramework.Batch;

namespace UniversalWorkflowFramework.StorageFramework.Delete;

/// <summary>
/// 载体探针结论：是否存在 + 实际命中键 + 判据来源（结构事实）+ 版本 + 版本支持性。
/// <para>探针是 <c>Ok</c> 与 <c>Skipped</c> 的唯一分界：未命中探针不得直接报成功。</para>
/// <para><see cref="RevisionSupport"/> 是**显式事实**：载体是否具备可对账的版本轴。
/// 禁止由 <c>Revision&gt;0</c> 反推（首版为 0 的载体与「无版本轴」不可区分）；无版本轴 ⇒
/// 只能走「删除后不存在」这一条完成证据，调用方显式声明 <c>revision-unsupported</c>。</para>
/// </summary>
public sealed record DeleteProbe(
    bool Exists, string? CarrierKey, string Evidence, long Revision = 0, bool RevisionSupport = false)
{
    /// <summary>版本受支持（显式声明；不参与推断）。</summary>
    public bool RevisionSupported => RevisionSupport;

    /// <summary>命中（未声明版本支持性 ⇒ 只承认「删除后不存在」为完成证据）。</summary>
    public static DeleteProbe Found(string carrierKey, string evidence)
        => new(true, carrierKey, evidence, 0, false);

    /// <summary>命中（带版本；<paramref name="revision"/>&gt;0 即声明该载体具备版本轴）。</summary>
    public static DeleteProbe FoundAt(string carrierKey, string evidence, long revision)
        => new(true, carrierKey, evidence, revision, revision > 0);

    /// <summary>命中（版本支持性显式给出；<paramref name="revision"/>=0 表示「支持但当前版本为 0」）。</summary>
    public static DeleteProbe Versioned(
        string carrierKey, string evidence, long revision, bool revisionSupport)
        => new(true, carrierKey, evidence, revision, revisionSupport);

    /// <summary>未命中（<paramref name="evidence"/> 记录已探测的键形态/来源，禁空）。</summary>
    public static DeleteProbe Absent(string evidence) => new(false, null, evidence, 0, false);
}

/// <summary>
/// 级联步骤（声明式）：<paramref name="Requires"/> 表达依赖（DAG），顺序由 fabric 拓扑求解；
/// 禁以「先…再…」文本表达流程（权威: axioms:SEP.DeclarativeProcessDisjoint）。
/// </summary>
public sealed record DeleteCascade(
    string Name,
    IReadOnlyList<string> Requires,
    Func<string, DeleteRequest, CancellationToken, Task<BatchItemOutcome>> Execute,
    bool Required = true,
    bool MustCompleteBeforeRebuild = false);

/// <summary>
/// 域删除配方（域只交数据，不交流程）：
/// 键文法归一 → 载体探针 → 主载体删除 →（可选）级联 → 守卫。
/// <para>实现不得在内部再走第二套删除入口（禁 AgentWriteSources / 节点域端口回环）。</para>
/// </summary>
public interface IDeleteRecipe
{
    /// <summary>域键（与 <c>IStoreCatalog</c>/<c>AgentStoreCatalog</c> 同一词表）。</summary>
    string Domain { get; }

    /// <summary>请求键 → 候选载体键集（顺序敏感：规范形态优先，兼容形态兜底；空集 ⇒ 键不可解析）。</summary>
    IReadOnlyList<string> ResolveKeys(string requestedKey);

    /// <summary>是否要求探针（false ⇒ 载体自身即判据，由 DeleteAsync 的 Ok/NotFound 表达）。</summary>
    bool ProbeRequired => true;

    /// <summary>载体探针（仅 <see cref="ProbeRequired"/>=true 时调用）。</summary>
    Task<DeleteProbe> ProbeAsync(string carrierKey, CancellationToken ct = default);

    /// <summary>删除主载体（幂等由实现负责；未命中返回 <see cref="BatchItemStatus.NotFound"/>）。</summary>
    Task<BatchItemOutcome> DeleteAsync(string carrierKey, DeleteRequest request, CancellationToken ct = default);

    /// <summary>守卫（在途/受保护/未装配）；返回非空结构码 ⇒ 拒绝。</summary>
    Task<string?> GuardAsync(string carrierKey, DeleteRequest request, CancellationToken ct = default)
        => Task.FromResult<string?>(null);

    /// <summary>声明式级联（依赖 DAG，非步骤序）。</summary>
    IReadOnlyList<DeleteCascade> Cascades => Array.Empty<DeleteCascade>();
}
