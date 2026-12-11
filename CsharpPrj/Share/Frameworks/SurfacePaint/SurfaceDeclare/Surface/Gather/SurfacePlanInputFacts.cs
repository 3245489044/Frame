#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Card.Contract.Plan;
using Modules.Frameworks.SurfaceEffectivePlan;
using Share.SurfacePaint.Ambient;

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

    /// <summary>HTML 主视图名；其他载体保持 null。</summary>
    public string? PrimaryViewerName { get; init; }

    /// <summary>实际解析出的页底视图键；未解析或聚合路径为 null。</summary>
    public string? ResolvedPageViewKey { get; init; }

    /// <summary>主视图是否解析成功（解析成功但决策缺失仍为 true，由 <see cref="DecisionMiss"/> 单独计数）。</summary>
    public bool PageViewResolved { get; init; }

    /// <summary>解析出的视图是否缺少逐视图决策。</summary>
    public bool DecisionMiss { get; init; }

    /// <summary>最终页底裁决种类/原因与实际出口、合成能力。</summary>
    public string? PageDecisionKind { get; init; }

    /// <summary>主视图、全部逐视图决策、视图结构与页场结构的规范签名。</summary>
    public string? PagePresentationFingerprint { get; init; }

    /// <summary>追加 HTML 展示事实，不改变声明/宿主/页色等基础事实。</summary>
    public SurfacePlanInputFacts WithPagePresentation(SurfacePlanHtmlPresentation presentation)
        => this with
        {
            PrimaryViewerName = presentation.PrimaryViewerName,
            ResolvedPageViewKey = presentation.ResolvedViewKey,
            PageViewResolved = presentation.ViewResolved,
            DecisionMiss = presentation.DecisionMiss,
            PageDecisionKind = presentation.DecisionKind,
            PagePresentationFingerprint = presentation.Fingerprint,
        };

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
        yield return new("page.primary-viewer", PrimaryViewerName);
        yield return new("page.resolved-view", ResolvedPageViewKey);
        yield return new("page.view-resolved", PageViewResolved.ToString());
        yield return new("page.decision-miss", DecisionMiss.ToString());
        yield return new("page.decision-kind", PageDecisionKind);
        yield return new("page.presentation", PagePresentationFingerprint);
    }
}

/// <summary>
/// Host 无关的主视图上下文：HtmlSurface 在调用 ResolvePlan 前设置，计划构建器据此把主视图事实纳入指纹。
/// <para>使用 AsyncLocal 而非进程静态字段，避免多窗口/异步解析互相覆盖；Dispose 恢复上一层值。</para>
/// </summary>
public static class SurfacePlanPageViewContext
{
    private static readonly AsyncLocal<string?> CurrentViewer = new();

    public static string? CurrentPrimaryViewerName => CurrentViewer.Value;

    public static IDisposable UsePrimaryViewer(string? primaryViewerName)
    {
        var previous = CurrentViewer.Value;
        CurrentViewer.Value = primaryViewerName;
        return new Scope(previous);
    }

    private sealed class Scope : IDisposable
    {
        private string? _previous;
        private bool _disposed;

        public Scope(string? previous) => _previous = previous;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentViewer.Value = _previous;
        }
    }
}

