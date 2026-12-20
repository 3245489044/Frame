#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.CapabilityResolution;
using Modules.Frameworks.SurfaceFrame;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.FramePlan;
using Share.SurfacePaint.Materials;
using UiBackend;
using UiBackend.Css;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <summary>CSS 投影产物（文本 + 未落地图元清单）。</summary>
/// <param name="Css">样式文本。</param>
/// <param name="Skipped">未投影的图元（可见清单，禁静默丢弃）。</param>
public sealed record SurfaceStyleSheet(string Css, IReadOnlyList<string> Skipped)
{
    /// <summary>需要光谱 <c>::after</c> 的材质类名（样式正文由独立光谱模块文件产出）。</summary>
    public IReadOnlyList<string> SpectralClasses { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 需要光谱 <c>::after</c> 的实际 CSS 选择器（材质类 + 通过族约束的 Owned 部件）。
    /// <para>与 <see cref="SpectralClasses"/> 并存：旧调用方仍可只传类名；运行时把本列表交给光谱模块。</para>
    /// </summary>
    public IReadOnlyList<string> SpectralSelectors { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 真正产出 <c>backdrop-filter</c> 的材质类名（**材质数**，不同于 CSS 规则条数：
    /// 同一材质会同时输出类规则与语义槽规则，故规则条数通常是材质数的 2 倍）。
    /// </summary>
    public IReadOnlyList<string> BackdropMaterials { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 有效 <c>backdrop-filter</c> 规则组条数（不含受限部件用于覆盖的 <c>none</c>；
    /// 与历史字符串计数一样，一个逗号选择器组算一条）。
    /// </summary>
    public int ActiveBackdropRules { get; init; }

    /// <summary>
    /// 页场是否已投影到背板层（<c>body</c> / <c>html</c>）。
    /// <para>true ⇒ 运行时不得再用页色改写 body 背景，否则会重演「页场铺回面板、模糊被自身背景压掉」。</para>
    /// </summary>
    public bool PageFieldApplied { get; init; }

    /// <summary>本次投影使用的材质目录修订（无目录时为 0）。</summary>
    public long Revision { get; init; }

    /// <summary>统一文档指纹：材质修订 + 各面计划哈希，供发布去重/旧帧拒绝。</summary>
    public string FrameFingerprint { get; init; } = string.Empty;

    /// <summary>本次投影生成的统一材质文档（诊断与后续提交共用，不允许 CSS 再回读材质层）。</summary>
    public IReadOnlyList<SurfaceMaterialFrameDocument> Documents { get; init; } =
        Array.Empty<SurfaceMaterialFrameDocument>();
}

/// <summary>
/// 表面 → CSS 投影器（**唯一材质类生成点**）：消费 <see cref="ResolvedSurface"/>，产出 <c>.material-*</c> 规则。
/// <para>
/// 值不在此出现（token 已在解析期换值）；图元 → CSS 属性映射是**方言落点**（`Operation` 层）。
/// 同一材质的 box-shadow / background-image 必须**合并成一条声明**，不再后写覆盖前写。
/// </para>
/// <para>
/// 边框宽度/颜色与 GDI+ 共用 <see cref="BorderSpec"/>（<see cref="BorderSpecProjection"/>）：
/// 单条 border 是 CSS 硬限制，多描边显式进 <see cref="SurfaceStyleSheet.Skipped"/>。
/// </para>
/// </summary>
public static class CssSurfaceProjector
{
    /// <summary>材质类前缀（DOM 上以 <c>material-&lt;id&gt;</c> 出现）。</summary>
    public const string MaterialClassPrefix = "material-";

    /// <summary>材质 id → CSS 类名（下划线保留，非法字符滤除）。</summary>
    /// <param name="materialId">材质 id。</param>
    public static string ClassName(string materialId)
        => CssIdentifier.Sanitize(materialId, MaterialClassPrefix);

    /// <summary>
    /// 已解析材质 → CSS 类名（**唯一 fallback 选择点**：生效回退材质优先，否则声明 id）。
    /// </summary>
    /// <param name="material">已解析材质。</param>
    public static string ClassForMaterial(ResolvedMaterial material)
        => ClassName(material.FallbackUsed ?? material.MaterialId);

    /// <summary>按已解析表面投影材质类（可带一份全局光态，写成 <c>:root</c> 的 <c>--sl-*</c> 变量）。</summary>
    /// <param name="surface">解析产物。</param>
    /// <param name="light">全局光场采样；null ⇒ 只用材质声明值（不伪装动态）。</param>
    /// <param name="tokens">外观令牌（可选；用于 pageField 的页面渐变/径向光/丝带）。</param>
    public static SurfaceStyleSheet Project(
        ResolvedSurface surface, SurfaceLightSample? light = null, IReadOnlyDictionary<string, string>? tokens = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        var materials = new List<(string Slot, ResolvedMaterial Material)>();
        foreach (var container in surface.Containers)
        {
            foreach (var pair in container.Materials) materials.Add((pair.Key, pair.Value));
        }

        return ProjectMaterials(materials, tokens, ToState(light), null, reportPartGaps: false);
    }

    /// <summary>按聚拢产物投影材质类（HTML 侧唯一入口；Plan 决定类名，Tokens 决定页场）。</summary>
    /// <param name="bundle">表面计划产物（全部视图 + 令牌）。</param>
    /// <param name="light">全局光场采样；null ⇒ 只用材质声明值。</param>
    /// <param name="glass">玻璃选层结论（BlurSigma 单一真值；null ⇒ 用材质层声明值兜底）。</param>
    public static SurfaceStyleSheet Project(
        SurfacePlanBundle bundle, SurfaceLightSample? light = null, SurfaceGlassSpec? glass = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return Project(bundle, ToState(light), glass);
    }

    /// <summary>按聚拢产物投影材质类（光态入口：与窗口帧同一份窄视图）。</summary>
    /// <param name="bundle">表面计划产物。</param>
    /// <param name="light">运行时光态（null/无值 ⇒ 静态声明值）。</param>
    /// <param name="glass">玻璃选层结论（σ 经唯一入口解析进计划参数，执行器只读计划）。</param>
    /// <param name="bodyTransparent">
    /// 页场落点裁决（true ⇒ 页场落 html、body 显式透明）。
    /// <para>缺省读窗口级上限（兼容既有入口）；运行时必须传入逐视图/整页页底决策，避免同一帧两个页场姿态。</para>
    /// </param>
    public static SurfaceStyleSheet Project(
        SurfacePlanBundle bundle, SurfaceLightState? light, SurfaceGlassSpec? glass = null,
        bool? bodyTransparent = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var materials = new List<(string Slot, ResolvedMaterial Material)>();
        foreach (var surface in bundle.Views.Values)
        {
            foreach (var container in surface.Containers)
            {
                foreach (var pair in container.Materials) materials.Add((pair.Key, pair.Value));
            }
        }

        // 控件槽（control_surface / control_face …）通常没有容器承载，只登记在计划级槽表：
        // 不并入就永远没有逐控件材质规则（HTML 按钮/输入只能是静态 CSS）。
        foreach (var pair in bundle.PlanMaterials) materials.Add((pair.Key, pair.Value));

        var tokens = bundle.Tokens.Count > 0 ? bundle.Tokens : null;
        // 指针光与环境光帧解耦：无帧的「仅指针」态 HasValue=false，但指针成员仍必须交给材质投影；
        // 环境段由 ProjectMaterials 内的 HasValue 门禁保持不落笔（不伪造环境光）。
        var decisions = new Dictionary<string, global::Card.Contract.Plan.UiTransparencyRow>(StringComparer.Ordinal);
        foreach (var row in bundle.Transparency.Rows.Values)
        {
            // 同一槽在 root/nested 可能各有一行；键仍是槽，保守保留首个已登记裁决。
            decisions.TryAdd(row.Slot, row);
        }

        return ProjectMaterials(
            materials,
            tokens,
            light is { } state && (state.HasValue || HasPointer(state)) ? state : null,
            glass,
            bodyTransparent ?? bundle.WindowPageDecision.HtmlBody == global::Card.Contract.Plan.UiHtmlBodyKind.Transparent,
            reportPartGaps: true,
            decisions: decisions);
    }

    /// <summary>
    /// HTML 执行决策：alpha 与原因来自同快照 Card 槽级裁决；CSS Native 只表示页内 backdrop-filter，
    /// 不冒充窗口透明合成。未登记槽保留显式 HTML 兼容基线，但原因标记为 decision-missing。
    /// </summary>
    private static SurfaceFrameProjectionDecision HtmlProjectionDecision(
        string slot,
        ResolvedMaterial material,
        IReadOnlyDictionary<string, global::Card.Contract.Plan.UiTransparencyRow>? decisions)
    {
        if (decisions is not null && decisions.TryGetValue(slot, out var row))
        {
            var alpha = row.Alpha == global::Ui.Vocabulary.UiAlphaHandling.PrecompositeOpaque
                ? global::Ui.Vocabulary.UiAlphaHandling.PrecompositeOpaque
                : global::Ui.Vocabulary.UiAlphaHandling.Preserve;
            var reason = string.IsNullOrWhiteSpace(row.AlphaReason) ? "html-slot-decision" : row.AlphaReason;
            return new SurfaceFrameProjectionDecision(
                alpha,
                SurfaceBackdropDecision.Native,
                material.FallbackStep,
                reason);
        }

        return SurfaceFrameProjectionDecision.HtmlDefault with
        {
            FallbackStep = material.FallbackStep,
            Reason = "html-decision-missing:" + slot,
        };
    }

    /// <summary>光态是否含可投影的指针成员（无环境帧的「仅指针」态也成立）。</summary>
    private static bool HasPointer(SurfaceLightState state) => TryPointerMember(state, out _, out _);

    /// <summary>
    /// 指针成员（屏幕 DIP）：权重与半径**只从发射体读**，不依赖载体局部投影（ForCard 会改写明暗）。
    /// <para>这是 CSS 侧对指针成员的唯一取值点；页面只写位置（<c>--sl-pointer-x/y</c>），不参与光数学。</para>
    /// </summary>
    private static bool TryPointerMember(SurfaceLightState? light, out float weight, out float radius)
    {
        weight = 0f;
        radius = 0f;
        if (light is not { Emitters: { Count: > 0 } emitters }) return false;
        for (var i = 0; i < emitters.Count; i++)
        {
            var emitter = emitters[i];
            if (emitter.Kind != SurfaceLightEmitterKind.Pointer) continue;
            weight = emitter.Weight;
            radius = emitter.RadiusDips;
            return weight > 0f && radius > 0f;
        }
        return false;
    }

    /// <summary>采样 → 载体窄视图（null/无值 ⇒ null，不伪装动态光）。</summary>
    private static SurfaceLightState? ToState(SurfaceLightSample? light)
        => light is { HasValue: true } sample ? SurfaceLightState.From(sample) : null;

    /// <summary>唯一投影实现：光/页场只算一次，材质与语义槽规则同源。</summary>
    private static SurfaceStyleSheet ProjectMaterials(
        IReadOnlyList<(string Slot, ResolvedMaterial Material)> materials,
        IReadOnlyDictionary<string, string>? tokens,
        SurfaceLightState? light,
        SurfaceGlassSpec? glass,
        bool bodyTransparent = false,
        bool reportPartGaps = false,
        IReadOnlyDictionary<string, global::Card.Contract.Plan.UiTransparencyRow>? decisions = null)
    {
        var builder = new CssDocumentBuilder();
        var skipped = new List<string>();
        var emittedClasses = new HashSet<string>(StringComparer.Ordinal);
        var emittedSlots = new HashSet<string>(StringComparer.Ordinal);
        var spectral = new List<string>();
        var spectralSelectors = new List<string>();
        var backdropMaterials = new List<string>();
        var activeBackdropRules = 0;
        var documents = new List<SurfaceMaterialFrameDocument>();

        // 兑现路径对账（R5）：CSS 路径只保留本路径**真能兑现**的光学项（唯一入口 ForDelivery；未装配兑现表 ⇒ 原样返回）。
        glass = glass?.ForDelivery(Ui.Vocabulary.UiGlassCompute.Css);

        // 仅指针态（HasValue=false）不得发布环境光变量（不伪装环境光）；材质内的指针成员分支照常投影。
        if (light is { HasValue: true } lightState) builder.Rule(":root", LightVariables(lightState));

        // 页场 = 面板背后的背板层，只能落 body/html，**绝不落面板**。
        // 面板同时承载不透明页场时，其 backdrop-filter 的采样对象被自身背景盖住（模糊被页场压掉）；
        // 玻璃帧 body 仍显式透明，页场改由 html 承载，面板只保留材质层。
        var pageField = SurfaceAmbientPageFieldPolicy.HtmlCss.Resolve(tokens);
        var pageFieldApplied = pageField.HasGradient;
        if (pageFieldApplied)
        {
            builder.Rule(
                bodyTransparent ? "html" : "body",
                PageFieldDeclarations(tokens!, pageField));
        }

        if (bodyTransparent)
        {
            builder.Rule("body", new List<KeyValuePair<string, string>>
            {
                Pair("background-color", "transparent"),
            });
        }
        else if (!pageFieldApplied)
        {
            // C4：页场无渐变（如深档关闭装饰）时，none 档载体仍必须铺与当前 skin 一致的页底色，
            // 否则 WebView 默认白底成为白底孤岛（--bg 由 PageTokenOverrides / 声明令牌同源给出）。
            builder.Rule("body", new List<KeyValuePair<string, string>>
            {
                Pair("background-color", "var(--bg)"),
            });
        }

        foreach (var (slot, material) in materials)
        {
            if (material.Layers.Count == 0) continue;

            var className = ClassForMaterial(material);
            var needClassRule = emittedClasses.Add(className);
            var needSlotRule = !string.IsNullOrEmpty(slot) && emittedSlots.Add(slot);
            if (!needClassRule && !needSlotRule) continue;

            // 同一材质只解析/规划一次：FacePlan、Border、纹理与决策均来自共享帧文档。
            var projection = HtmlProjectionDecision(slot, material, decisions);
            var document = SurfaceMaterialFramePlanner.ForMaterial(
                material, SurfaceOpCapability.Of(supportsBackdrop: true, supportsOwnerDraw: true),
                projection,
                glass, SurfaceMaterialCatalog.Revision);
            documents.Add(document);
            var decls = MaterialToCss(document, light, tokens, skipped, out var isSpectral);
            var emitsBackdrop = decls.Exists(pair => string.Equals(pair.Key, "backdrop-filter", StringComparison.Ordinal));
            var classSelector = CssSelector.Class(className);

            if (needClassRule)
            {
                builder.Rule(classSelector, decls);
                if (emitsBackdrop) activeBackdropRules += 1;
                if (isSpectral)
                {
                    AddDistinct(spectral, className);
                    AddDistinct(spectralSelectors, classSelector);
                }
            }

            if (needSlotRule)
            {
                // 部件键与族策略唯一来源 = 声明目录；槽宿主本身不按某个组件的最低档降级。
                var parts = HtmlSurfacePartCatalog.PartsForSlot(slot, reportPartGaps ? skipped : null);
                var fullSelectors = new List<string>(parts.Count + 1) { CssSelector.Attr("data-surface", slot) };
                var restrictedSelectors = new List<string>();
                foreach (var part in parts)
                {
                    var judgment = FallbackLadder.Judge(
                        document.FallbackStep,
                        part.MinimumStep,
                        part.FallbackPolicy == SurfaceFallbackPolicy.RequireGlassFace);

                    // 原始档越过族最低档时，CSS 不得继续发布该组件的自建背板。
                    // 这里只撤掉光学层，fill/border/阴影等其余声明保留，避免控件整面消失。
                    if (judgment.BelowMinimum)
                    {
                        restrictedSelectors.Add(part.Selector);
                        SkipLayer(skipped, "part-minimum-step",
                            $"{part.ComponentId}:{document.FallbackStep}>{part.MinimumStep}");
                        continue;
                    }

                    if (!part.SelfOwned)
                    {
                        // 借表面只向宿主/整窗要 face：去掉自建 backdrop-filter，降级必须可见。
                        restrictedSelectors.Add(part.Selector);
                        if (emitsBackdrop) SkipLayer(skipped, "backdrop-borrowed", part.ComponentId);
                        continue;
                    }

                    fullSelectors.Add(part.Selector);
                    if (isSpectral) AddDistinct(spectralSelectors, part.Selector);
                }

                builder.Rule(string.Join(", ", fullSelectors), decls);
                if (emitsBackdrop) activeBackdropRules += 1;
                if (isSpectral) AddDistinct(spectral, className);

                if (restrictedSelectors.Count > 0)
                {
                    var restrictedDecls = WithoutBackdrop(decls);
                    builder.Rule(string.Join(", ", restrictedSelectors), restrictedDecls);
                }
            }

            if (emitsBackdrop && (needClassRule || needSlotRule)
                && !backdropMaterials.Contains(className))
            {
                backdropMaterials.Add(className);
            }
        }

        return new SurfaceStyleSheet(builder.Build(), skipped.Distinct(StringComparer.Ordinal).ToArray())
        {
            SpectralClasses = spectral.ToArray(),
            SpectralSelectors = spectralSelectors.ToArray(),
            BackdropMaterials = backdropMaterials.ToArray(),
            ActiveBackdropRules = activeBackdropRules,
            PageFieldApplied = pageFieldApplied,
            Revision = SurfaceMaterialCatalog.Revision,
            FrameFingerprint = SurfaceFrameDocumentFingerprint.Of(documents),
            Documents = documents.ToArray(),
        };
    }

    /// <summary>
    /// 生成受限部件声明：显式 <c>backdrop-filter:none</c>，而不是仅省略该属性。
    /// <para>元素可能同时命中 <c>.material-*</c> 完整规则；只省略不会取消类规则中的 filter。</para>
    /// </summary>
    private static List<KeyValuePair<string, string>> WithoutBackdrop(
        IReadOnlyList<KeyValuePair<string, string>> declarations)
    {
        var result = new List<KeyValuePair<string, string>>(declarations.Count + 1);
        var replaced = false;
        foreach (var pair in declarations)
        {
            if (string.Equals(pair.Key, "backdrop-filter", StringComparison.Ordinal))
            {
                if (!replaced) result.Add(Pair("backdrop-filter", "none"));
                replaced = true;
                continue;
            }

            result.Add(pair);
        }

        if (!replaced) result.Add(Pair("backdrop-filter", "none"));
        return result;
    }

    private static void AddDistinct(List<string> values, string value)
    {
        if (!values.Contains(value, StringComparer.Ordinal)) values.Add(value);
    }

    /// <summary>运行时光态 → <c>--sl-*</c>（与采样入口共用同一套字段，不做光数学）。</summary>
    private static List<KeyValuePair<string, string>> LightVariables(SurfaceLightState state)
    {
        // 载体换算单源：CSS 角由 SurfaceShadingMath.ToCssAngle 产出（禁止直接写数学角）。
        var angle = (int)Math.Round(SurfaceShadingMath.ToCssAngle(state.Angle));
        var gain = SurfaceShadingMath.SheenGain(state.Specular);
        var sheenAlpha = (int)Math.Round(255 * gain);
        var tint = LightColor(state.TintArgb, state);
        var sheenTint = unchecked((sheenAlpha << 24) | (tint & 0x00FFFFFF));
        var iridAngle = (int)Math.Round(Math.Clamp(state.IridescencePhase, 0f, 1f) * 360) % 360;
        return new List<KeyValuePair<string, string>>
        {
            Pair("--sl-angle", $"{CssValue.Deg(angle)}deg"),
            Pair("--sl-tint", SurfaceColor.ToCssHexCompact(sheenTint)),
            Pair("--sl-sheen", CssValue.Ratio(gain)),
            Pair("--sl-shade", CssValue.Ratio(Math.Clamp(state.Shade, 0f, 1f))),
            Pair("--sl-irid-angle", $"{CssValue.Deg(iridAngle)}deg"),
        };
    }

    /// <summary>高光色（两载体同一公式）：GDI 用 <see cref="SurfaceShadingMath.LitColor"/>，CSS 复用同一结果。</summary>
    private static int LightColor(int argb, SurfaceLightState? light)
        => light is { HasValue: true } state
            ? SurfaceShadingMath.LitColor(argb, state.Warmth, state.TintArgb, hasLight: true)
            : argb;

    /// <summary>单个材质 → 声明列表（阴影/背景多值合并；边框走 BorderSpec）。</summary>
    /// <param name="glass">玻璃选层结论（交付口径；σ 由计划工厂经唯一入口解析成计划参数，执行器不回读）。</param>
    private static List<KeyValuePair<string, string>> MaterialToCss(
        SurfaceMaterialFrameDocument document,
        SurfaceLightState? light,
        IReadOnlyDictionary<string, string>? tokens,
        List<string> skipped,
        out bool spectral)
    {
        spectral = false;
        var declarations = new List<KeyValuePair<string, string>>();
        var backgrounds = new List<string>();
        var backgroundAttachments = new List<string>();
        var shadows = new List<string>();
        var extra = new List<KeyValuePair<string, string>>();

        string backgroundColor = string.Empty;
        string? backdropFilter = null;

        // 所有语义均来自共享帧文档；CSS 只负责方言翻译。
        var backdropDegraded = false;
        {
            var projection = CssFrameRasterizer.Project(document.Face);
            backgroundColor = projection.BackgroundColor;
            backgrounds.AddRange(projection.Backgrounds);
            backgroundAttachments.AddRange(projection.Attachments);
            backdropFilter = document.Backdrop == SurfaceBackdropDecision.Native
                ? projection.BackdropFilter
                : null;
            foreach (var (kind, detail) in projection.Skipped)
            {
                if (string.Equals(kind, "backdrop-optics-degraded", StringComparison.Ordinal))
                    backdropDegraded = true;
                SkipLayer(skipped, kind, detail);
            }

        }

        // 背板缺失检查使用计划步骤，不再回读原始材质层。
        var hasBackdropStep = document.Face.Steps.Any(step => step.Op == SurfaceDrawOp.Blur);
        if (backdropFilter is null && !backdropDegraded && hasBackdropStep)
            SkipLayer(skipped, "backdrop-filter-missing", document.MaterialId);

        foreach (var texture in document.Textures)
        {
            if (texture.AssetKey.Length == 0)
            {
                SkipLayer(skipped, texture.IsDecal ? "decal" : "texture", texture.Role);
                continue;
            }

            // 九宫格只用 border-image 一条路径，禁止同一张图再铺 background。
            if (texture.SliceText.Length > 0)
            {
                foreach (var pair in NineSlice(texture)) extra.Add(pair);
                continue;
            }

            backgrounds.Add(CssFunction.Call("url", $"\"{texture.AssetKey}\""));
            backgroundAttachments.Add("scroll");
            if (texture.IsDecal)
            {
                extra.Add(Pair("background-repeat", "no-repeat"));
                extra.Add(Pair("background-position", texture.Anchor.Length > 0 ? texture.Anchor : "center"));
                extra.Add(Pair("background-size", texture.Size.Length > 0 ? texture.Size : "contain"));
            }
            else
            {
                extra.Add(Pair("background-repeat", texture.Repeat.Length > 0 ? texture.Repeat : "repeat"));
                if (texture.Anchor.Length > 0) extra.Add(Pair("background-position", texture.Anchor));
            }
        }

        // 解析/边框/计划问题统一来自共享文档，不在 CSS 内重新归一化。
        foreach (var issue in document.Issues)
            SkipLayer(skipped, issue.Code.StartsWith("border-", StringComparison.Ordinal) ? "border" : "parse",
                $"{issue.Code}:{issue.Detail}");

        var spec = document.Border;

        // 阴影/内高光/光泽一律从归一化产物投影（不再从原始 layer 重拼，模型改参数两载体同时生效）。
        foreach (var glow in spec.Glows)
        {
            var parts = new List<string>
            {
                CssValue.Px(glow.OffsetX), CssValue.Px(glow.OffsetY), CssValue.Px(glow.Blur),
            };
            if (glow.Spread > 0) parts.Add(CssValue.Px(glow.Spread));
            parts.Add(SurfaceColor.ToCssHexCompact(glow.Argb));
            shadows.Add(CssValueList.JoinSpace(parts));
        }

        foreach (var innerLight in spec.InnerLights)
        {
            var edgeMode = string.Equals(innerLight.Mode, "edge", StringComparison.Ordinal);
            if (edgeMode)
            {
                // 顶高光；CSS 单条 inset 不能只亮左边 ⇒ 逐边语义显式降级记账。
                shadows.Add($"inset 0 {CssValue.Px(innerLight.Width)} 0 {SurfaceColor.ToCssHexCompact(innerLight.Argb)}");
            }

            if (edgeMode || !string.Equals(innerLight.Sides, "all", StringComparison.Ordinal))
                SkipLayer(skipped, "inner-light-sides-degraded", innerLight.Sides);
            if (edgeMode) continue;
            var inset = innerLight.Blur > 0
                ? $"inset {CssValue.ZeroAware(innerLight.OffsetX)} {CssValue.ZeroAware(innerLight.OffsetY)} {CssValue.Px(innerLight.Blur)}"
                : $"inset {CssValue.ZeroAware(innerLight.OffsetX)} {CssValue.ZeroAware(innerLight.OffsetY)} 0";
            shadows.Add($"{inset} {SurfaceColor.ToCssHexCompact(innerLight.Argb)}");
        }

        foreach (var sheen in spec.Sheens)
        {
            if (string.Equals(sheen.Mode, "spectral", StringComparison.Ordinal))
            {
                // 光谱正文由独立样式模块（SpectralStyleModule）产出：这里只标记类名 + 带宽/峰值变量。
                spectral = true;
                // 带宽 = 材质声明 width（不再由模块写死 6px）；峰值与 GDI+ 走同一公式。
                declarations.Add(Pair("--sl-spectral-w", CssValue.Px(sheen.Width)));
                var spectralPeak = SurfaceLightState.SheenAlpha(
                    150f, sheen.Strength, light?.Specular ?? 1f, light?.Shade ?? 1f);
                declarations.Add(Pair("--sl-spectral-a", CssValue.Ratio(spectralPeak / 255f)));
                // 与 WinForms 同一公式：令牌色相 + 世界相位 + (t-0.5)*span；HTML 用 conic 的角度区间表达 t。
                declarations.Add(Pair("--sl-spectral-hue",
                    $"{CssValue.Deg(SurfaceShadingMath.HueOf(sheen.Argb))}deg"));
                declarations.Add(Pair("--sl-spectral-span",
                    $"{CssValue.Deg(sheen.SpectralSpan)}deg"));
                continue;
            }

            if (string.Equals(sheen.Mode, "spot", StringComparison.Ordinal))
            {
                // 光斑中心 = 视口固定锚点（px）；background-attachment:fixed 使定位区 = 视口 ⇒ 面板移动光斑不动。
                // 无帧回落也必须锚在视口：用 vw/vh/vmin，**不能**退回元素自身百分比（那是局部坐标）。
                if (light is { SpotRadiusDips: > 0f } lit)
                {
                    // 半径 = 光斑半径 × 材质 radius 乘子（与 GDI+ PaintSpotHighlight 同一乘子）；
                    // 色标走到 100% ⇒ 视觉半径不再被旧的 70% 缩成 1.27×。
                    declarations.Add(Pair("--sl-spot-r", CssValue.Px(lit.SpotRadiusDips * sheen.RadiusFactor)));
                    // 峰值颜色 = 材质声明色 + **两载体同一峰值公式**（不再用 --sl-tint 的 220/255 且忽略 strength/Shade）。
                    // 注意：峰值（亮度）同源；颜色仍有一档差异 —— GDI+ 的 PaintSpotHighlight 会再叠 LitColor
                    // 的 15% 光照 tint，CSS 侧只叠 alpha、不混 tint。这是**已知不对称**，别当成同色。
                    var peak = SurfaceLightState.SheenAlpha(90f, sheen.Strength, lit.Specular, lit.Shade);
                    var peakColor = LightColor(sheen.Argb, lit);
                    declarations.Add(Pair("--sl-spot-color", SurfaceColor.ToCssHexCompact((peak << 24) | (peakColor & 0x00FFFFFF))));
                }

                var spotShape = "circle calc(var(--sl-spot-r, 22vmin) * var(--sl-zoom-inv, 1)) at var(--sl-anchor-x, 50%) var(--sl-anchor-y, 30%)";
                backgrounds.Add(CssFunction.Call(
                    "radial-gradient",
                    spotShape,
                    $"var(--sl-spot-color, {SurfaceColor.ToCssHexCompact(sheen.Argb)}) 0%",
                    "transparent 100%"));
                backgroundAttachments.Add("fixed");

                // 指针光：光源集合的第二成员（仅在显式豁免开关打开时投影）。
                // 与环境帧解耦：只看指针成员是否存在（HasValue 可为 false）；位置由页面内 33ms 节流
                // mousemove 写入 --sl-pointer-x/y（只读位置，不参与光数学），权重/半径/色只来自 C# 单源成员。
                // 开关关闭时不生成任何 --sl-pointer-* 声明，也不注册页面监听（无隐形旁路）。
                if (SurfaceLightPointer.HtmlLocalRead
                    && light is { } pointerLight
                    && TryPointerMember(pointerLight, out var pointerWeight, out var pointerRadius))
                {
                    var pointerPeak = (int)Math.Round(
                        SurfaceShadingMath.SheenPeak(90f, sheen.Strength, pointerLight.Specular, 1f)
                        * pointerWeight);
                    if (pointerPeak > 0)
                    {
                        declarations.Add(Pair("--sl-pointer-r",
                            CssValue.Px(pointerRadius * sheen.RadiusFactor)));
                        var pointerColor = LightColor(sheen.Argb, pointerLight);
                        declarations.Add(Pair("--sl-pointer-color",
                            SurfaceColor.ToCssHexCompact((pointerPeak << 24) | (pointerColor & 0x00FFFFFF))));
                        // 默认把圆心放到视口外：页面尚未收到 mouseMove 时不显示指针光。
                        backgrounds.Add(CssFunction.Call(
                            "radial-gradient",
                            "circle calc(var(--sl-pointer-r, 22vmin) * var(--sl-zoom-inv, 1)) at " +
                            "var(--sl-pointer-x, -100vmax) var(--sl-pointer-y, -100vmax)",
                            "var(--sl-pointer-color, transparent) 0%",
                            "transparent 100%"));
                        backgroundAttachments.Add("fixed");
                    }
                }
            }
            else
            {
                // 非 spot 的 sheen：峰值同样走两载体唯一公式（strength × Specular × Shade），
                // 不再用全局 --sl-tint 的 220/255 且忽略 strength/Shade。
                if (light is { HasValue: true } bandLight)
                {
                    var bandPeak = SurfaceLightState.SheenAlpha(
                        90f, sheen.Strength, bandLight.Specular, bandLight.Shade);
                    var bandColor = LightColor(sheen.Argb, bandLight);
                    declarations.Add(Pair(
                        "--sl-tint", SurfaceColor.ToCssHexCompact((bandPeak << 24) | (bandColor & 0x00FFFFFF))));
                }

                backgrounds.Add(CssFunction.Call(
                    "linear-gradient",
                    $"var(--sl-angle, {CssValue.Deg(SurfaceShadingMath.ToCssAngle(sheen.Angle))}deg)",
                    "transparent 40%",
                    $"var(--sl-tint, {SurfaceColor.ToCssHexCompact(LightColor(sheen.Argb, light))}) 50%",
                    "transparent 60%"));
                backgroundAttachments.Add("scroll");
            }
        }

        var primary = spec.TopStroke;
        if (primary is not null)
        {
            if (spec.Strokes.Count > 1)
            {
                SkipLayer(skipped, "border-multi-stroke-emulated", spec.Strokes.Count.ToString());
            }

            AddBorder(declarations, primary);
        }

        // chrome：留白环/外发光在 HTML 侧用「令牌内衬边 + gutter 变量」表达；页面场由 body 承载。
        // gutter/rim 必须取生效令牌（声明 + 用户覆盖），不得再引用无生产者的 --ui-* 变量。
        if ((document.Decoration & SurfaceDecoration.Chrome) != 0)
        {
            if (tokens is not null
                && tokens.TryGetValue("ambient_gutter", out var gutterText)
                && float.TryParse(gutterText, NumberStyles.Float, CultureInfo.InvariantCulture, out var gutter))
            {
                declarations.Add(Pair("--sl-chrome-gutter", CssValue.Px(gutter)));
            }

            if (tokens is not null
                && tokens.TryGetValue("panel_rim", out var rimText)
                && SurfaceColor.TryParseColor(rimText, out var rimArgb))
            {
                shadows.Add("inset 0 0 0 1px " + SurfaceColor.ToCssHexCompact(rimArgb));
            }
        }

        if (backgroundColor.Length > 0) declarations.Add(Pair("background-color", backgroundColor));
        // fill+radius 以 WinForms 为准：无描边材质也要圆角（材质级最大半径），否则填充直角/描边圆角错位。
        if (primary is null)
        {
            if (document.MaterialRadius > 0) declarations.Add(Pair("border-radius", CssValue.Px(document.MaterialRadius)));
        }
        // CSS 背景层「先写者在上」：按 z 升序收集，输出时反转，保证高 z 图元压在上面（不再后写覆盖先写）。
        if (backgrounds.Count > 0)
        {
            var ordered = new List<string>(backgrounds.Count);
            var orderedAttachments = new List<string>(backgroundAttachments.Count);
            for (var i = backgrounds.Count - 1; i >= 0; i--)
            {
                ordered.Add(backgrounds[i]);
                orderedAttachments.Add(backgroundAttachments[i]);
            }

            declarations.Add(Pair("background-image", CssValueList.Join(ordered)));
            // 只有存在「屏幕固定」层时才写 attachment 列表（顺序与 background-image 对齐）。
            if (orderedAttachments.Contains("fixed", StringComparer.Ordinal))
            {
                declarations.Add(Pair("background-attachment", CssValueList.Join(orderedAttachments)));
            }
        }
        foreach (var pair in extra) declarations.Add(pair);
        if (shadows.Count > 0) declarations.Add(Pair("box-shadow", CssValueList.Join(shadows)));
        if (backdropFilter is not null) declarations.Add(Pair("backdrop-filter", backdropFilter));
        // border-box：外沿与 GDI+ 的 bounds 同锚点（width/height 含边框，不再向外撑大）。
        declarations.Add(Pair("box-sizing", "border-box"));

        // 未投影图元可见化（texture/decal 缺件、noise/mask 等）。
        foreach (var layerSpec in document.Layers)
        {
            if (layerSpec.Kind is LayerPrimitive.Texture or LayerPrimitive.Decal && layerSpec.Asset.Length == 0)
                SkipLayer(skipped, layerSpec.Primitive, layerSpec.Role);
            else if (layerSpec.Kind is LayerPrimitive.Mask or LayerPrimitive.Noise or LayerPrimitive.Unknown)
                SkipLayer(skipped, layerSpec.Primitive, layerSpec.Role);
        }

        return declarations;
    }

    /// <summary>降级记账唯一出口：所有"跳过"都必须以 kind:detail 形式可见，禁静默丢弃。</summary>
    private static void SkipLayer(List<string> skipped, string kind, string detail)
        => skipped.Add($"{kind}:{detail}");

    /// <summary>
    /// 描边投影（唯一模型读取点）：宽度/颜色/半径全部来自 <see cref="BorderSpec.TopStroke"/>，
    /// 不再重解析层参数（解析规则单源 = Plate；缺边颜色不再静默借用整体色）。
    /// </summary>
    private static void AddBorder(List<KeyValuePair<string, string>> declarations, BorderStroke stroke)
    {
        declarations.Add(Pair("border-style", "solid"));
        declarations.Add(Pair("border-top-width", CssValue.Px(stroke.Widths.Top)));
        declarations.Add(Pair("border-right-width", CssValue.Px(stroke.Widths.Right)));
        declarations.Add(Pair("border-bottom-width", CssValue.Px(stroke.Widths.Bottom)));
        declarations.Add(Pair("border-left-width", CssValue.Px(stroke.Widths.Left)));

        if (stroke.Colors.IsUniform)
        {
            declarations.Add(Pair("border-color", SurfaceColor.ToCssHexCompact(stroke.Colors.Top)));
        }
        else
        {
            declarations.Add(Pair("border-top-color", SurfaceColor.ToCssHexCompact(stroke.Colors.Top)));
            declarations.Add(Pair("border-right-color", SurfaceColor.ToCssHexCompact(stroke.Colors.Right)));
            declarations.Add(Pair("border-bottom-color", SurfaceColor.ToCssHexCompact(stroke.Colors.Bottom)));
            declarations.Add(Pair("border-left-color", SurfaceColor.ToCssHexCompact(stroke.Colors.Left)));
        }

        var radii = stroke.Radii;
        if (radii.Max > 0)
        {
            // P1·圆角硬夹取：min(r, 50%) 从源头杜绝「半径 > 半边长 → 胶囊/圆斑」，
            // 与 GDI+ 侧 BorderGeometry.Clamp 的下限同源（任何令牌值都不会把控件画成药丸）。
            declarations.Add(Pair("border-radius", CssValueList.JoinSpace(new[]
            {
                ClampHalf(radii.TopLeft), ClampHalf(radii.TopRight),
                ClampHalf(radii.BottomRight), ClampHalf(radii.BottomLeft),
            })));
        }
    }

    /// <summary>半径 → <c>min(r, 50%)</c>（CSS 百分比按对应轴/短边解析，等价于半边长硬上限）。</summary>
    private static string ClampHalf(float radius)
        => CssFunction.Call("min", CssValue.Px(radius), "50%");

    /// <summary>全局光态 → <c>--sl-*</c> 变量（唯一格式化实现；采样入口先投影成窄视图）。</summary>
    private static List<KeyValuePair<string, string>> LightVariables(SurfaceLightSample sample)
        => LightVariables(SurfaceLightState.From(sample));

    /// <summary>
    /// 页场 CSS（页面渐变 + 世界固定径向光 + 单条丝带）；渐变两端使用共享策略解析后的规范 ARGB。
    /// <para>HTML 保留显式开关与双 stop 门槛，不采用 GDI 的缺省开/页色补起点/终点回填；
    /// 径向位置、attachment、丝带与 gutter 等几何仍是 CSS 载体方言。</para>
    /// </summary>
    private static List<KeyValuePair<string, string>> PageFieldDeclarations(
        IReadOnlyDictionary<string, string> tokens,
        SurfaceAmbientPageDecision pageField)
    {
        var from = SurfaceColor.ToCssHexCompact(pageField.FromArgb!.Value);
        var to = SurfaceColor.ToCssHexCompact(pageField.ToArgb!.Value);
        var images = new List<string>
        {
            CssFunction.Call("linear-gradient", "45deg", from, to),
        };
        var attachments = new List<string> { "scroll" };

        var radialAlpha = Number(tokens, "ambient_radial_alpha", 0.42f);
        var radialRadius = Number(tokens, "ambient_radial_radius", 200f);
        var radialShape = $"circle {CssValue.Px(radialRadius)} at var(--sl-anchor-x,50%) var(--sl-anchor-y,30%)";
        images.Add(CssFunction.Call(
            "radial-gradient",
            radialShape,
            $"rgba(255,255,255,{CssValue.Ratio(radialAlpha)}) 0%",
            "transparent 100%"));
        attachments.Add("fixed");

        if (tokens.TryGetValue("glass_edge_light", out var ribbonColor)
            && tokens.TryGetValue("ambient_ribbon_alpha", out _))
        {
            var ribbonAlpha = Number(tokens, "ambient_ribbon_alpha", 0.30f);
            images.Add(CssFunction.Call(
                "linear-gradient",
                "135deg",
                "transparent 35%",
                $"{SurfaceColor.ToCssRgba(ribbonColor, ribbonAlpha)} 50%",
                "transparent 65%"));
            attachments.Add("scroll");
        }

        return new List<KeyValuePair<string, string>>
        {
            Pair("background-image", CssValueList.Join(images)),
            Pair("background-attachment", CssValueList.Join(attachments)),
            Pair("background-repeat", "no-repeat"),
            Pair("background-size", "auto"),
            // 页底单源：页场图的底色也取 --bg（运行时唯一写点 = 页色端口），
            // 页场规则被静态样式擦掉或未命中时露出的颜色与令牌一致，不再与渐变端点跳变。
            Pair("background-color", "var(--bg)"),
        };
    }

    private static float Number(IReadOnlyDictionary<string, string> tokens, string key, float fallback)
        => tokens.TryGetValue(key, out var text)
           && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    /// <summary>九宫格（slice 非空才产出 border-image 一套；调用方保证不再叠加 background 同图）。</summary>
    private static IEnumerable<KeyValuePair<string, string>> NineSlice(SurfaceTextureBinding texture)
    {
        var slice = texture.SliceText;
        yield return Pair("border-style", "solid");
        yield return Pair("border-image-source", CssFunction.Call("url", $"\"{texture.AssetKey}\""));
        yield return Pair("border-image-slice", $"{slice} fill");
        yield return Pair("border-image-repeat", texture.Repeat.Length > 0 ? texture.Repeat : "stretch");
        yield return Pair("border-image-width", slice);
    }

    /// <summary>渐变 stop → CSS（未声明位置则不带百分比，保持既有输出形态）。</summary>
    internal static string GradientStopsCss(GradientSpec gradient)
    {
        var parts = new List<string>(gradient.Stops.Count);
        foreach (var stop in gradient.Stops)
        {
            var text = SurfaceColor.ToCssHexCompact(stop.Argb);
            if (stop.HasPosition)
            {
                var percent = ((int)Math.Round(stop.Position * 100)).ToString(CultureInfo.InvariantCulture);
                text = $"{text} {percent}%";
            }

            parts.Add(text);
        }

        return CssValueList.Join(parts);
    }

    internal static KeyValuePair<string, string> Pair(string property, string value) => new(property, value);
}
