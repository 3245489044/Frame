#nullable enable

using System;
using System.Collections.Concurrent;
using Card.Contract.Plan;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Modules.Governance;
using Plate.HtmlViewer;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using Share.Conversation.Rendering.Surface.Gather;
using Share.Conversation.Rendering.Surface.Selection;
using Share.SurfacePaint;
using Share.SurfacePaint.Appearance;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.FramePlan;
using Share.SurfacePaint.Materials;
using SurfaceMaterial.Framework;
using SurfacePaint.Contracts;
using UiBackend;
using UiBackend.Html;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <summary>
/// 声明主题绑定机制（唯一实现）：把已解析声明投影成 CSS 模块、注册到资产层、推送到存活页面，
/// 并由换档 / 光帧 / 内容写入三类事件驱动重投影。
/// <para>宿主差异（声明来源、计划解析、材质发布、刷新提交、诊断词表）全部经 <see cref="ISurfaceThemeHost"/> /
/// <see cref="ISurfaceThemeObserver"/> 注入；本类零宿主类型引用。</para>
/// <para>状态唯一属主 = 本文件；其余 partial 文件只放方法、零字段。</para>
/// </summary>
public static partial class SurfaceThemeRuntime
{
    private static ISurfaceThemeHost? _host;
    private static ISurfaceThemeObserver? _observer;

    /// <summary>
    /// 部件键唯一来源接线：DOM 的 <c>data-surface-part</c> 与 CSS 部件规则都读
    /// <see cref="SurfaceContractCatalog.Current"/>（延迟委托，目录之后发布也能读到）。
    /// </summary>
    static SurfaceThemeRuntime()
    {
        HtmlSurfacePartResolver.Configure(type => SurfaceContractCatalog.Current.Binding(type)?.ComponentId);
        // 部件词表同源：DOM 的 data-part 与 CSS 部件态都读同一份输入面计划。
        HtmlSurfacePartResolver.ConfigureParts(HtmlSurfacePartCatalog.ElementParts);
    }

    /// <summary>已绑定键（声明指纹 + 档 + 光样签名）；同键第二次绑定被抑制。</summary>
    private static readonly ConcurrentDictionary<string, byte> BoundKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Bind/P1 的发布串行门。请求序号在读取声明前取得，真正进入临界区时若已有更新请求完成，
    /// 旧请求直接弃权；锁内仍检查已服务序号，防止 AppearanceSwitch 同步回调造成同线程重入后旧代回写。
    /// </summary>
    private static readonly object ThemePublicationGate = new();
    private static long _themeRequestSequence;
    private static long _servedThemeSequence;

    /// <summary>最近一次 P2 实际采用的主视图页底/页场裁决；P1 只有在计划与展示签名都未变时才复用。</summary>
    private static string? _lastPagePresentationKey;
    private static bool _lastBodyTransparent;

    private static int _themeBindCount;

    /// <summary>已订阅宿主的唯一换档入口（一次；换档后由本类失效宿主侧缓存）。</summary>
    private static int _switchSubscribed;

    /// <summary>最近一次绑定的主题 CSS 文本（整页重写后按它重推；空 ⇒ 未绑定）。</summary>
    private static volatile string _lastThemeCss = string.Empty;

    /// <summary>最近一次的令牌变量块（P1 只替换这一份）。</summary>
    private static volatile string _lastTokenCss = string.Empty;

    /// <summary>最近一次的单元类规则（声明不变即整段复用）。</summary>
    private static volatile string _lastPartsCss = string.Empty;

    /// <summary>最近一次的表面/材质段（材质引用集合不变即整段复用）。</summary>
    private static volatile string _lastSurfaceCss = string.Empty;

    /// <summary>声明指纹（类规则失效判据；不含皮肤/档位）。</summary>
    private static volatile string _lastDeclKey = string.Empty;

    /// <summary>令牌档位键（变量块失效判据）。</summary>
    private static volatile string _lastTokenKey = string.Empty;

    /// <summary>材质引用集合键（P2 结构换档判据）。</summary>
    private static volatile string _lastMaterialKey = string.Empty;

    /// <summary>上次完整重投影时的计划输入指纹；P1 不得越过任何帧参数变化。</summary>
    private static volatile string _lastPlanFingerprint = string.Empty;

    /// <summary>当前生效皮肤（CSS 令牌与 DOM 主题共用的唯一取值；空 ⇒ 未绑定）。</summary>
    private static string? _currentSkin;

    /// <summary>当前生效皮肤（DOM 主题解析与本机制的令牌解析同源，禁各读一次档位）。</summary>
    public static string CurrentSkin => Volatile.Read(ref _currentSkin) ?? string.Empty;

    private static int _tokensOnlySwitchCount;

    /// <summary>页底决策未命中累计（视图键与计划视图键不一致 ⇒ 只落到窗口级上限）。</summary>
    private static int _pageDecisionMissCount;

    /// <summary>页底决策未命中次数（0 = 无键域漂移；非 0 = 解析出的视图键不在计划里，需查键域对齐）。</summary>
    public static int PageDecisionMissCount => Volatile.Read(ref _pageDecisionMissCount);

    private static readonly ConcurrentDictionary<string, int> PageDecisionReasons = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> PageDecisionReasonsLogged = new(StringComparer.Ordinal);
    private static string? _lastPageDecisionReason;

