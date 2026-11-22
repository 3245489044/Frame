#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using TConfig;

namespace UiBackend.Html;

/// <summary>绑定目标类别：注册函数 / 声明式工作流。</summary>
public enum BindingKind
{
    Function,
    Workflow,
}

/// <summary>
/// 绑定目标（INV-2 身份显式）：<c>fn:&lt;Name&gt;</c> / <c>wf:&lt;Name&gt;</c>；兼容期裸名按 legacy 推断（计数可见）。
/// </summary>
public readonly record struct BindingTarget(BindingKind Kind, string Name, bool Explicit);

/// <summary>
/// 单条绑定解析结论（INV-1/3）：<see cref="Scope"/> 回答「凭什么可解析」——registry / target:&lt;owner&gt; / shared。
/// 未解析时 <see cref="Reason"/> ∈ {missing-function, missing-workflow, missing-function-or-workflow, empty-name}。
/// </summary>
public sealed record BindingResolution(
    bool Resolved,
    BindingKind Kind,
    string Name,
    string Scope,
    string? Reason)
{
    public const string ScopeRegistry = "registry";

    public const string ScopeShared = "shared";

    public static string ScopeOfOwner(string ownerKey) => "target:" + ownerKey;
}

/// <summary>绑定解析端口（唯一实现 = <see cref="BindingResolutionKernel"/>；门禁/运行期共用同一语义）。</summary>
public interface IBindingResolver
{
    BindingResolution Resolve(string ownerKey, string rawName);
}

/// <summary>
/// 绑定可解析性内核（INV-1 解析单实现 / INV-3 自证禁借贷）—— 「函数名 / 工作流名 / 目标」→ 可解析性**只此一处**。
/// <para>
/// 语义（结构事实）：可解析集 = 注册库 ∪ **该目标自身**声明的 workflows ∪ 显式 shared 区。
/// 其他目标的 workflows **不参与**（跨目标借贷判红）。声明来源 = 控件域索引
/// （<see cref="HtmlDeclarationParser.BuildDomainControlIndex"/>，host/page 两域；eventTargets 亦在索引内）。
/// </para>
/// </summary>
public sealed class BindingResolutionKernel : IBindingResolver
{
    private static readonly IReadOnlySet<string> EmptySet =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, bool> _isFunction;
    private readonly IReadOnlyDictionary<string, IReadOnlySet<string>> _workflowsByOwner;
    private readonly IReadOnlySet<string> _sharedWorkflows;
    private int _legacyBareNames;

    private BindingResolutionKernel(
        Func<string, bool> isFunction,
        IReadOnlyDictionary<string, IReadOnlySet<string>> workflowsByOwner,
        IReadOnlySet<string> sharedWorkflows)
    {
        _isFunction = isFunction;
        _workflowsByOwner = workflowsByOwner;
        _sharedWorkflows = sharedWorkflows;
    }

    /// <summary>兼容期裸名（无 fn:/wf: 前缀）解析次数（棘轮观测：只降不升）。</summary>
    public int LegacyBareNameCount => Volatile.Read(ref _legacyBareNames);

    /// <summary>由域索引 + 注册库构造内核（shared 区取各页面 <c>htmlPage.sharedWorkflows</c> 的并集）。</summary>
    public static BindingResolutionKernel FromIndex(
        IReadOnlyDictionary<string, ControlConfig> index,
        ITrConfigRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(registry);

        var byOwner = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in index)
        {
            var control = kv.Value;
            if (control is null) continue;

            if (control.Events?.Bindings?.Workflows is { Count: > 0 } workflows)
                byOwner[kv.Key] = new HashSet<string>(workflows.Keys, StringComparer.OrdinalIgnoreCase);

            if (control.HtmlPage?.SharedWorkflows is { Count: > 0 } sharedMap)
            {
                foreach (var name in sharedMap.Keys)
                    if (!string.IsNullOrWhiteSpace(name)) shared.Add(name);
            }
        }

        return new BindingResolutionKernel(registry.Contains, byOwner, shared);
    }

    /// <summary>
    /// 解析显式身份前缀：<c>fn:Name</c> / <c>wf:Name</c>；无前缀 ⇒ <paramref name="rawName"/> 按 legacy 推断。
    /// </summary>
    public static BindingTarget Parse(string rawName)
    {
        var raw = rawName ?? string.Empty;
        if (raw.StartsWith("fn:", StringComparison.OrdinalIgnoreCase))
            return new BindingTarget(BindingKind.Function, raw[3..].Trim(), true);
        if (raw.StartsWith("wf:", StringComparison.OrdinalIgnoreCase))
            return new BindingTarget(BindingKind.Workflow, raw[3..].Trim(), true);
        return new BindingTarget(BindingKind.Function, raw.Trim(), false);
    }

    /// <inheritdoc />
    public BindingResolution Resolve(string ownerKey, string rawName)
    {
        var target = Parse(rawName);
        if (string.IsNullOrWhiteSpace(target.Name))
            return new BindingResolution(false, target.Kind, target.Name, string.Empty, "empty-name");

        if (target.Explicit)
        {
            if (target.Kind == BindingKind.Function)
            {
                return _isFunction(target.Name)
                    ? Resolved(BindingKind.Function, target.Name, BindingResolution.ScopeRegistry)
                    : Unresolved(BindingKind.Function, target.Name, "missing-function");
            }

            if (OwnWorkflows(ownerKey).Contains(target.Name))
                return Resolved(BindingKind.Workflow, target.Name, BindingResolution.ScopeOfOwner(ownerKey));
            if (_sharedWorkflows.Contains(target.Name))
                return Resolved(BindingKind.Workflow, target.Name, BindingResolution.ScopeShared);
            return Unresolved(BindingKind.Workflow, target.Name, "missing-workflow");
        }

        // legacy 裸名：按「注册库 → 本目标 workflows → shared」推断（兼容期；计数只降不升）。
        Interlocked.Increment(ref _legacyBareNames);
        if (_isFunction(target.Name))
            return Resolved(BindingKind.Function, target.Name, BindingResolution.ScopeRegistry);
        if (OwnWorkflows(ownerKey).Contains(target.Name))
            return Resolved(BindingKind.Workflow, target.Name, BindingResolution.ScopeOfOwner(ownerKey));
        if (_sharedWorkflows.Contains(target.Name))
            return Resolved(BindingKind.Workflow, target.Name, BindingResolution.ScopeShared);
        return Unresolved(BindingKind.Function, target.Name, "missing-function-or-workflow");
    }

    private IReadOnlySet<string> OwnWorkflows(string ownerKey)
        => _workflowsByOwner.TryGetValue(ownerKey ?? string.Empty, out var set) ? set : EmptySet;

    private static BindingResolution Resolved(BindingKind kind, string name, string scope)
        => new(true, kind, name, scope, null);

    private static BindingResolution Unresolved(BindingKind kind, string name, string reason)
        => new(false, kind, name, string.Empty, reason);
}
