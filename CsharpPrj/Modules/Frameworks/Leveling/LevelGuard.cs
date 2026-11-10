#nullable enable

using System;

namespace Modules.Leveling;

/// <summary>一次放行/拦截判决；被拒时携带可定位违规（运行期为 <c>file:line</c> 缺失，<c>RuleId</c> 仍必填）。</summary>
public readonly record struct GuardDecision(bool IsAllowed, LevelingViolation? Violation)
{
    /// <summary>放行。</summary>
    public static GuardDecision Allow() => new(true, null);

    /// <summary>拦截并绑定违规。</summary>
    public static GuardDecision Deny(LevelingViolation violation)
        => new(false, violation ?? throw new ArgumentNullException(nameof(violation)));

    /// <summary>被拒即抛；放行时无副作用。</summary>
    public void ThrowIfDenied()
    {
        if (!IsAllowed && Violation is not null)
        {
            throw new LevelingViolationException(Violation);
        }
    }
}

/// <summary>
/// 运行期唯一守卫面（调用边界放行/拦截）。**不读文件、不解析 JSON、不做反射**——只读装配期快照
/// <see cref="LevelCatalog"/> 与可选 <see cref="LevelResourceRegistry"/>。
/// <para>默认姿态：调用方未定级 ⇒ 拒绝；被调用面要求高于调用方 ⇒ 拒绝；资源未登记 ⇒ 拒绝。</para>
/// </summary>
public sealed class LevelGuard
{
    private readonly Level? _caller;

    /// <summary>绑定已定级调用方。</summary>
    public LevelGuard(LevelCatalog catalog, Level caller, LevelResourceRegistry? resources = null)
    {
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _caller = caller;
        Resources = resources;
    }

    /// <summary>未定级调用方（所有授权请求都会被拒绝）。</summary>
    public LevelGuard(LevelCatalog catalog, LevelResourceRegistry? resources = null)
    {
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _caller = null;
        Resources = resources;
    }

    /// <summary>声明快照。</summary>
    public LevelCatalog Catalog { get; }

    /// <summary>可选资源登记表。</summary>
    public LevelResourceRegistry? Resources { get; }

    /// <summary>调用方是否已定级。</summary>
    public bool IsClassified => _caller.HasValue;

    /// <summary>调用方级别（未定级为 <c>null</c>）。</summary>
    public Level? Caller => _caller;

    /// <summary>从环境作用域构造（<see cref="LevelScope.Current"/> 为空 ⇒ 未定级守卫）。</summary>
    public static LevelGuard FromAmbient(LevelCatalog catalog, LevelResourceRegistry? resources = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return LevelScope.TryGet(out var level)
            ? new LevelGuard(catalog, level, resources)
            : new LevelGuard(catalog, resources);
    }

    /// <summary>
    /// 调用授权：调用方秩 ≥ <paramref name="required"/> 才放行。
    /// </summary>
    /// <param name="required">被调用面要求的最低级别。</param>
    /// <param name="operation">操作标识（出现在违规 Detail）。</param>
    /// <param name="ruleId">该 API 的声明依据（缺省 <c>(runtime-call)</c>）。</param>
    public GuardDecision AuthorizeCall(Level required, string operation, string? ruleId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        if (_caller is null)
        {
            return GuardDecision.Deny(new LevelingViolation(
                LevelingCodes.CallerUnclassified,
                LevelingViolationKind.CallerUnclassified,
                LevelingSeverity.Error,
                string.IsNullOrWhiteSpace(ruleId) ? "(runtime-call)" : ruleId!,
                null,
                0,
                $"调用 '{operation}' 时无级别上下文（必须在调用边界进入 LevelScope）"));
        }

        var caller = _caller.Value;
        if (!Catalog.Policy.IsCallAllowed(caller, required))
        {
            return GuardDecision.Deny(new LevelingViolation(
                LevelingCodes.UnauthorizedCall,
                LevelingViolationKind.UnauthorizedCall,
                LevelingSeverity.Error,
                string.IsNullOrWhiteSpace(ruleId) ? "(runtime-call)" : ruleId!,
                null,
                0,
                $"越权调用：调用方 {LevelFacts.Name(caller)}（秩 {LevelFacts.Rank(caller)}） "
                + $"< 要求 {LevelFacts.Name(required)}（秩 {LevelFacts.Rank(required)}）：'{operation}'",
                caller));
        }

        return GuardDecision.Allow();
    }

