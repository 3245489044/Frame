#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using Card.Contract.Plan;
using Modules.Frameworks.SurfaceEffectivePlan;
using Share.Conversation.Rendering.Surface.Contract;
using Share.Conversation.Rendering.Surface.Selection;
using Share.SurfacePaint;
using UiBackend;

namespace Share.Conversation.Rendering.Surface.Gather;

/// <summary>
/// 表面计划装配（**唯一入口**）：把声明 + 档 + 用户覆盖组装成只读生效快照
/// <see cref="SurfacePlanBundle"/>，两载体（HTML / WinForms）与缓存键都只读快照。
/// <para>纪律：本类不读环境/存储；覆盖项由选择源显式传入。</para>
/// </summary>
public static class SurfacePlanBuilder
{
    /// <summary>覆盖令牌的来源标记。</summary>
    public const string SourceOverride = "override";

    /// <summary>声明令牌的来源标记。</summary>
    public const string SourceDeclared = "declared";

    /// <summary>
    /// 组装当前载体的全视图计划。
    /// </summary>
    /// <param name="program">表面程序。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="selection">选择快照（含档与覆盖）。</param>
    /// <param name="propertyChannel">属性写面通道（可空 ⇒ 不解析属性视图）。</param>
    /// <param name="profileOverride">强制档（装配期用将要生效的档，而不是选择源里的旧档）。</param>
    /// <param name="channel">逐面结论所用通道（draw / property / css）。</param>
    /// <param name="facts">
    /// 宿主事实快照（null ⇒ 按视图读 <see cref="SurfaceHostFacts.CurrentFor"/>）。
    /// <para>档位三键的唯一来源：调用方不再各自传 <c>declaredTier</c>/<c>reachableTier</c>/<c>budgetTier</c>
    /// （旧形态三个调用点全不传 ⇒ 全部落 <c>tier-undeclared</c>，与窗口级选层结论必然不一致）。</para>
    /// </param>
    /// <param name="decisions">
    /// 写出口决策源提供器（Card 计划；null 或返回 null ⇒ 不填决策，消费方显式降级为「未裁决」，禁本地重判）。
    /// <para>为什么是提供器：模块/宿主在装配期构造，声明计划可能晚于此；按构建时取值，避免把 null 冻结成常态。</para>
    /// </param>
    public static SurfacePlanBundle Build(
        SurfaceProgram program,
        string carrier,
        SurfaceSelection selection,
        string? propertyChannel = null,
        string? profileOverride = null,
        string channel = "draw",
        SurfaceHostFactsSnapshot? facts = null,
        Func<IUiSurfaceDecisionSource?>? decisions = null,
        SurfacePlanInputFacts? inputFacts = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(selection);
        if (!program.IsDeclared)
        {
            // 兜底已删除：未装载声明不再返回空计划（空计划会让所有消费方安静地画成平台默认）。
            throw new InvalidOperationException(
                $"surface-program-undeclared: carrier={carrier}（禁以空计划兜底）");
        }

        var effectiveCarrier = carrier ?? string.Empty;
        var profile = string.IsNullOrWhiteSpace(profileOverride) ? selection.ProfileId : profileOverride!;
        var declared = SurfaceResolver.TokensForProfile(program.Declaration, profile);
        var effective = ApplyOverrides(declared, selection.Overrides, out var sources);

        var views = new Dictionary<string, ResolvedSurface>(StringComparer.Ordinal);
        var issues = new List<SurfaceIssue>();
        // 决策源只取一次（同一帧同一快照）；只有同档 Card 计划才能参与本档解析。
        // 跨档时同时隔离材质选择和 alpha/出口决策，禁止「深档材质 + 浅档决策」的混合计划。
        var decisionSource = decisions?.Invoke();
        var cardProfileMatches = decisionSource is not null
            && string.Equals(decisionSource.Profile, profile, StringComparison.OrdinalIgnoreCase);
        if (decisionSource is not null && !cardProfileMatches)
        {
            issues.Add(new SurfaceIssue(
                "card-profile-mismatch",
                $"card={decisionSource.Profile ?? "<null>"};mechanism={profile};decisions=ignored"));
        }

        var drawDecisions = cardProfileMatches ? DecisionsFor(decisionSource, channel) : null;
        var propertyDecisions = cardProfileMatches ? DecisionsFor(decisionSource, propertyChannel) : null;
        Func<string, UiMaterialChoice?>? materialChooser = cardProfileMatches
            ? slot => decisionSource!.MaterialFor(slot, "root")
            : null;
        // 每个载体只建一次能力矩阵/层规格；契约求值与视图解析共用同一上下文（禁止第二套解析）。
        var context = SurfaceResolver.Prepare(program.Declaration);
        foreach (var view in program.Views.Keys)
        {
            var resolved = SurfaceResolver.Resolve(
                program.Declaration,
                context,
                view,
                effectiveCarrier,
                profile,
                tokens: effective,
                overrides: selection.Overrides,
                decisions: drawDecisions,
                materialChooser: materialChooser);
            views[view] = resolved;
            CollectIssues(view, resolved, issues);
        }

        var propertyViews = new Dictionary<string, ResolvedSurface>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(propertyChannel))
        {
            foreach (var view in program.Views.Keys)
            {
                propertyViews[view] = SurfaceResolver.Resolve(
                    program.Declaration,
                    context,
                    view,
                    effectiveCarrier,
                    profile,
                    tokens: effective,
                    overrides: selection.Overrides,
                    channel: propertyChannel,
                    decisions: propertyDecisions,
                    materialChooser: materialChooser);
            }
        }

