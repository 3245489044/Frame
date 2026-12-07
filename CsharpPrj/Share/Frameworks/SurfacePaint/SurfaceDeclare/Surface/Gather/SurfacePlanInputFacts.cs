#nullable enable

using System.Collections.Generic;
using Modules.Frameworks.SurfaceEffectivePlan;

namespace Share.Conversation.Rendering.Surface.Gather;

/// <summary>计划构建所需的额外结构事实；所有影响最终计划的字段都进入规范指纹。</summary>
public sealed record SurfacePlanInputFacts(
    string? DeclarationFingerprint = null,
    string? CardDeclarationFingerprint = null,
    string? WindowId = null,
    string? HostCompositionFingerprint = null,
    long CatalogRevision = 0,
    long PageRevision = 0,
    string? DecisionsFingerprint = null)
{
    public static SurfacePlanInputFacts Empty { get; } = new();

    /// <summary>从已解析宿主合成事实构造稳定键；不包含背板版本、指针位置或实时光样。</summary>
    public static SurfacePlanInputFacts FromHostFacts(
        SurfaceHostFactsSnapshot? facts,
        string? declarationFingerprint = null,
        string? cardDeclarationFingerprint = null,
        string? windowId = null,
        long catalogRevision = 0,
        long pageRevision = 0)
    {
        if (facts is null)
        {
            return new SurfacePlanInputFacts(
                declarationFingerprint, cardDeclarationFingerprint, windowId, null, catalogRevision, pageRevision);
        }

        var composition = facts.Composition;
        var budget = facts.Budget;
        var key = SurfacePlanFingerprint.Compute(
            ("composition.mode", composition.Mode.ToString()),
            ("composition.alpha", composition.AlphaMode.ToString()),
            ("composition.ownerDraw", composition.SupportsOwnerDraw.ToString()),
            ("composition.gpu", composition.SupportsGpuComposition.ToString()),
            ("composition.desktopBackdrop", composition.SupportsDesktopBackdrop.ToString()),
            ("composition.reason", composition.Reason ?? string.Empty),
            ("admission", facts.Admission.ToString()),
            ("declaredTier", facts.DeclaredTierOrNull?.ToString() ?? string.Empty),
            ("budget.declared", facts.BudgetDeclared.ToString()),
            ("budget.quality", budget.Quality.ToString()),
            ("budget.maxPixels", budget.MaxPixels.ToString()),
            ("budget.maxBlurSigma", budget.MaxBlurSigma.ToString("R", System.Globalization.CultureInfo.InvariantCulture)),
            ("budget.intervalMs", budget.IntervalMs.ToString()),
            ("budget.maxReadbackLatencyMs", budget.MaxReadbackLatencyMs.ToString()),
            // 只编码结构状态，不编码每拍变化的纹理 Version/坐标/Content。
            ("backdrop.kind", facts.Backdrop.Kind.ToString()),
            ("backdrop.state", facts.Backdrop.State.ToString()),
            ("backdrop.contentState", facts.Backdrop.ContentState.ToString()),
            ("backdrop.transport", facts.Backdrop.Transport ?? string.Empty),
            ("backdrop.reason", facts.Backdrop.Reason ?? string.Empty));

        return new SurfacePlanInputFacts(
            declarationFingerprint,
            cardDeclarationFingerprint,
            windowId,
            key,
            catalogRevision,
            pageRevision);
    }

    public IEnumerable<KeyValuePair<string, string?>> ToFields()
    {
        yield return new("declaration.frame", DeclarationFingerprint);
        yield return new("declaration.card", CardDeclarationFingerprint);
        yield return new("scope.window", WindowId);
        yield return new("host.composition", HostCompositionFingerprint);
        yield return new("catalog.revision", CatalogRevision.ToString());
        yield return new("page.revision", PageRevision.ToString());
        yield return new("decisions", DecisionsFingerprint);
    }
}