    /// <summary>调用授权；被拒即抛。</summary>
    public void DemandCall(Level required, string operation, string? ruleId = null)
        => AuthorizeCall(required, operation, ruleId).ThrowIfDenied();

    /// <summary>
    /// 状态/资源触碰授权（级别取自 <see cref="Resources"/> 登记）。
    /// 未登记资源或无登记表 ⇒ <c>G-007</c> 拒绝。
    /// </summary>
    public GuardDecision AuthorizeState(string resource, string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        if (_caller is null)
        {
            return GuardDecision.Deny(new LevelingViolation(
                LevelingCodes.CallerUnclassified,
                LevelingViolationKind.CallerUnclassified,
                LevelingSeverity.Error,
                "(runtime-state)",
                null,
                0,
                $"触碰资源 '{resource}'（'{operation}'）时无级别上下文"));
        }

        var resourceRule = string.Empty;
        if (Resources is null || !Resources.TryGet(resource, out var minimum, out resourceRule))
        {
            return GuardDecision.Deny(new LevelingViolation(
                LevelingCodes.UnregisteredResource,
                LevelingViolationKind.UnregisteredResource,
                LevelingSeverity.Error,
                string.IsNullOrWhiteSpace(resourceRule) ? "(resource-registry)" : resourceRule,
                null,
                0,
                $"资源 '{resource}' 未登记最低级别，拒绝触碰（'{operation}'）"));
        }

        return CheckStateAccess(_caller.Value, resource, minimum, resourceRule, operation);
    }

    /// <summary>状态/资源触碰授权（显式给定最低级别；用于尚未进入登记表的边界）。</summary>
    public GuardDecision AuthorizeState(string resource, Level minimum, string operation, string? ruleId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        if (_caller is null)
        {
            return GuardDecision.Deny(new LevelingViolation(
                LevelingCodes.CallerUnclassified,
                LevelingViolationKind.CallerUnclassified,
                LevelingSeverity.Error,
                string.IsNullOrWhiteSpace(ruleId) ? "(runtime-state)" : ruleId!,
                null,
                0,
                $"触碰资源 '{resource}'（'{operation}'）时无级别上下文"));
        }

        return CheckStateAccess(
            _caller.Value,
            resource,
            minimum,
            string.IsNullOrWhiteSpace(ruleId) ? "(runtime-state)" : ruleId!,
            operation);
    }

    /// <summary>状态/资源触碰授权；被拒即抛。</summary>
    public void DemandState(string resource, string operation)
        => AuthorizeState(resource, operation).ThrowIfDenied();

    private GuardDecision CheckStateAccess(Level caller, string resource, Level minimum, string ruleId, string operation)
    {
        if (!Catalog.Policy.IsStateAccessAllowed(caller, minimum))
        {
            return GuardDecision.Deny(new LevelingViolation(
                LevelingCodes.UnauthorizedStateAccess,
                LevelingViolationKind.UnauthorizedStateAccess,
                LevelingSeverity.Error,
                ruleId,
                null,
                0,
                $"越权触碰状态：调用方 {LevelFacts.Name(caller)}（秩 {LevelFacts.Rank(caller)}） "
                + $"< 资源 '{resource}' 最低 {LevelFacts.Name(minimum)}（秩 {LevelFacts.Rank(minimum)}）：'{operation}'",
                caller));
        }

        return GuardDecision.Allow();
    }
}