        // 计划级槽表：档里声明但没有任何容器承载的槽（host_surface / nested_surface / leaf_surface 等）
        // 也要可解析，否则结构宿主在合成期读不到材质（无面/无边）。容器槽仍优先（见 FindMaterial）。
        var planMaterials = new Dictionary<string, ResolvedMaterial>(StringComparer.Ordinal);
        var slotProfile = string.IsNullOrWhiteSpace(profile) ? SurfaceResolver.DefaultProfile : profile;
        var slotSpec = program.Declaration.EffectiveProfile(slotProfile);
        if (slotSpec is null)
        {
            // 兜底已删除：档未声明不再回落到 default 档（回落会让「档没写」看起来像「档写对了」）。
            throw new InvalidOperationException(
                $"surface-profile-undeclared: profile={slotProfile}（禁以 default 档兜底）");
        }

        foreach (var slot in slotSpec.Materials.Keys)
        {
            if (SurfaceResolver.ResolveProfileSlot(
                    program.Declaration, context, slotProfile, effectiveCarrier, slot,
                    decisions: drawDecisions,
                    materialChooser: materialChooser,
                    tokens: effective,
                    overrides: selection.Overrides) is { } material)
            {
                planMaterials[slot] = material;
            }
        }

        // 逐面结论（**唯一构建点**）：槽枚举 → 宿主事实三键 → 解释器；消费方（四载体）读本表，
        // 不再各自算档位/算子，也不再自己 FindMaterial 后自判「能不能画」。
        // 事实寻址在此**一次**完成（未提供快照 ⇒ 默认视图的基础层），逐槽表不再自行读全局。
        var resolvedFacts = facts ?? SurfaceHostFacts.CurrentFor(effectiveCarrier, SurfaceHostFacts.DefaultView);
        var materialTable = SurfaceMaterialTable.From(program.Declaration);
        var faceResolutions = SurfaceFaceResolutionTable.Build(
            SurfacePlanBundle.EnumerateSlots(views, planMaterials),
            materialTable,
            effectiveCarrier,
            channel,
            resolvedFacts);

        var contract = SurfaceCapabilityContract.Evaluate(
            program.Declaration, context, effectiveCarrier, profile);
        // 透明性表（**唯一生产点**）：契约裁决 × 载体准入 × 逐槽写出口 → 行；G6 留帧事实。
        var transparency = UiTransparencyTable.Build(
            contract.SlotVerdicts, contract.BackdropAdmission, drawDecisions);
        var glassFrame = false;
        foreach (var verdict in contract.SlotVerdicts)
        {
            if (verdict.Verdict == UiGlassVerdict.Glass) glassFrame = true;
        }

