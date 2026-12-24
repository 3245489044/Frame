namespace Modules.Frameworks.BaseContextKernel;

public enum TemplateSelectionKind
{
    ProjectExplicit = 0,
    FrameworkExplicit = 1,
    Scope = 2,
    Fallback = 3,
}

public sealed record TemplateSelection<TTemplate>(
    TTemplate Template,
    TemplateSelectionKind Kind,
    bool ExplicitNotFound = false) where TTemplate : class;

/// <summary>
/// 通用模板选择算法：显式标识（项目源优先、框架源次之）→ 作用域列表（模块键精确匹配优先、否则首项）→ 兜底模板。
/// 模板来源与负载由宿主端口提供，选择顺序与命中规则在框架统一实现。
/// </summary>
public static class ContextTemplateSelector
{
    public static TemplateSelection<TTemplate> Resolve<TTemplate>(
        string? explicitId,
        string? moduleKey,
        IReadOnlyList<string>? objectKinds,
        Func<string, TTemplate?>? getProjectExplicit,
        Func<string, TTemplate?>? getFrameworkExplicit,
        Func<string, IReadOnlyList<string>?, IReadOnlyList<TTemplate>>? listForScope,
        Func<TTemplate, string?> moduleKeyOf,
        TTemplate fallback) where TTemplate : class
    {
        ArgumentNullException.ThrowIfNull(moduleKeyOf);
        ArgumentNullException.ThrowIfNull(fallback);

        if (!string.IsNullOrWhiteSpace(explicitId))
        {
            var selected = getProjectExplicit?.Invoke(explicitId!);
            if (selected is not null)
                return new TemplateSelection<TTemplate>(selected, TemplateSelectionKind.ProjectExplicit);
            selected = getFrameworkExplicit?.Invoke(explicitId!);
            if (selected is not null)
                return new TemplateSelection<TTemplate>(selected, TemplateSelectionKind.FrameworkExplicit);
            return new TemplateSelection<TTemplate>(fallback, TemplateSelectionKind.Fallback, ExplicitNotFound: true);
        }

        if (!string.IsNullOrWhiteSpace(moduleKey))
        {
            var scoped = listForScope?.Invoke(moduleKey!, objectKinds);
            if (scoped is { Count: > 0 })
            {
                var selected = scoped.FirstOrDefault(t =>
                                   !string.IsNullOrWhiteSpace(moduleKeyOf(t))
                                   && string.Equals(moduleKeyOf(t), moduleKey!.Trim(), StringComparison.OrdinalIgnoreCase))
                               ?? scoped[0];
                return new TemplateSelection<TTemplate>(selected, TemplateSelectionKind.Scope);
            }
        }

        return new TemplateSelection<TTemplate>(fallback, TemplateSelectionKind.Fallback);
    }
}
