#nullable enable

using System;
using ECS.Core;
using FrameworkAbstractions.WinFormsAbstractions;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS.Components;

namespace FrontEndDriven.ControlLookup;

/// <summary>
/// 活动作用域上下文（Phase A）：AppServiceProvider 注册的单例，记录"命令当前应作用的渲染 scope"。
/// 由脚本 load-config-show / load 命令在加载配置时置为目标 scope；命令寻址据此优先在活动 scope 内解析。
/// </summary>
public sealed class ScopeContext : IScopeContext
{
    private string? _currentScope;

    public string? CurrentScope
    {
        get => _currentScope;
        set => _currentScope = string.IsNullOrWhiteSpace(value) ? null : value;
    }
}

/// <summary>作用域命中策略：跨作用域回退必须由**调用点显式选择**，不能是全局默认。</summary>
public enum ScopeMatchPolicy
{
    /// <summary>只在活动 scope 内解析；未命中即未命中（事件分发用：拒绝跨作用域串写）。</summary>
    Strict,

    /// <summary>活动 scope 未命中时回退全局首匹配并记跨作用域诊断（命令/脚本寻址的兼容语义）。</summary>
    FallbackGlobal,
}

/// <summary>作用域解析命中类型。</summary>
public enum ScopeMatchKind
{
    /// <summary>按策略命中（活动 scope 内，或未启用 scope 过滤的全局命中）。</summary>
    Hit,

    /// <summary>活动 scope 未命中、全局命中，但策略为 <see cref="ScopeMatchPolicy.Strict"/> → 拒绝。</summary>
    ScopeMismatch,

    /// <summary>任何 scope 内都不存在。</summary>
    Missing,
}

/// <summary>作用域解析结果：命中/跨作用域拒绝/缺失三态，调用方无从「拿到 null 当成功」。</summary>
public readonly record struct ScopeResolution(Entity? Entity, ScopeMatchKind Kind, string? HitScope)
{
    public bool IsHit => Kind == ScopeMatchKind.Hit;

    public static ScopeResolution Hit(Entity entity, string? scope) =>
        new(entity, ScopeMatchKind.Hit, scope);

    public static ScopeResolution Mismatch(string? hitScope) =>
        new(null, ScopeMatchKind.ScopeMismatch, hitScope);

    public static ScopeResolution Missing() =>
        new(null, ScopeMatchKind.Missing, null);
}

/// <summary>
/// 作用域感知实体解析（Phase A·P6 基础）：命令按名解析实体时，优先在活动 scope 内查找；
/// 是否允许回退全局由 <see cref="ScopeMatchPolicy"/> 在调用点显式决定，并记录跨作用域诊断，
/// 让「脚本点 ClineBrowser.clearButton 误中 MainLayout.clearButton」这类串扰变得可见、可审计。
/// 消费方：EcsStateAccessor / EcsEventBus 的 FindEntityByName（命令 get/set/click 的统一寻址点）。
/// </summary>
public static class ScopeAwareResolver
{
    /// <summary>
    /// 作用域感知解析（兼容入口，等价于 <see cref="ScopeMatchPolicy.FallbackGlobal"/>）。
    /// scopeContext 为 null（未装配）时退化为无 scope 过滤的全局首匹配（旧行为）。
    /// </summary>
    public static Entity? ResolveEntity(EntityQueryService query, IScopeContext? scopeContext, string controlName)
        => Resolve(query, scopeContext, controlName, ScopeMatchPolicy.FallbackGlobal).Entity;

    /// <summary>
    /// 作用域感知解析：活动 scope 命中 → Hit；未命中时按策略决定「回退全局」或「ScopeMismatch 拒绝」。
    /// </summary>
    public static ScopeResolution Resolve(
        EntityQueryService query,
        IScopeContext? scopeContext,
        string controlName,
        ScopeMatchPolicy policy)
    {
        if (query == null || string.IsNullOrWhiteSpace(controlName))
            return ScopeResolution.Missing();

        var active = scopeContext?.CurrentScope;
        if (string.IsNullOrWhiteSpace(active))
        {
            var any = query.FindByName(controlName);
            return any != null ? ScopeResolution.Hit(any.Value, null) : ScopeResolution.Missing();
        }

        var inScope = query.FindByName(controlName, active);
        if (inScope != null)
            return ScopeResolution.Hit(inScope.Value, active);

        // 活动 scope 未命中 → 诊断目标实际命中的 scope（串扰可见化）。
        var global = query.FindByName(controlName);
        if (global == null)
            return ScopeResolution.Missing();

        var hitScope = query.EntityManager.TryGetComponent<ScopeComponent>(global.Value, out var sc)
            ? sc.Scope
            : "(未知)";

        if (policy == ScopeMatchPolicy.Strict)
        {
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_scope_mismatch",
                new { controlName, activeScope = active, hitScope });
            return ScopeResolution.Mismatch(hitScope);
        }

        FrontEndDrivenLog.Log("ScopeAwareResolver_cross_scope_fallback",
            new { controlName, activeScope = active, hitScope });
        return ScopeResolution.Hit(global.Value, hitScope);
    }
}