        // 页底决策（唯一生产点 = UiPresentationPolicy.DecidePage）：窗口级玻璃只作上限，逐视图各判一次
        // （帧级结论不得套到单视图）。「能不能透」由载体能力事实决定：未登记/无合成器 ⇒ 降级 Opaque。
        var pageColor = decisionSource?.PageColorArgb;
        var carrierAbility = SurfaceCarrierRegistry.Resolve(effectiveCarrier, program.Declaration.Settings)
                             ?? SurfaceCarrierRegistry.Unregistered(effectiveCarrier);
        var windowPage = UiPresentationPolicy.DecidePage(
            effectiveCarrier, string.Empty, pageColor, glassFrame, glassFrame,
            carrierAbility.AlphaOutlet, carrierAbility.Composition);
        var pageDecisions = new Dictionary<string, UiPageDecision>(StringComparer.Ordinal);
        foreach (var pair in views)
        {
            var hasGlass = ViewHasGlass(pair.Value, contract);
            pageDecisions[pair.Key] = UiPresentationPolicy.DecidePage(
                effectiveCarrier, pair.Key, pageColor, glassFrame, hasGlass,
                carrierAbility.AlphaOutlet, carrierAbility.Composition);
        }

        // 装配期 fail-fast：页底不变式在此自校验（唯一调用点；违例立即抛，禁运行期静默压成黑底）。
        AssertPageDecisions(windowPage, pageDecisions);

        var requestFacts = inputFacts ?? SurfacePlanInputFacts.FromHostFacts(
            resolvedFacts,
            declarationFingerprint: program.Fingerprint);
        if (decisionSource is not null && string.IsNullOrEmpty(requestFacts.DecisionsFingerprint))
        {
            // 决策字典可能随 Card 计划重生成而内容变化；不能只用 profile 名代表整份决策。
            var decisionFields = new List<KeyValuePair<string, string?>>();
            foreach (var pair in decisionSource.Decisions)
            {
                var decision = pair.Value;
                decisionFields.Add(new("slot." + pair.Key, decision?.ToString()));
            }

            decisionFields.Add(new("pageColor", decisionSource.PageColorArgb?.ToString("X8")));
            requestFacts = requestFacts with
            {
                DecisionsFingerprint = SurfacePlanFingerprint.Compute(decisionFields),
            };
        }

        // 页底/页场门闩与 HTML 实际投影共用同一个展示裁决；其他载体不传主视图上下文，
        // 但其全部逐视图决策、载体 alpha/合成能力与视图结构仍进入有效指纹。
        var presentation = SurfacePlanHtmlPresentation.Resolve(
            SurfacePlanPageViewContext.CurrentPrimaryViewerName,
            views,
            windowPage,
            pageDecisions,
            effective);
        requestFacts = requestFacts.WithPagePresentation(presentation);

        var fingerprintFields = new List<KeyValuePair<string, string?>>
        {
            new("selection", selection.Fingerprint),
            new("selection.density", selection.DensityId),
            new("profile.requested", selection.ProfileId),
            new("profile.effective", profile),
            new("channel.draw", channel),
            new("channel.property", propertyChannel ?? string.Empty),
            new("view.requested", selection.ViewKey),
            new("page.carrier", carrierAbility.AlphaOutlet + "/" + carrierAbility.Composition),
            new("page.window-glass", glassFrame.ToString()),
        };
        fingerprintFields.AddRange(requestFacts.ToFields());
        var effectiveFingerprint = SurfacePlanFingerprint.Compute(fingerprintFields);