    /// <summary>页底决策原因码计数（**诊断出口**：键 = 原因码，值 = 出现次数；降级不再静默）。</summary>
    public static IReadOnlyDictionary<string, int> PageDecisionReasonCounts
    {
        get
        {
            var snapshot = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var pair in PageDecisionReasons) snapshot[pair.Key] = pair.Value;
            return snapshot;
        }
    }

    /// <summary>最近一次页底决策原因码（空 ⇒ 尚未产出决策）。</summary>
    public static string LastPageDecisionReason
        => Volatile.Read(ref _lastPageDecisionReason) ?? string.Empty;

    /// <summary>
    /// 页底决策原因码出口（**唯一写点**）：分码计数 + 同码只落一次诊断行（防每帧刷屏）。
    /// </summary>
    /// <param name="decision">页底决策。</param>
    /// <param name="viewKey">命中的视图键（未命中 ⇒ null）。</param>
    private static void RecordPageDecision(UiPageDecision decision, string? viewKey)
    {
        var reason = string.IsNullOrWhiteSpace(decision.Reason) ? "-" : decision.Reason;
        Volatile.Write(ref _lastPageDecisionReason, reason);
        PageDecisionReasons.AddOrUpdate(reason, 1, static (_, value) => value + 1);
        if (!PageDecisionReasonsLogged.TryAdd(reason, 0)) return;
        SurfaceCompatLog.Log("SurfaceThemeRuntime_page_decision", new
        {
            reason,
            view = string.IsNullOrWhiteSpace(viewKey) ? "-" : viewKey,
            body = decision.HtmlBody.ToString(),
            composition = decision.Composition.ToString(),
        });
    }
    private static int _lastTokensOnlyBytes;

    /// <summary>P1（令牌单换档）次数：材质目录未重建、类规则未重算的换档计数。</summary>
    public static int TokensOnlySwitchCount => Volatile.Read(ref _tokensOnlySwitchCount);

    /// <summary>最近一次 P1 推送的字节数（判据：应远小于整份主题）。</summary>
    public static int LastTokensOnlyBytes => Volatile.Read(ref _lastTokensOnlyBytes);

    /// <summary>逐 viewer 上次推送的主题签名（CSS 文本哈希）；值未变不碰 DOM。</summary>
    private static readonly ConcurrentDictionary<Guid, string> _pushedTheme = new();

    /// <summary>逐 WebView 的内容帧协调器；Revision/Fingerprint 只在同一 viewer 内比较。</summary>
    private static readonly ConcurrentDictionary<Guid, SurfaceFrameCommitCoordinator> _themeFrameCommits = new();

    /// <summary>当前主题材质帧信封（整份 CSS 的表面段；无材质文档时为 null）。</summary>
    private static volatile SurfaceFrameEnvelope? _currentThemeFrame;

    /// <summary>查询某 WebView 最近一次主题帧提交回执（诊断/验收；不触发推送）。</summary>
    public static bool TryLatestFrameCommit(Guid viewerInstanceId, out SurfaceFrameCommitResult? result)
    {
        if (_themeFrameCommits.TryGetValue(viewerInstanceId, out var coordinator))
        {
            result = coordinator.LatestResult;
            return result is not null;
        }

        result = null;
        return false;
    }

    /// <summary>
    /// 按「主题签名」记录已落事件的回读指纹（同签名跨 viewer 只落一条；回读变化仍落）。
    /// <para>同一份主题会被推给多个 viewer（会话页 / 日志页 / 宿主页），逐 viewer 去重会把同一次解析记成 N 条。
    /// 这里以签名为键：签名相同且回读一致 ⇒ 已记过；任一 viewer 的回读不同（例如某页未装配）仍各落一条，
    /// 保证「跨页读数分歧」可见，只消除纯重复。</para>
    /// </summary>
    private static readonly ConcurrentDictionary<string, string> _loggedThemeBySignature = new(StringComparer.Ordinal);


    private static long _lastStableLightRevision;

    private static bool _lightSubscribed;
    private static bool _pushSubscribed;
    private static bool _pointerSubscribed;

    /// <summary>指针成员「CSS 相关」签名（权重/半径/色）；位置变化不重投影。</summary>
    private static string _lastPointerCssSignature = string.Empty;

    /// <summary>逐 viewer 上次成功推送的载体坐标签名（InstanceId 隔离，多页面互不串值）。</summary>
    private static readonly ConcurrentDictionary<Guid, string> _pushedAnchor = new();

    /// <summary>逐 viewer 上次「记录过」的载体坐标签名（整页重写后的同值重推不落事件）。</summary>
    private static readonly ConcurrentDictionary<Guid, string> _loggedAnchor = new();

    /// <summary>逐 viewer 是否已注入「HTML 本地读指针」脚本。</summary>
    private static readonly ConcurrentDictionary<Guid, byte> _pointerLocalScript = new();

    /// <summary>已记录过「无帧 ⇒ 锚点回退」的 viewer（每实例一次，防刷屏）。</summary>
    private static readonly ConcurrentDictionary<Guid, byte> _unboundLogged = new();

    /// <summary>已记录过的跨 viewer 同值锚点签名（每签名一次，防刷屏）。</summary>
    private static readonly ConcurrentDictionary<string, byte> _anchorCollisionLogged = new();

    private static int _anchorProbeWritten;

    private static int _viewportRetryStarted;
    private static int _viewportRetryAttempts;

    /// <summary>已排过装后重采样的实例（每实例一次，防自激刷新）。</summary>
    private static readonly ConcurrentDictionary<Guid, byte> _resampleArmed = new();

    /// <summary>已真正执行过重采样的实例（之后关闭不再算「错过」）。</summary>
    private static readonly ConcurrentDictionary<Guid, byte> _resampleDone = new();

    private static int _pushRetryStarted;
    private static int _pushRetryAttempts;

    /// <summary>存活页中主题样式的唯一节点 id（推送 = 替换该节点文本，不整页重载）。</summary>
    private const string LiveThemeStyleId = "sl-surface-theme-live";

    /// <summary>视口重试预算（250ms × 12 ≈ 3s）；耗尽即停，不再刷屏。</summary>
    private const int ViewportRetryLimit = 12;

    /// <summary>装后重采样延迟（ms）。</summary>
    private const int ResampleDelayMs = 1500;

    /// <summary>主题补推预算（250ms × 20 ≈ 5s；覆盖页面导航窗口）。</summary>
    private const int PushRetryLimit = 20;
    private const int PushRetryIntervalMs = 250;

    /// <summary>判据「不适用」哨兵：文档不经容器壳（无槽/无材质类），与「0 命中」严格区分。</summary>
    private const int MaterialNotApplicable = -2;

    /// <summary>判据「未知」哨兵：回读缺 applicable 键，不得当成命中（与 -2「明确不适用」区分）。</summary>
    private const int MaterialUnknown = -1;

    /// <summary>宿主端口与观测端口注册（幂等，首次胜）；任意线程可调，须在任何 Ensure/Rebind 之前完成。</summary>
    public static void Configure(ISurfaceThemeHost host, ISurfaceThemeObserver observer)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(observer);
        if (Interlocked.CompareExchange(ref _host, host, null) is null)
        {
            Interlocked.CompareExchange(ref _observer, observer, null);
        }
    }

    private static ISurfaceThemeHost Host
        => _host ?? throw new InvalidOperationException("surface-theme-host-unbound");

    private static ISurfaceThemeObserver Observer
        => _observer ?? throw new InvalidOperationException("surface-theme-observer-unbound");

    /// <summary>实际绑定次数（诊断/断言）。</summary>
    public static int ThemeBindCount => Volatile.Read(ref _themeBindCount);

    /// <summary>
    /// 结构绑定键（声明键 + 当前档 + 载体）：同键只做一次结构装配（令牌/类规则/材质注册）。
    /// <para>**不含**光样签名与指针：那两个值每拍可随指针移动变化，把它们放进结构键会让门闩对光抖动失效，
    /// 同一次装配被拆成多次完整重建。光/指针的变化由 <see cref="LightBindKey"/> 单独判定。</para>
    /// </summary>
    private static string StructuralBindKey(UiDeclaration ui, SurfaceProgramDeclaration surface)
    {
        // 门闩在 ResolvePlan 之前执行，因此这里必须使用与计划构造一致的完整选择指纹；
        // 不能只看 profile，否则 alpha/density 变化会被“结构未变”早退吞掉。
        var selection = SurfaceSelectionProvider.Current.Select(ViewKey(), Host.CarrierId);
        return LogicalKey.Of(
            "surface-theme-v2",
            DeclarationKey(ui, surface),
            Host.CarrierId,
            selection.Fingerprint,
            SurfaceMaterialCatalog.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            PageColorSource.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>发布资格：必须仍是最新请求代，且没有更高代已经发布完成（重入旧代据此弃权）。</summary>
    private static bool CanPublishThemeGeneration(long requestSequence)
        => requestSequence == Volatile.Read(ref _themeRequestSequence)
           && requestSequence > Volatile.Read(ref _servedThemeSequence);

    /// <summary>已落账后的续推/门闩写入资格：不能被更新的请求代或已完成代超过。</summary>
    private static bool IsCurrentThemeGeneration(long requestSequence)
        => requestSequence == Volatile.Read(ref _themeRequestSequence)
           && requestSequence >= Volatile.Read(ref _servedThemeSequence);

    /// <summary>所有 HTML 计划解析都经过此入口：把主视图名交给计划指纹，但不回读 Host 聚合声明。</summary>
    private static SurfacePlanBundle ResolveHtmlPlan(SurfaceProgramDeclaration surface)
    {
        using var pageView = SurfacePlanPageViewContext.UsePrimaryViewer(Host.PrimaryViewerName);
        return Host.ResolvePlan(Host.CarrierId, surface);
    }

    /// <summary>P1/P2 共用的主视图页底裁决与诊断出口。</summary>
    private static SurfacePlanHtmlPresentation ResolvePagePresentation(SurfacePlanBundle plan)
    {
        var presentation = SurfacePlanHtmlPresentation.Resolve(plan, Host.PrimaryViewerName);
        if (presentation.DecisionMiss)
        {
            // 主视图不在计划（view=absent）：只记未命中，不产出/记录页底结论。
            Interlocked.Increment(ref _pageDecisionMissCount);
            return presentation;
        }

        RecordPageDecision(
            presentation.PageDecision,
            presentation.ViewResolved ? presentation.ResolvedViewKey : null);
        return presentation;
    }

    /// <summary>
    /// 声明指纹**单源**（ui + surface）：结构键、部件类规则键、令牌键共用同一取值，
    /// 不再并列读取宿主 <see cref="ISurfaceThemeHost.DeclarationFingerprint"/> 形成两个失效判据。
    /// </summary>
    private static string DeclarationKey(UiDeclaration ui, SurfaceProgramDeclaration surface)
        => ui.Fingerprint + "|" + (surface.Fingerprint ?? "no-surface");

    /// <summary>光/指针键（光样 StableRevision + 指针 CSS 签名）：与结构键分列，只在真正变化时重投影。</summary>
    private static string LightBindKey()
        => FormattableString.Invariant(
            $"{SurfaceLightRegistry.StableRevision}:{PointerCssSignature(SurfaceLightRegistry.Pointer)}");

    /// <summary>上一次绑定时采用的光/指针键（进程内最近一次，跨页面共享同一光样）。</summary>
    private static string? _lastLightKey;

    /// <summary>指针 CSS 相关签名（权重/半径/色；位置不参与）：绑定键与指针订阅共用同一判据。</summary>
    private static string PointerCssSignature(SurfaceLightEmitter? pointer)
        => pointer is null
            ? "none"
            : FormattableString.Invariant(
                $"{pointer.Value.Weight:F3}:{pointer.Value.RadiusDips:F1}:{pointer.Value.TintArgb:X8}");

    /// <summary>
    /// 重新绑定（换肤/光变）：不清门闩；结构键与光键都未变时幂等返回。
    /// <para>结构键变 ⇒ 全量重投影；仅光键变 ⇒ 只重投影表面段（令牌/类规则沿用上次结果）。</para>
    /// </summary>
    public static void Rebind() => Ensure();

    /// <summary>令牌档位键（声明键 + 皮肤 + 密度 + 覆盖值；类规则不含它）。</summary>
    private static string TokenKey(
        string declarationKey, string skin, string density, IReadOnlyDictionary<string, string>? overrides)
    {
        var key = "ui-tokens:" + declarationKey + ":" + skin + ":" + density;
        if (overrides is null || overrides.Count == 0) return key;

        // 覆盖值（页色端口）变化必须重投影：否则 --bg 会停在旧值上。
        var parts = new List<string>(overrides.Count * 2 + 1) { key };
        foreach (var pair in overrides.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            parts.Add(pair.Key);
            parts.Add(pair.Value);
        }

        return LogicalKey.Of(parts.ToArray());
    }

    /// <summary>
    /// 解析声明作者令牌（**唯一入口**）：两处换档路径共用，任一侧改选择参数不会单边漂移。
    /// </summary>
    private static ResolvedUi ResolveTokens(
        UiDeclaration ui,
        SurfaceProgramDeclaration surface,
        string declarationKey,
        string? skin,
        IReadOnlyDictionary<string, string>? overrides,
        out string tokenKey)
    {
        var resolved = TokenDocument.Merge(ui, surface).ResolveUi(
            string.IsNullOrWhiteSpace(skin) ? null : skin,
            SurfaceSelectionProvider.Current.DensityId,
            overrides);
        tokenKey = TokenKey(declarationKey, resolved.Skin, resolved.Density, overrides);
        return resolved;
    }

    /// <summary>
    /// 页色端口的令牌覆盖（**--bg 唯一写点** = <see cref="SurfaceCssProjector.ProjectTokens"/>）。
    /// </summary>
    /// <param name="ui">UI 声明（需已声明页底令牌）。</param>
    /// <param name="publishedPageColor">页色端口值（null ⇒ 未发布）。</param>
    /// <param name="bodyTransparent">页底决策是否为整页透明。</param>
    private static IReadOnlyDictionary<string, string>? PageTokenOverrides(
        UiDeclaration ui, uint? publishedPageColor, bool bodyTransparent)
    {
        var tokenId = PageBackgroundTokenId();
        if (ui.Token(tokenId) is null) return null;

        string value;
        if (bodyTransparent)
        {
            // body 已裁决透明时，--bg 不得继续被保留的 page_fill 覆盖成不透明色。
            value = "transparent";
        }
        else if (publishedPageColor is { } color)
        {
            value = SurfaceColor.ToCssHexCompact(unchecked((int)color));
        }
        else
        {
            return null;
        }

        return new Dictionary<string, string>(StringComparer.Ordinal) { [tokenId] = value };
    }

    /// <summary>页底令牌 id（角色表单源 = <see cref="TokenRoles"/>；缺登记 ⇒ 显式失败，不猜名字）。</summary>
    private static string PageBackgroundTokenId()
        => TokenRoles.Pairs.First(pair => string.Equals(pair.Role, TokenRoles.PageBackground, StringComparison.Ordinal)).UiToken;

    /// <summary>
    /// 材质引用集合键（P1/P2 判据）：档位的 <c>materials</c> 逐字相等 ⇒ 换的是令牌，不是材质。
    /// <para>不含卫生值（色值/参数）：那些变化由声明指纹引发全量重投影。</para>
    /// <para>组键复用 <see cref="LogicalKey.Of"/>：段内不再用 <c>|</c>/<c>=</c> 手拼，材料名或值含这两个字符时不会碰撞。</para>
    /// </summary>
    private static string MaterialKey(SurfaceProgramDeclaration surface, string profileId)
    {
        var profile = surface.EffectiveProfile(profileId);
        if (profile is null) return "profile-missing:" + profileId;

        var parts = new List<string>(profile.Materials.Count * 2 + 2) { profile.Name };
        foreach (var pair in profile.Materials.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            parts.Add(pair.Key);
            parts.Add(pair.Value);
        }

        parts.Add(profile.Requires);
        return LogicalKey.Of(parts.ToArray());
    }

    /// <summary>
    /// P1（令牌单换档）：材质引用集合逐字相等时只重算令牌快照 → 替换变量块节点。
    /// <para>不重算类规则、不重建材质目录、不重推表面段；返回 false ⇒ 调用方走 P2 全量路径。</para>
    /// </summary>
    /// <param name="profile">本次生效档。</param>
    private static bool TryApplyTokensOnly(string profile)
    {
        var requestSequence = Interlocked.Increment(ref _themeRequestSequence);
        if (!CanPublishThemeGeneration(requestSequence)) return false;
        if (_lastSurfaceCss.Length == 0 || _lastPartsCss.Length == 0) return false;

        var declarations = Host.ReadDeclarations();
        var ui = declarations.Ui;
        var surface = declarations.Surface;
        if (ui is null || surface is null || !ui.IsDeclared) return false;

        if (!string.Equals(MaterialKey(surface, profile), _lastMaterialKey, StringComparison.Ordinal))
        {
            return false;
        }

        // 先解析同一份当前计划：alpha/density/宿主事实可能改变帧步骤，即使材质引用名没变。
        var plan = ResolveHtmlPlan(surface);
        if (!CanPublishThemeGeneration(requestSequence)) return false;
        if (!string.Equals(plan.EffectiveInputFingerprint, _lastPlanFingerprint, StringComparison.Ordinal)
            || _lastPagePresentationKey is null)
        {
            return false;
        }

        // 即使整份计划指纹相同，也重新执行同一主视图裁决；它必须与 P2 上次实际采用的键完全一致，
        // 否则不能只换变量块（可能需要重选 html/body 页场选择器或重建 body 姿态）。
        var presentation = ResolvePagePresentation(plan);
        if (!string.Equals(presentation.Fingerprint, _lastPagePresentationKey, StringComparison.Ordinal))
        {
            return false;
        }

        var skin = SurfaceResolver.SkinForProfile(surface, profile);
        var publishedPageColor = Share.SurfacePaint.PageColorSource.Current;
        var bodyTransparent = presentation.PageDecision.HtmlBody == UiHtmlBodyKind.Transparent;
        var overrides = PageTokenOverrides(ui, publishedPageColor, bodyTransparent);
        var resolved = ResolveTokens(ui, surface, DeclarationKey(ui, surface), skin, overrides, out var key);
        if (string.Equals(key, _lastTokenKey, StringComparison.Ordinal)) return true;

        var tokensCss = SurfaceCssProjector.ProjectTokens(resolved);

        // 发布前再次确认没有更新的 P2/P1 已完成。锁覆盖缓存推进与页面推送；
        // Host 声明只在进入锁前读取，锁内不回读 Host 聚合，避免 Lazy 重入。
        lock (ThemePublicationGate)
        {
            if (!CanPublishThemeGeneration(requestSequence)
                || !string.Equals(_lastPlanFingerprint, plan.EffectiveInputFingerprint, StringComparison.Ordinal)
                || !string.Equals(_lastPagePresentationKey, presentation.Fingerprint, StringComparison.Ordinal)
                || _lastBodyTransparent != bodyTransparent)
            {
                return false;
            }

            // 静态档同步（只重拼字符串，类规则原样复用）：换档后新建页面不落旧令牌。
            HtmlAssetRegistry.RegisterStyleModule(
                SurfaceCssProjector.ModuleName, tokensCss + _lastPartsCss);

            // 缓存只在注册成功之后推进：注册抛异常 ⇒ 下一拍仍会重试（E-01 的顺序约束）。
            _lastTokenKey = key;
            _lastTokenCss = tokensCss;
            _lastThemeCss = tokensCss + _lastPartsCss + _lastSurfaceCss;
            Volatile.Write(ref _currentSkin, resolved.Skin);
            Volatile.Write(ref _servedThemeSequence, Math.Max(requestSequence, Volatile.Read(ref _servedThemeSequence)));

            Interlocked.Increment(ref _tokensOnlySwitchCount);
            Volatile.Write(ref _lastTokensOnlyBytes, tokensCss.Length);
            PushTokensToRenderedPages();
        }

        return true;
    }

    /// <summary>绑定声明主题（宿主入口；未显式传声明时取宿主当前聚拢结果）。</summary>
    /// <param name="ui">已装载的 UI 声明（可空 ⇒ 取宿主当前聚拢结果）。</param>
    /// <param name="surface">已装载的表面程序（可空 ⇒ 取宿主当前聚拢结果）。</param>
    public static void Ensure(UiDeclaration? ui = null, SurfaceProgramDeclaration? surface = null)
    {
        // 在任何声明读取前占位：若另一线程正在 P1/发布，旧代不能在此后覆盖新代。
        var requestSequence = Interlocked.Increment(ref _themeRequestSequence);
        if (ui is null || surface is null)
        {
            // 外部入口：聚合值已完成，读取安全（值工厂内不得走到这里）。
            var declarations = Host.ReadDeclarations();
            ui ??= declarations.Ui;
            surface ??= declarations.Surface;
        }

        if (ui is null || surface is null)
        {
            throw new InvalidOperationException("surface-theme-declaration-unavailable");
        }

        Bind(ui, surface, requestSequence);
    }

    /// <summary>首帧前端口接线（幂等，只做「端口 + 声明视图」，不做主题投影）。</summary>
    public static void EnsureFrameSources() => Host.EnsureFrameSources();

    /// <summary>
    /// 用<b>已解析</b>的声明完成装配。
    /// <para>
    /// 不变式：本方法只在宿主聚合值工厂<b>完成之后</b>被调用，且内部<b>不得回读</b>宿主的聚合结果：
    /// 在 Lazy 值工厂内回读自身会抛重入异常，异常被吞后声明会永久变空。
    /// </para>
    /// </summary>
    internal static void Bind(UiDeclaration ui, SurfaceProgramDeclaration surface)
        => Bind(ui, surface, Interlocked.Increment(ref _themeRequestSequence));

    private static void Bind(
        UiDeclaration ui,
        SurfaceProgramDeclaration surface,
        long requestSequence)
    {
        // 窗口帧视图声明单源：把宿主声明面注入 Frame 端口（幂等；缺失由 Frame 显式回退）。
        EnsureFrameSources();

        // 宿主未装配外观（无启动链）⇒ 用同一入口按已解析声明装配一次（唯一写选择源的地方）。
        if (!SurfaceAppearanceSwitch.IsInstalled)
        {
            SurfaceAppearanceSwitch.Apply(surface, profileId: null, carrierId: Host.CarrierId);
        }

        // 换档通知（宿主唯一入口）：档位已由入口写入选择源并完成装配，这里只失效本侧缓存。
        if (Interlocked.Exchange(ref _switchSubscribed, 1) == 0)
        {
            SurfaceAppearanceSwitch.Applied += OnAppearanceApplied;
        }

        // 两个门闩分列：结构键（声明/档/载体）与光键（StableRevision/指针）任一变化才重投影。
        // 结构未变且光未变 ⇒ 直接返回，不再重复构建同一份主题（同一次装配窗口内 glass_injected 只落一次）。
        // 门闩只在装配成功之后写入（见 try 末尾）：装配失败不得让同键永久早退。
        var structuralKey = StructuralBindKey(ui, surface);
        var structuralChanged = !BoundKeys.ContainsKey(structuralKey);
        var lightKey = LightBindKey();
        if (!structuralChanged && string.Equals(lightKey, _lastLightKey, StringComparison.Ordinal))
        {
            // 幂等早退也视为该代已服务；不能让一个无新产物的请求永久卡住更早但仍在计算的代次。
            Volatile.Write(
                ref _servedThemeSequence,
                Math.Max(requestSequence, Volatile.Read(ref _servedThemeSequence)));
            return;
        }

        Interlocked.Increment(ref _themeBindCount);
        if (!_lightSubscribed)
        {
            _lightSubscribed = true;
            SurfaceLightRegistry.Changed += OnLightChanged;
        }

        if (!_pointerSubscribed)
        {
            _pointerSubscribed = true;
            // 指针是光源集合的独立成员（不顶高整帧 StableRevision）：单独订阅，走既有推送入口，不新增定时器。
            SurfaceLightRegistry.PointerChanged += OnPointerChanged;
        }

        if (!_pushSubscribed)
        {
            _pushSubscribed = true;
            // 整页导航会清掉 inline 锚点：内容写入完成后清缓存并重推（值未变也能落地）。
            HtmlViewerLiveRegistry.ContentWritten += OnViewerContentWritten;
        }

        try
        {
            if (!ui.IsDeclared) return;

            // 计划解析可能经 Host 读取当前声明/决策，必须在发布锁外完成；Bind 本身仍不回读 Host 聚合。
            var plan = ResolveHtmlPlan(surface);

            // 只串行化“计算后的发布”，不把 Host 声明读取/Lazy 聚合或 WinForms 接线放进锁内。
            // 同步回调可能重入并产生更高代次；旧代在提交前弃权，不能把旧 CSS 再写回共享缓存。
            lock (ThemePublicationGate)
            {
                if (!CanPublishThemeGeneration(requestSequence)) return;
                PublishBoundTheme(ui, surface, plan, structuralChanged, structuralKey, lightKey, requestSequence);
                Volatile.Write(
                    ref _servedThemeSequence,
                    Math.Max(requestSequence, Volatile.Read(ref _servedThemeSequence)));
            }

            // Host 接线可能同步触发换肤/重入，因此放在锁外；若期间已有更新代次，则由新代负责接线。
            if (IsCurrentThemeGeneration(requestSequence))
            {
                Host.EnsureWinFormsSkin(surface);
            }
        }
        catch (Exception ex)
        {
            Observer.OnEvent(new SurfaceThemeFailedEvent(
                SurfaceThemeFailureStage.Bind, null, ex.Message));
        }
    }

    /// <summary>P2 全量计算与发布；调用方持有 <see cref="ThemePublicationGate"/>，不得回读 Host 聚合。</summary>
    private static void PublishBoundTheme(
        UiDeclaration ui,
        SurfaceProgramDeclaration surface,
        SurfacePlanBundle plan,
        bool structuralChanged,
        string structuralKey,
        string lightKey,
        long requestSequence)
    {
        {
            // 必须把同一份 CSS 文本推送进各页（与锚点同通道）。
            var liveCss = new StringBuilder();

            // 皮肤单源：投影与诊断都必须用同一档位的 values.ui_skin（玻璃档=dark）；
            // 取声明缺省皮肤会在 glass_dark 档投影出白底岛，也会让报告的 skin 与 profile 自相矛盾。
            var usedSkin = SurfaceResolver.SkinForProfile(surface, plan.ProfileId);

            // HTML 载体自报合成事实（按载体×视图注册）：CSS 只有页内模糊，不再消费 WinForms 协商出的层级。
            // 声明上限只经唯一推导入口求一次（无用户档位，取形态声明表最高档；表未声明 ⇒ 未声明态，
            // 不回落成 T0），随后原样落入槽并被选层读取。
            var viewKey = ViewKey();
            var declared = SurfaceDeclaredTier.ForCarrier(userTier: null, plan.GlassLook);
            DeclareHtmlFacts(Host.CarrierId, viewKey, plan, declared);

            // 声明档只从基础层读（HTML 载体不写窗口覆盖层 ⇒ 基础层即最终值，无需合并）：
            // 生效档由选层唯一映射（快照 → 规格）求一次；本载体未声明帧预算 ⇒ budget.quality 不构成判据键。
            var glassSpec = SurfaceContractResolver.ResolveSpec(
                SurfaceHostFacts.CurrentFor(Host.CarrierId, viewKey));

            // 档名双列：plan.ProfileId 是请求名，未知档会被解析器静默回落 default ⇒ 诊断只报生效名等于假绿。
            var effectiveProfile = EffectiveProfileName(surface, plan.ProfileId);

            // HTML 采样契约：集合由层叠上下文决定 ⇒ 显式 Unenumerable（可数降级，不冒充可枚举）。
            var scope = SurfaceBackdropScope.Css(
                Host.CarrierId, viewKey, plan.ProfileId,
                new SurfaceLightCoverage(0f, 0f, 1f, 1f), 96, "backdrop-scope-unenumerable");
            var capability = new SurfaceThemeGlassCapability(
                // 档位与来源同列（T4/look-table；未声明 ⇒ undeclared/look-table）：读者可反推用的是哪条声明规则。
                DeclaredTier: declared.Text,
                EffectiveTier: glassSpec.Tier.ToString(),
                UnsupportedParams: UnsupportedParamsOf(plan.GlassLook),
                ScopeKind: scope.Kind.ToString(),
                ScopeReason: scope.Reason,
                // 未投影前不得声称「已模糊」：BlurApplied 在产物投影后按 backdrop 规则数派生。
                BlurApplied: false,
                BlurSigmaPx: glassSpec.BlurSigma,
                CapabilitySource: CapabilitySourceOf(plan.GlassLook),
                // 本列只给纯档名（来源后缀在 DeclaredTier；未声明 ⇒ undeclared，不写 - / 0）；无独立钳制阶段，
                // 字段保留以维持诊断字段集。Reason 是 Clamp 的降级/钳制文本（含参与 min 的每个键与最终档），
                // 逐项不可用事实见 glassSpec.FeatureGaps。
                EffectiveDeclaredTier: declared.TierText,
                Reason: glassSpec.Reason);

            // P1/P2 同源：主视图解析、未命中 fail-safe、多视图合取与页场签名都由计划展示裁决给出。
            // 未声明计划保持历史 Opaque；不得用窗口级透明或固定 false 代替实际逐视图结论。
            var presentation = plan.IsDeclared
                ? ResolvePagePresentation(plan)
                : null;
            var bodyTransparent = presentation?.PageDecision.HtmlBody == UiHtmlBodyKind.Transparent;

            // 页色端口在本 Bind 内只读一次：令牌覆盖、CSS 出口与主题事件共用同一快照（禁两次读取跨代）。
            var publishedPageColor = Share.SurfacePaint.PageColorSource.Current;
            var tokenOverrides = PageTokenOverrides(ui, publishedPageColor, bodyTransparent);

            // 产物拆分（换档两相的落点）：令牌变量块与单元类规则分开注册/分开推送。
            // 类规则只引用变量名 ⇒ 令牌变化不必重算类规则；变量块变化不必重建材质目录。
            // 解析入口唯一：ResolveTokens 合并两库后给出载体视图（同名不同值以 Conflicts 暴露）。
            var declarationKey = DeclarationKey(ui, surface);
            var resolvedUi = ResolveTokens(ui, surface, declarationKey, usedSkin, tokenOverrides, out var tokenKey);
            var tokensCss = SurfaceCssProjector.ProjectTokens(resolvedUi);
            var partsCss = SurfaceCssProjector.ProjectParts(resolvedUi);

            var declKey = "ui-parts:" + declarationKey + ":" + Host.CarrierId;
            var partsChanged = !string.Equals(declKey, _lastDeclKey, StringComparison.Ordinal);
            var tokensChanged = !string.Equals(tokenKey, _lastTokenKey, StringComparison.Ordinal);

            // 静态档保持「变量块 + 类规则」一份：页面首帧即有变量可用。
            // 令牌变化只重拼字符串（类规则原样复用），不重算规则、不重建材质。
            if (partsChanged || tokensChanged)
            {
                HtmlAssetRegistry.RegisterStyleModule(SurfaceCssProjector.ModuleName, tokensCss + partsCss);
            }

            // 缓存只在注册成功之后推进：注册抛异常 ⇒ 下一拍仍会重试（E-01 的顺序约束）。
            _lastDeclKey = declKey;
            _lastTokenKey = tokenKey;
            _lastPartsCss = partsCss;
            _lastTokenCss = tokensCss;
            Volatile.Write(ref _currentSkin, resolvedUi.Skin);
            liveCss.Append(tokensCss).Append(partsCss);

            // 聚拢产物 → .material-* 规则（唯一入口 = CssSurfaceProjector.Project(bundle)）。
            // 表面段单列：它是 P2（结构/材质）产物，令牌单换档时整段不动、不重推。
            var surfaceCss = new StringBuilder();
            SurfaceStyleSheet? surfaceSheet = null;
            if (!plan.IsDeclared)
            {
                // 可诊断性：表面未解析时根本不会进入 LightSample，必须单独记一条原因码。
                SkinDiagnostics.RecordLightDegraded(
                    SkinDiagnostics.LightDegradedStages.Binding,
                    "surface-null", "ResolvePlan returned empty");
                // 玻璃注入不满足条件也不得静默——显式跳过原因（装配侧可据此区分「未解析」与「材质无 backdrop」）。
                // 玻璃事实属结构面：只在结构装配那一轮播报，光/指针驱动的重投影不再重复同一条事实。
                if (structuralChanged)
                {
                    FrontEndDriven.Kernel.UiKernelEntry.RecordThemeGlass(
                        "undeclared|" + capability.EffectiveTier);
                    Observer.OnEvent(new SurfaceThemeGlassEvent(
                        Injected: false,
                        Profile: null,
                        DeclaredMaterials: 0,
                        BackdropLayers: 0,
                        DeclaredBackdrop: 0,
                        Skip: new SurfaceThemeGlassSkip(
                            SurfaceThemeGlassSkipKind.SurfaceUndeclared, Host.CarrierId, null),
                        Capability: capability,
                        RequestedProfile: plan.ProfileId));
                }
            }
            else
            {
                // 光必须随投影一起交给 HTML 侧：--sl-* 与页场令牌都来自同一份聚拢产物。
                // 玻璃选层结论一并传入：σ 在计划工厂内经唯一入口（SurfaceBlurSigma.ResolveDip）解析，
                // CSS 执行器只读计划参数 —— 避免同一材质两载体各自回读规格形成第二真值。
                // 页底布尔由上方唯一裁决一次（与令牌覆盖同源），投影器不再另读窗口级上限。
                surfaceSheet = CssSurfaceProjector.Project(plan, LightSample(), glassSpec, bodyTransparent);
                // 产物侧计数：由投影器按实际发布的选择器累计（不读 SupportsBlur / 任何 lift 结论），
                // 用于区分「协商说可模糊」与「像素上真有 backdrop 规则」。
                // 受限部件的 backdrop-filter:none 不计入；规则数 ≠ 材质数，覆盖率请看 BackdropMaterials。
                var backdropRules = surfaceSheet.ActiveBackdropRules;
                var backdropMaterials = surfaceSheet.BackdropMaterials.Count;
                var glassCapability = capability with
                {
                    BackdropRules = backdropRules,
                    BackdropMaterials = backdropMaterials,
                    BlurApplied = glassSpec.SupportsBlur && backdropRules > 0,
                };
                if (surfaceSheet.Css.Length > 0)
                {
                    var fp = surface.Fingerprint ?? plan.ProfileId;
                    var module = "surface-materials-" + (fp.Length > 8 ? fp[..8] : fp);
                    HtmlAssetRegistry.RegisterStyleModule(module, surfaceSheet.Css);
                    surfaceCss.Append('\n').Append(surfaceSheet.Css);
                }

                // 光谱样式独立模块（正文归 SpectralStyleModule，不塞进 CssSurfaceProjector 的材质方法）。
                var spectralCss = SpectralStyleModule.Build(
                    surfaceSheet.SpectralClasses, surfaceSheet.SpectralSelectors);
                if (spectralCss.Length > 0)
                {
                    HtmlAssetRegistry.RegisterStyleModule(SpectralStyleModule.ModuleName, spectralCss);
                    surfaceCss.Append('\n').Append(spectralCss);
                }

                // 玻璃档识别不写死档名：表面里出现 backdrop 图元即视为需要真实透明。
                // 判据 = 契约层同一谓词（SurfaceCapabilityContract.HasBackdropLayer），不另立一套。
                var glass = plan.Contract.GlassSummary;
                // 玻璃事实属结构面：只在结构装配那一轮播报（光/指针变化不改变材质与 backdrop 层数）。
                if (!structuralChanged)
                {
                    // 不播报：结构未变，同一条玻璃结论已在结构轮落过。
                }
                else if (glass.BackdropLayers > 0)
                {
                    FrontEndDriven.Kernel.UiKernelEntry.RecordThemeGlass(
                        effectiveProfile + "|" + glassCapability.EffectiveTier + "|"
                        + (glassCapability.BlurApplied ? "blur" : "no-blur")
                        + "|materials=" + glassCapability.BackdropMaterials
                        + "|rules=" + glassCapability.BackdropRules);
                    Observer.OnEvent(new SurfaceThemeGlassEvent(
                        Injected: true,
                        Profile: effectiveProfile,
                        DeclaredMaterials: glass.DeclaredMaterials,
                        BackdropLayers: glass.BackdropLayers,
                        DeclaredBackdrop: glass.DeclaredBackdrop,
                        Skip: null,
                        Capability: glassCapability,
                        SkippedLayers: surfaceSheet.Skipped,
                        RequestedProfile: plan.ProfileId));
                }
                else
                {
                    FrontEndDriven.Kernel.UiKernelEntry.RecordThemeGlass(
                        effectiveProfile + "|" + glassCapability.EffectiveTier + "|skipped|"
                        + (glass.DeclaredBackdrop > 0 ? "declared-without-layer" : "no-backdrop-layer"));
                    Observer.OnEvent(new SurfaceThemeGlassEvent(
                        Injected: false,
                        Profile: effectiveProfile,
                        DeclaredMaterials: glass.DeclaredMaterials,
                        BackdropLayers: glass.BackdropLayers,
                        DeclaredBackdrop: glass.DeclaredBackdrop,
                        Skip: new SurfaceThemeGlassSkip(
                            glass.DeclaredBackdrop > 0
                                ? SurfaceThemeGlassSkipKind.DeclaredWithoutBackdropLayer
                                : SurfaceThemeGlassSkipKind.NoBackdropLayer,
                            null,
                            plan.Contract.Violations.Count == 0
                                ? "-"
                                : string.Join(",", plan.Contract.Violations.Select(v => v.Code + ":" + v.Detail))),
                        Capability: glassCapability,
                        SkippedLayers: surfaceSheet.Skipped,
                        RequestedProfile: plan.ProfileId));
                }

                // 页底单源：--bg 的唯一写点 = ProjectTokens（页色端口作为令牌覆盖注入，见 tokenOverrides）。
                // 运行时不再追加 :root{--bg} 第二次覆盖；这里只写 body 姿态（页场未接管背板时）。
                var pageBackground = publishedPageColor is { } color
                    ? SurfaceColor.ToCssHexCompact(unchecked((int)color))
                    : string.Empty;

                // body 姿态只在页场未接管背板时写；页场开启时背板归投影器，避免把页场从背板挪回面板
                // （模糊被自身背景覆盖）。整页透明时 body 必须显式透明。
                if (!surfaceSheet.PageFieldApplied)
                {
                    surfaceCss.Append('\n');
                    if (bodyTransparent)
                    {
                        surfaceCss.Append("body{background-image:none;background-color:transparent}");
                    }
                    else if (pageBackground.Length > 0)
                    {
                        surfaceCss.Append("body{background-image:none;background-color:")
                            .Append(pageBackground)
                            .Append('}');
                    }
                }
            }

            // 玻璃事件/投影回调可能同步重入并已发布更高代；此后旧代不得再推进共享缓存。
            if (!CanPublishThemeGeneration(requestSequence)) return;

            _lastSurfaceCss = surfaceCss.ToString();
            _lastMaterialKey = MaterialKey(surface, plan.ProfileId);
            _lastPlanFingerprint = plan.EffectiveInputFingerprint;
            _lastPagePresentationKey = presentation?.Fingerprint;
            _lastBodyTransparent = bodyTransparent;
            _currentThemeFrame = surfaceSheet is null ? null : new SurfaceFrameEnvelope(
                0, surfaceSheet.Revision, surfaceSheet.FrameFingerprint, surfaceSheet.Documents);
            liveCss.Append(_lastSurfaceCss);

            _lastThemeCss = liveCss.ToString();
            FrontEndDriven.Kernel.UiKernelEntry.RecordThemeBind(_lastThemeCss.Length);

            Observer.OnEvent(new SurfaceThemeBoundEvent(
                PayloadBytes: _lastThemeCss.Length,
                UiCssBytes: tokensCss.Length + partsCss.Length,
                SurfaceViews: plan.Views.Count,
                // 与投影同源：档位未声明 ui_skin 时投影器回落声明缺省皮肤，这里也必须回落。
                Skin: string.IsNullOrWhiteSpace(usedSkin) ? ui.Resolve().Skin : usedSkin,
                // 载荷侧判据（与 DOM 回读分开）：推送文本里到底有没有材质类规则。
                // 0 ⇒「推下去时就是空的」；>0 而回读命中=0 ⇒「推了但 DOM 没落位」。
                MaterialSelectors: CountSelectors(_lastThemeCss, ".material-"),
                // 同 Bind 内只读一次页色端口：与 CSS 出口共用同一快照，避免两次读取跨代。
                PageBackground: publishedPageColor is { } pageColor
                    ? SurfaceColor.ToCssHexCompact(unchecked((int)pageColor))
                    : string.Empty,
                // 内容摘要（D1/E5）：去重与版本判据必须认内容；字节数相同但内容不同时旧判据会漏判。
                PayloadDigest: ContentDigest(_lastThemeCss),
                UiCssDigest: ContentDigest(tokensCss.ToString() + partsCss.ToString())));

            if (!IsCurrentThemeGeneration(requestSequence)) return;

            // 共享模块只是字典快照，已渲染页面不会自动重载 CSS：绑定完成即对存活页面补推逐载体锚点。
            _lastStableLightRevision = SurfaceLightRegistry.StableRevision;
            PushAnchorToRenderedPages();
            PushThemeToRenderedPages();

            // 门闩只在装配全部成功之后落账：上面任一步抛异常 ⇒ 同键不会被标记，下一拍仍可重试（E-01）。
            // 更高代已开始/完成时，旧轮不得回写光键；结构键只新增当前键，不删除其他键。
            if (IsCurrentThemeGeneration(requestSequence))
            {
                BoundKeys.TryAdd(structuralKey, 0);
                _lastLightKey = lightKey;
            }
        }
    }

    /// <summary>
    /// 生效档名（诊断用）：未知档会被 <see cref="SurfaceResolver"/> 静默回落 default，
    /// 对外只报请求名即为假绿；请求名与生效名必须并列可见。
    /// </summary>
    /// <param name="surface">表面程序（null ⇒ 无声明，原样返回请求名）。</param>
    /// <param name="requested">请求档名。</param>
    private static string EffectiveProfileName(SurfaceProgramDeclaration? surface, string requested)
        => surface?.EffectiveProfile(requested)?.Name
           ?? surface?.EffectiveProfile(SurfaceResolver.DefaultProfile)?.Name
           ?? requested;

    /// <summary>事实注册表视图键（同进程多页不互相覆盖）。</summary>
    private static string ViewKey()
        => string.IsNullOrWhiteSpace(Host.PrimaryViewerName)
            ? SurfaceHostFacts.DefaultView
            : Host.PrimaryViewerName;

    /// <summary>
    /// HTML 载体自报合成事实（唯一写入点）：合成通道 / 背景源**都从声明读**（不再写死常数）。
    /// <para>声明键：<c>carrier_html_composition</c>（none/dwm/layered/dcomp/engine）与 <c>carrier_html_backdrop</c>
    /// （page-content/screen-capture/engine-texture/engine-scene）。缺键 ⇒ 显式 <c>html-*-undeclared</c> 原因码，
    /// 不静默兜底成「碰巧可用」；可达上限仍由 <see cref="SurfaceGlassSpec.Describe"/> 单点 min 推导。</para>
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图键。</param>
    /// <param name="plan">已解析计划（声明来源）。</param>
    /// <param name="declared">声明上限 + 来源（本槽的选层输入，由调用方经唯一推导入口求得）。</param>
    private static void DeclareHtmlFacts(string carrier, string view, SurfacePlanBundle plan, SurfaceDeclaredTier declared)
    {
        // 一份声明一次写入（键 = 载体 × 视图；HTML 不写默认键，避免与 WinForms 默认槽互覆盖）。
        SurfaceHostFacts.Declare(SurfaceFactKey.Of(carrier, view), new SurfaceHostDeclaration
        {
            Composition = SurfaceCompositionWords.Parse(SettingWord(plan, SettingHtmlComposition)),
            Backdrop = new SurfaceTextureFrame(
                SurfaceTextureFrame.ToTextureKind(
                    Ui.Vocabulary.UiBackdropWords.Parse(SettingWord(plan, SettingHtmlBackdrop))),
                new SurfaceLightCoverage(0f, 0f, 1f, 1f),
                96,
                0f,
                0f,
                0L,
                null,
                string.Empty,
                string.Empty,
                "html-page-content"),
            Declared = declared,
            Look = plan.GlassLook ?? SurfaceGlassLookTable.Empty,
        });
    }

    /// <summary>载体合成能力的声明键（唯一来源 = appearance.ushar 的 <c>surface_setting</c> 记录）。</summary>
    private const string SettingHtmlComposition = "carrier_html_composition";

    /// <summary>载体背景源种类的声明键（同上）。</summary>
    private const string SettingHtmlBackdrop = "carrier_html_backdrop";

    /// <summary>读声明设置词（小写去空白；缺失 ⇒ 空串，由调用方显式判「未声明」）。</summary>
    /// <param name="plan">已解析计划。</param>
    /// <param name="key">设置键。</param>
    private static string SettingWord(SurfacePlanBundle plan, string key)
        => plan.Settings.TryGetValue(key, out var value)
            ? value.Trim().ToLowerInvariant()
            : string.Empty;

    /// <summary>
    /// CSS 路径上被载体**声明为 unsupported** 的光学项（原参数级协商门的 <c>unsupportedParams</c> 清单）。
    /// <para>来源 = 兑现表逐格事实（<see cref="SurfaceGlassDeliverySource.Declared"/> ∧
    /// <see cref="SurfaceGlassDeliveryState.Unsupported"/>）；兜底格不计入 —— 那是「没声明」，不是「声明了不支持」。</para>
    /// </summary>
    /// <param name="look">形态声明表（含兑现表）。</param>
    private static IReadOnlyList<string> UnsupportedParamsOf(SurfaceGlassLookTable? look)
    {
        if (look is null || !look.Delivery.IsDeclared) return Array.Empty<string>();

        var tokens = new List<string>(4);
        foreach (var feature in Enum.GetValues<SurfaceGlassFeature>())
        {
            var cell = look.Delivery.CellOf(SurfaceGlassCompute.Css, feature);
            if (cell.Source == SurfaceGlassDeliverySource.Declared
                && cell.State == SurfaceGlassDeliveryState.Unsupported)
            {
                tokens.Add(feature.ToString().ToLowerInvariant());
            }
        }

        return tokens;
    }

    /// <summary>
    /// 能力来源（原协商门的 <c>capabilitySource</c>）：<c>carrier</c> = 兑现表逐格取自载体声明；
    /// 否则给出兜底证据串（<c>assumed:&lt;源码位置&gt;</c>），不静默声称「载体声明」。
    /// </summary>
    /// <param name="look">形态声明表（含兑现表）。</param>
    private static string CapabilitySourceOf(SurfaceGlassLookTable? look)
    {
        if (look is null || !look.Delivery.IsDeclared) return "assumed:delivery-table-undeclared";

        var cell = look.Delivery.CellOf(SurfaceGlassCompute.Css, SurfaceGlassFeature.Blur);
        return cell.Source == SurfaceGlassDeliverySource.Declared ? "carrier" : cell.Evidence;
    }

    /// <summary>推送文本中材质选择器出现次数 —— 载荷侧判据（0 = 推下去就是空的）。</summary>
    private static int CountSelectors(string css, string marker)
    {
        var count = 0;
        var at = 0;
        while ((at = css.IndexOf(marker, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += marker.Length;
        }

        return count;
    }

    /// <summary>
    /// 内容摘要（FNV-1a/32）：同内容 = 同摘要，异内容 = 异摘要（碰撞概率可接受，且两源取自同一内容域）。
    /// <para>为什么不能继续用字节数：D1/E5 现场出现「字节数近似但内容不同」的绑定被误判为 duplicate/changed；
    /// 体积是测量值，不是内容身份。空内容取固定词（不是 0，避免与 null 混淆）。</para>
    /// </summary>
    private static string ContentDigest(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "empty";

        var hash = 2166136261u;
        foreach (var ch in text)
        {
            hash = (hash ^ ch) * 16777619u;
        }

        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    /// <summary>宿主换档完成 → 校验事件档与选择源一致 → 失效载体闭合缓存 → 按新档重绑材质类 → 提交刷新。</summary>
    private static void OnAppearanceApplied(string profile)
    {
        // 事件参数是本次生效档；与选择源不一致说明提交顺序被破坏，必须可见化（否则会按旧档重投影）。
        var currentProfileId = SurfaceSelectionProvider.Current.ProfileId;
        if (!string.Equals(profile, currentProfileId, StringComparison.Ordinal))
        {
            Observer.OnEvent(new SurfaceThemeProfileMismatchEvent(profile, currentProfileId));
        }

        Host.InvalidateHostCaches();
        // 换档两相：材质引用集合不变 ⇒ 只换变量块（P1）；否则走全量（P2）。
        if (!TryApplyTokensOnly(profile)) Rebind();
        Host.RequestRepaint();
    }

    /// <summary>光帧变更 → 稳定签名变化才重投影；每拍都补推锚点（窗口移动依赖它）。</summary>
    private static void OnLightChanged()
    {
        if (!_lightSubscribed) return;

        var revision = SurfaceLightRegistry.StableRevision;
        if (revision != _lastStableLightRevision)
        {
            _lastStableLightRevision = revision;
            Rebind();
        }

        PushAnchorToRenderedPages();
    }

    /// <summary>
    /// 指针成员变更（独立事件，不顶高整帧 StableRevision）：只影响指针成员，不重烘材质。
    /// <para>位置变化不重投影（CSS 只依赖权重/半径/色）；仅「存在性/半径/色」变化才重投影 CSS。</para>
    /// </summary>
    private static void OnPointerChanged()
    {
        if (!_pointerSubscribed) return;

        var pointer = SurfaceLightRegistry.Pointer;
        var signature = PointerCssSignature(pointer);
        var cssChanged = !string.Equals(signature, _lastPointerCssSignature, StringComparison.Ordinal);
        _lastPointerCssSignature = signature;
        if (cssChanged)
        {
            // 指针由「有」变「无」同样要重投影：否则已推送的主题仍保留旧 --sl-pointer-*。
            Rebind();
            return;
        }

        PushAnchorToRenderedPages();
    }

}