/// <summary>
/// HTML 主视图页底展示裁决（P1/P2 唯一同源实现）：显式/唯一视图解析、未命中 fail-safe、
/// 多视图合取聚合以及结构指纹都在这里完成。
/// </summary>
public sealed record SurfacePlanHtmlPresentation(
    string? PrimaryViewerName,
    string? ResolvedViewKey,
    bool ViewResolved,
    bool DecisionMiss,
    UiPageDecision PageDecision,
    string DecisionKind,
    string PageFieldFingerprint,
    string Fingerprint)
{
    /// <summary>从已构建计划读取；与计划装配期使用同一算法。</summary>
    public static SurfacePlanHtmlPresentation Resolve(
        SurfacePlanBundle plan,
        string? primaryViewerName)
        => Resolve(
            primaryViewerName,
            plan.Views,
            plan.WindowPageDecision,
            plan.PageDecisions,
            plan.Tokens);

    public static SurfacePlanHtmlPresentation Resolve(
        string? primaryViewerName,
        IReadOnlyDictionary<string, ResolvedSurface> views,
        UiPageDecision windowPageDecision,
        IReadOnlyDictionary<string, UiPageDecision> pageDecisions,
        IReadOnlyDictionary<string, string> tokens)
    {
        var pageView = UiViewKeyPolicy.Resolve(primaryViewerName, views.Keys.ToList());
        var decisionMiss = pageView.Resolved && !pageDecisions.ContainsKey(pageView.ViewKey!);
        UiPageDecision pageDecision;
        if (pageView.Resolved)
        {
            pageDecision = pageDecisions.TryGetValue(pageView.ViewKey!, out var resolved)
                ? resolved
                : new UiPageDecision(
                    windowPageDecision.PageColorArgb,
                    UiHtmlBodyKind.Opaque,
                    UiWriteOutlet.CssBackground,
                    UiCarrierComposition.None,
                    UiReason.Format(UiPresentationPolicy.ReasonOpaqueUndeclaredView, pageView.ViewKey ?? "-"));
        }
        else
        {
            pageDecision = Aggregate(views.Keys, pageDecisions, windowPageDecision);
        }

        var decisionKind = DecisionKey(pageDecision);
        var ambient = SurfaceAmbientPageFieldPolicy.HtmlCss.Resolve(tokens);
        var pageFieldFingerprint = SurfaceAmbientPageFieldPolicy.HtmlCss.Fingerprint(ambient);
        var fields = new List<(string, string?)>(16 + views.Count * 3)
        {
            ("primary", primaryViewerName),
            ("resolved-view", pageView.Resolved ? pageView.ViewKey : null),
            ("view-resolved", pageView.Resolved.ToString()),
            ("decision-miss", decisionMiss.ToString()),
            ("selected", decisionKind),
            ("window", DecisionKey(windowPageDecision)),
            ("page-field", pageFieldFingerprint),
        };

        // 主视图未解析时会走聚合；仍把全部视图键与逐视图页底结论纳入门闩。
        // 不使用 ResolvedSurface.Fingerprint：它含 profile/overrides，普通换档不应被误判为视图结构变化。
        foreach (var key in views.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            fields.Add(("view.key." + key, key));
            fields.Add(("view.decision." + key,
                pageDecisions.TryGetValue(key, out var decision) ? DecisionKey(decision) : "missing"));
        }

        // 页场的非颜色结构参数也属于实际 CSS 投影；指针/光态与 GDI 几何不在这里。
        foreach (var key in new[]
                 {
                     "ambient_radial_alpha", "ambient_radial_radius",
                     "glass_edge_light", "ambient_ribbon_alpha",
                 })
        {
            tokens.TryGetValue(key, out var value);
            fields.Add(("page-field.token." + key, value));
        }

        return new SurfacePlanHtmlPresentation(
            primaryViewerName,
            pageView.Resolved ? pageView.ViewKey : null,
            pageView.Resolved,
            decisionMiss,
            pageDecision,
            decisionKind,
            pageFieldFingerprint,
            SurfacePlanFingerprint.Compute(fields.ToArray()));
    }

    public static string DecisionKey(UiPageDecision decision)
        => string.Join(
            "/",
            decision.PageColorArgb?.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) ?? "-",
            decision.HtmlBody,
            decision.Outlet,
            decision.Composition,
            decision.Reason);

    /// <summary>
    /// 多视图合取：**委托唯一实现** <see cref="SurfacePlanBundle.Conjoin"/>，规则不在此另写一遍。
    /// <para>主视图未解析时页底结论由此得出：主语是「全部视图」，阻断视图只作为成分出现在原因码里
    /// （旧实现在此复制了一份「首个 Opaque 视图原样返回」，与 <c>PageDecisionForPage</c> 构成两处同规则）。</para>
    /// <para>空表 fail-safe 仍是「显式 Opaque + undeclared-view」，不吃窗口级上限。</para>
    /// </summary>
    private static UiPageDecision Aggregate(
        IEnumerable<string> viewOrder,
        IReadOnlyDictionary<string, UiPageDecision> pageDecisions,
        UiPageDecision windowPageDecision)
        => SurfacePlanBundle.Conjoin(
            viewOrder,
            pageDecisions,
            new UiPageDecision(
                windowPageDecision.PageColorArgb,
                UiHtmlBodyKind.Opaque,
                UiWriteOutlet.CssBackground,
                UiCarrierComposition.None,
                UiReason.Format(UiPresentationPolicy.ReasonOpaqueUndeclaredView, "-")));
}