        return new SurfacePlanBundle(effectiveCarrier, profile, views, Distinguish(issues))
        {
            EffectiveInputFingerprint = effectiveFingerprint,
            RequestedProfileId = selection.ProfileId,
            InputRevision = requestFacts.CatalogRevision,
            Tokens = effective,
            DeclaredTokens = declared,
            TokenSources = sources,
            PlanMaterials = planMaterials,
            FaceResolutions = faceResolutions,
            Settings = program.Declaration.Settings,
            PropertyViews = propertyViews,
            DrawFace = SurfaceResolver.SummarizeFace(context, effectiveCarrier),
            PropertyFace = string.IsNullOrWhiteSpace(propertyChannel)
                ? new SurfaceFaceSummary(string.Empty, string.Empty)
                : SurfaceResolver.SummarizeFace(context, effectiveCarrier, propertyChannel),
            GlassLook = GlassLookOf(program.Declaration, effectiveCarrier),
            EngineLight = EngineLightOf(effective),
            RoleSlots = RoleSlotsOf(program.Declaration),
            Contract = contract,
            Transparency = transparency,
            WindowPageDecision = windowPage,
            PageDecisions = pageDecisions,
        };
    }

    /// <summary>
    /// 页底决策装配期自校验（**唯一调用点**）：窗口级与逐视图结论同受约束。
    /// </summary>
    /// <param name="window">窗口级决策。</param>
    /// <param name="pages">逐视图决策。</param>
    private static void AssertPageDecisions(
        UiPageDecision window, IReadOnlyDictionary<string, UiPageDecision> pages)
    {
        var all = new List<UiPageDecision>(pages.Count + 1) { window };
        all.AddRange(pages.Values);
        foreach (var decision in all)
        {
            UiPresentationPolicy.AssertLegal(decision);
        }
    }

    /// <summary>
    /// 本视图是否含玻璃槽（**唯一判定**：只读契约逐槽结论表，不重算层栈）。
    /// </summary>
    /// <param name="surface">已解析视图。</param>
    /// <param name="contract">能力契约（逐槽结论）。</param>
    private static bool ViewHasGlass(ResolvedSurface surface, SurfaceCapabilityContract contract)
    {
        foreach (var container in surface.Containers)
        {
            foreach (var slot in container.Materials.Keys)
            {
                if (contract.SlotVerdictMap.TryGetValue(slot, out var verdict)
                    && verdict == UiGlassVerdict.Glass)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 按通道取出「槽 → 写出口决策」投影（**唯一实现**；无决策源或通道不可判定 ⇒ null）。
    /// <para>材质解析只读本投影；决策本体仍由 Card 计划生产，禁在此再判一次。</para>
    /// </summary>
    /// <param name="source">决策源（可空）。</param>
    /// <param name="channel">写面通道（draw / property；其余通道无逐槽决策）。</param>
    public static IReadOnlyDictionary<string, UiSurfaceDecision>? DecisionsFor(
        IUiSurfaceDecisionSource? source, string? channel)
    {
        if (source is null) return null;
        if (ChannelOf(channel) is not { } target) return null;

        var map = new Dictionary<string, UiSurfaceDecision>(StringComparer.Ordinal);
        foreach (var slot in source.Decisions.Keys)
        {
            if (source.DecisionFor(slot, target) is { } decision) map[slot] = decision;
        }

        return map;
    }

    /// <summary>写面通道词 → 受控通道（未登记词 ⇒ null：该通道没有逐槽决策）。</summary>
    /// <param name="channel">通道词（可空 ⇒ 绘制通道）。</param>
    private static UiPipelineChannel? ChannelOf(string? channel)
        => (channel ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "property" => UiPipelineChannel.Property,
            "" or "draw" => UiPipelineChannel.OwnerDraw,
            _ => null,
        };

    /// <summary>
    /// 叠加用户覆盖（最高优先级）并记录来源。
    /// </summary>
    /// <param name="declared">声明令牌。</param>
    /// <param name="overrides">覆盖令牌（可空）。</param>
    /// <param name="sources">键 → 来源（仅覆盖键）。</param>
    public static Dictionary<string, string> ApplyOverrides(
        IReadOnlyDictionary<string, string> declared,
        IReadOnlyDictionary<string, string>? overrides,
        out IReadOnlyDictionary<string, string> sources)
    {
        var tokens = new Dictionary<string, string>(declared, StringComparer.Ordinal);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (overrides is not null)
        {
            foreach (var pair in overrides)
            {
                if (string.IsNullOrEmpty(pair.Key)) continue;
                tokens[pair.Key] = pair.Value ?? string.Empty;
                map[pair.Key] = SourceOverride;
            }
        }

        // 覆盖表同时承载 <token>_alpha 语义；在唯一令牌快照里一次换算完成，
        // 视图、计划级槽和 CSS 变量都读取同一份最终颜色。
        SurfaceTokenAlphaOverrides.Apply(tokens, overrides ?? new Dictionary<string, string>());
        sources = map;
        return tokens;
    }

    /// <summary>玻璃形态声明表（<c>glass_*</c> 的 tier 键 <c>t0..t4</c> + 兑现表；未声明 ⇒ 空表）。</summary>
    /// <param name="declaration">表面声明。</param>
    /// <param name="carrierId">
    /// 载体 id（决定兑现表读哪一组 <c>caps</c>；<c>null</c> = 未指明载体，逐格仍是显式 <c>assumed</c>，不静默补默认为 supported）。
    /// </param>
    public static SurfaceGlassLookTable GlassLookOf(SurfaceProgramDeclaration declaration, string? carrierId = null)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        var layers = new Dictionary<GlassTier, SurfaceGlassLayer>();
        foreach (var tier in SurfaceTierCompat.SupportedTiers)
        {
            var key = "t" + SurfaceTierCompat.OrderOf(tier).ToString(CultureInfo.InvariantCulture);
            var hasAny = false;
            // 逐项读声明令牌：令牌名来自登记表，新增光学项不需要在这里追加一行。
            var all = SurfaceGlassParameterRegistry.All;
            var values = new float[all.Count];
            for (var i = 0; i < all.Count; i++)
            {
                values[i] = TierFloat(declaration, all[i].DeclarationToken, key, ref hasAny);
            }

            if (hasAny)
            {
                layers[tier] = new SurfaceGlassLayer(values);
            }
        }

        var tintArgb = 0;
        if (declaration.Tokens.TryGetValue("glass_tint", out var tint)
            && TryDefault(tint, out var text)
            && SurfaceColorParser.TryParseArgb(text, out var argb))
        {
            tintArgb = argb;
        }

        // 体积光学与档位形态独立（缺 tier 声明也可能声明了 τ/Ior/吸收色）：两者都无才是「未装配」。
        var optics = OpticsOf(declaration);
        if (layers.Count == 0 && optics == SurfaceGlassOptics.None) return SurfaceGlassLookTable.Empty;

        // 兑现表：读该载体的原始 caps 词典（缺键才兜底并标 assumed；不走 CapabilityMatrix —— 它把缺键压成 unsupported）。
        var carrierKey = carrierId ?? string.Empty;
        var delivery = SurfaceGlassDeliveryTable.FromCaps(
            carrierKey,
            declaration.Carriers.TryGetValue(carrierKey, out var carrierSpec) ? carrierSpec.Caps : null);

        return new SurfaceGlassLookTable(layers, tintArgb, optics, delivery);
    }

    /// <summary>
    /// 体积光学声明值（<c>glass_transmittance / glass_absorb_color / glass_ior / glass_blur_per_depth</c>）。
    /// <para>缺令牌 ⇒ 该字段 <c>null</c>（Unknown），**不补缺省**（0 与「没声明」是两个事实）。
    /// 值域夹取与登记表自洽校验的唯一执行点 = <see cref="SurfaceGlassOpticalRules"/>（越界即夹、登记漂移即抛）；
    /// τ→σ 的唯一换算是 <c>MathematicalAlgorithms.Optics.OpticalMath.SigmaFromTransmittance</c>。
    /// 板厚不在此处：唯一来源是层 <c>thickness</c>（<c>glass_thickness</c> 令牌已退役）。</para>
    /// </summary>
    /// <param name="declaration">表面声明。</param>
    private static SurfaceGlassOptics OpticsOf(SurfaceProgramDeclaration declaration)
    {
        SurfaceGlassOpticalRules.EnsureOpticalValid();
        return new(
            TokenOpticalFloat(declaration.Tokens, SurfaceGlassOpticalRules.TokenTransmittance),
            AbsorbColorOf(declaration.Tokens),
            TokenOpticalFloat(declaration.Tokens, SurfaceGlassOpticalRules.TokenIor),
            TokenOpticalFloat(declaration.Tokens, SurfaceGlassOpticalRules.TokenBlurPerDepth));
    }

    /// <summary>介质吸收色令牌（缺声明 / 非法色 ⇒ <c>null</c>；越界掩到 0xRRGGBB）。</summary>
    /// <param name="tokens">令牌表（token → 档位 → 值）。</param>
    private static int? AbsorbColorOf(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> tokens)
        => tokens.TryGetValue(SurfaceGlassOpticalRules.TokenAbsorbColor, out var values)
           && TryDefault(values, out var text)
           && SurfaceColorParser.TryParseArgb(text, out var argb)
            ? (int)SurfaceGlassOpticalRules.ClampOptical(
                SurfaceGlassOpticalRules.TokenAbsorbColor, argb & 0xFFFFFF)
            : null;

    /// <summary>可空光学浮点令牌：缺令牌 / 空值 / 非法 ⇒ <c>null</c>（不回落 0）；合法值经登记表夹取。</summary>
    /// <param name="tokens">令牌表（token → 档位 → 值）。</param>
    /// <param name="key">令牌名。</param>
    private static float? TokenOpticalFloat(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> tokens, string key)
    {
        if (!tokens.TryGetValue(key, out var values) || !TryDefault(values, out var text)) return null;
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || !float.IsFinite(value))
        {
            return null;
        }

        return SurfaceGlassOpticalRules.ClampOptical(key, value);
    }

    /// <summary>引擎光 look 子集（<c>light_*</c>；未声明字段保持 NaN ⇒ 引擎派生）。</summary>
    /// <param name="tokens">生效令牌表。</param>
    public static SurfaceLightLook EngineLightOf(IReadOnlyDictionary<string, string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var tint = 0;
        if (tokens.TryGetValue("light_tint", out var tintText)
            && SurfaceColorParser.TryParseArgb(tintText, out var argb))
        {
            tint = argb;
        }

        return new SurfaceLightLook(
            TokenFloat(tokens, "light_sun_azimuth"),
            TokenFloat(tokens, "light_sun_elevation"),
            TokenFloat(tokens, "light_sun_intensity"),
            TokenFloat(tokens, "light_ambient"),
            TokenFloat(tokens, "light_warmth"),
            tint);
    }

    /// <summary>角色 → 材质槽（声明 <c>role_*_slot</c>）。</summary>
    /// <param name="declaration">表面声明。</param>
    public static IReadOnlyDictionary<string, string> RoleSlotsOf(SurfaceProgramDeclaration declaration)
    {
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var role in new[] { SurfaceRolePolicy.Host, SurfaceRolePolicy.Card, SurfaceRolePolicy.Nested,
                     SurfaceRolePolicy.Leaf, SurfaceRolePolicy.Region, SurfaceRolePolicy.Stream, SurfaceRolePolicy.Overlay })
        {
            if (declaration.Settings.TryGetValue("role_" + role + "_slot", out var slot) && slot.Length > 0)
            {
                slots[role] = slot;
            }
        }

        return slots;
    }

    /// <summary>
    /// 收集一条视图内的全部 issue（**层级单点登记**）：视图级 / 容器级 / 材质级各写一次，禁止跨层复制。
    /// <para>
    /// 归属规则（与 <see cref="SurfaceResolver"/> 的 issue 归属契约同一口径）：
    /// 视图级 = 视图自身问题；容器级 = 容器结构问题（mapping）；材质级 = 层/资源/装饰问题。
    /// 三层的定位前缀由 <see cref="Locate(string, string)"/> 三个重载唯一构造，语法为
    /// <c>view[:container[:slot]]:detail</c> —— 材质级恒带 slot 段，容器级恒不带，
    /// 因此同一条事实只会出现一次，不会产生「少一段 slot」的平行副本。
    /// </para>
    /// </summary>
    private static void CollectIssues(string view, ResolvedSurface resolved, List<SurfaceIssue> issues)
    {
        foreach (var issue in resolved.Issues)
        {
            issues.Add(new SurfaceIssue(issue.Code, Locate(view, issue.Detail)));
        }

        foreach (var container in resolved.Containers)
        {
            foreach (var issue in container.Issues)
            {
                issues.Add(new SurfaceIssue(issue.Code, Locate(view, container.Id, issue.Detail)));
            }

            foreach (var material in container.Materials.Values)
            {
                foreach (var issue in material.Issues)
                {
                    issues.Add(new SurfaceIssue(
                        issue.Code, Locate(view, container.Id, material.Slot, issue.Detail)));
                }
            }
        }
    }

    /// <summary>视图级定位（<c>view:detail</c>）。</summary>
    private static string Locate(string view, string detail)
        => view + ":" + detail;

    /// <summary>容器级定位（<c>view:container:detail</c>）。</summary>
    private static string Locate(string view, string containerId, string detail)
        => view + ":" + containerId + ":" + detail;

    /// <summary>材质级定位（<c>view:container:slot:detail</c>）。</summary>
    private static string Locate(string view, string containerId, string slot, string detail)
        => view + ":" + containerId + ":" + slot + ":" + detail;

    private static float TokenFloat(IReadOnlyDictionary<string, string> tokens, string key)
        => tokens.TryGetValue(key, out var text)
           && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
           && float.IsFinite(value)
            ? value
            : float.NaN;

    private static float TierFloat(
        SurfaceProgramDeclaration declaration, string token, string tier, ref bool hasAny)
    {
        if (!declaration.Tokens.TryGetValue(token, out var values) || !values.TryGetValue(tier, out var text))
        {
            return 0f;
        }

        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || !float.IsFinite(value))
        {
            return 0f;
        }

        hasAny = true;
        return value;
    }

    /// <summary>
    /// 取令牌的 <c>default</c> 档值：缺 <c>default</c> ⇒ false（Unknown），**不再退化为「字典里第一个非空值」**。
    /// <para>档位键（<c>t0..t4</c> / <c>light/dark/show</c>）必须由读取方按自己的轴显式解析；
    /// 让 default 之外的键在 default 缺失时「碰巧生效」是静默默认出口。</para>
    /// </summary>
    private static bool TryDefault(IReadOnlyDictionary<string, string> values, out string text)
    {
        if (values.TryGetValue("default", out var declaredText) && declaredText.Length > 0)
        {
            text = declaredText;
            return true;
        }

        text = string.Empty;
        return false;
    }

    private static IReadOnlyDictionary<string, ResolvedSurface> EmptyViews()
        => new Dictionary<string, ResolvedSurface>(StringComparer.Ordinal);

    /// <summary>
    /// 稳定去重：键 = <c>Code|Detail</c>。
    /// <para>
    /// Detail 已由 <see cref="CollectIssues"/> 的 <c>Locate</c> 归一成唯一定位（<c>view[:container[:slot]]:detail</c>），
    /// 同一事实不会以不同前缀出现两次；本方法只兜「同一事实被两个视图/两个槽各自合法命中」的重复。
    /// </para>
    /// </summary>
    private static IReadOnlyList<SurfaceIssue> Distinguish(List<SurfaceIssue> issues)
    {
        if (issues.Count == 0) return Array.Empty<SurfaceIssue>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SurfaceIssue>(issues.Count);
        foreach (var issue in issues)
        {
            if (seen.Add(issue.Code + "|" + issue.Detail)) result.Add(issue);
        }

        return result;
    }
}
