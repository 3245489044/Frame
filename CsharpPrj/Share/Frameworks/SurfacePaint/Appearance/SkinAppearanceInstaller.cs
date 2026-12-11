#nullable enable

using System;
using System.Collections.Generic;
using Card.Contract.Plan;
using System.Drawing;
using System.Linq;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Gather;
using Share.Conversation.Rendering.Surface.Selection;
using Share.SurfacePaint;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Diagnostics;
using Share.SurfacePaint.Engine;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace Share.SurfacePaint.Appearance;

/// <summary>
/// 外观安装器（**载体无关的唯一装配入口**）：吃表面声明 → 解析材质目录 + 全局回退材质 → 点亮 owner-draw。
/// <para>宿主只需一行：<c>SkinAppearanceInstaller.Install(program, profileId, carrierId)</c>；运行期换档走唯一入口 <see cref="SurfaceAppearanceSwitch"/>。</para>
/// <para>声明不可用 ⇒ 卸载并回到纯属性着色（零回归）；档位由调用方显式给出，禁代码硬编码。</para>
/// <para>载体事实（property 通道 id / 页面兜底色 / owner-draw 开关 / 引擎光 / 重挂）只经
/// <see cref="ISurfaceInstallTarget"/>，用户态偏好只经 <see cref="ISurfacePreferenceStore"/>；本类不引用任何宿主程序集。</para>
/// </summary>
public static class SkinAppearanceInstaller
{
    /// <summary>按声明安装（幂等；可重复调用以换档）。</summary>
    /// <param name="program">表面声明（<c>surface.generated.json</c> 解析结果）。</param>
    /// <param name="profileId">外观档（**显式必填**：档位只有一个来源，见 <see cref="SurfaceAppearanceSwitch"/>）。</param>
    /// <param name="carrierId">载体 id（**必填**：框架不给载体默认值）。</param>
    /// <returns>是否已启用 owner-draw。</returns>
    public static bool Install(
        SurfaceProgramDeclaration program,
        string profileId,
        string carrierId)
    {
        if (program is null || !program.IsDeclared || string.IsNullOrWhiteSpace(profileId))
        {
            Uninstall();
            return false;
        }

        var target = SurfaceAppearancePorts.RequireInstallTarget();
        var preferences = SurfaceAppearancePorts.RequirePreferences();
        var profile = profileId.Trim();
        // 画质设置（用户态，数据根同 UI 布局）：只覆盖引擎/质量/玻璃/光场；档位不在此处覆盖。
        var quality = preferences.LoadOverrides();
        // 覆盖项唯一发布点：两载体与缓存键都从选择源读到同一份「参与解析的覆盖」。
        SurfaceSelectionProvider.Current.Overrides = quality.ToTokenOverrides();

        // 生效快照（唯一装配入口）：声明 + 档 + 覆盖 ⇒ 全视图/令牌/设置/玻璃/引擎光同源。
        var bundle = SurfacePlanBuilder.Build(
            SurfaceProgram.From(program),
            carrierId,
            SurfaceSelectionProvider.Current.Select("render-surface", carrierId),
            target.PropertyChannelId,
            profileOverride: profile,
            decisions: () => target.SurfaceDecisions,
            inputFacts: SurfacePlanInputFacts.FromHostFacts(
                null,
                declarationFingerprint: program.Fingerprint,
                catalogRevision: SurfaceMaterialCatalog.Revision,
                pageRevision: PageColorSource.Revision));
        // 解析摘要（additive 可观测字段）：属性面为何落 L2 可据此直接判定，不再从层栈/像素反推。
        // propertyFill = 属性通道 fill 能力词（当前声明 supported）；propertyAlpha = alpha 处理原因码（如 alpha-opaque-only）。
        SurfaceCompatLog.Log("SurfaceResolver_face_summary", new
        {
            carrier = carrierId,
            profile,
            propertyChannel = target.PropertyChannelId,
            propertyFill = bundle.PropertyFace.Fill,
            propertyAlpha = bundle.PropertyFace.Alpha,
            drawFill = bundle.DrawFace.Fill,
            drawAlpha = bundle.DrawFace.Alpha,
            views = bundle.Views.Count,
            propertyViews = bundle.PropertyViews.Count,
        });
        // 容器目录（draw / property 两面）由单一实现构建：键规则只在这里生效一次。
        var byKey = SurfaceMaterialIndex.Build(bundle.Views.Values);
        var byKeyProperty = SurfaceMaterialIndex.Build(bundle.PropertyViews.Values);

        // 能力矩阵/层规格只建一次：档级单槽查询（page/role slot）共用同一上下文。
        var context = SurfaceResolver.Prepare(program);
        // 页底色/body 姿态的**同一次发布**：颜色取本档令牌，姿态取窗口级页底决策。
        // 两参同源仍成立（同一次装配、同一档位），但颜色不再走计划平铺常量（见下条注释）。
        var windowPage = bundle.WindowPageDecision;
        // 页底色取「本档令牌」（唯一按 skin 取值的解析入口 SurfaceResolver.TokensForProfile），
        // 不取计划里的平铺常量：平铺声明没有档位维，深档/展示档会把浅档页色当作基色，
        // 属性面预合成、窗体底色、HTML --bg 会一起偏亮（同一页色在四个出口同时错）。
        // 平铺值只在声明缺 page_fill 时兜底，并显式记账（缺声明 ≠ 取错档）。
        var pageTokens = SurfaceResolver.TokensForProfile(program, profile);
        var pageBackground = ResolvePageBackground(pageTokens, windowPage.PageColorArgb, profile);
        // 页面装饰层：唯一取值来源 = 当前档令牌（浅档主/深档备），代码端零颜色分支。
        // 壁纸 id：唯一来源 = 生效令牌表（用户覆盖已由 SurfacePlanBuilder 投影进令牌；Profile 回退已删除）。
        // 解析唯一入口 = SurfaceWallpaperSelection（禁在此再写 Profile/文件名推断的第二套选择）。
        var effectiveProfile = program.EffectiveProfile(profile);
        var ambientTokens = bundle.Tokens;

        var ambient = SurfaceAmbientTokens.FromTokens(ambientTokens);
        var uiSkin = effectiveProfile is not null
                     && effectiveProfile.Values.TryGetValue("ui_skin", out var skinValue)
            ? skinValue
            : null;
        var wallpaperSpec = SurfaceWallpaperSelection.Resolve(ambientTokens, uiSkin);

        ambient.Wallpaper = wallpaperSpec;
        SurfaceAmbientScene.Configure(ambient);
        SurfaceWallpaperRuntime.Accept(wallpaperSpec);
        // 引擎帧开关/质量档（配置态，非代码分支；缺失 ⇒ 默认 on/balanced）；用户设置优先。
        // 预算/玻璃上限都从这同一份「生效质量档」派生（禁常量默认）。
        var engineEnabled = !bundle.Settings.TryGetValue("surface_engine", out var engineSwitch)
            || !string.Equals(engineSwitch, "off", StringComparison.OrdinalIgnoreCase);
        if (quality.EngineEnabled is { } engineOverride)
            engineEnabled = engineOverride;

        var engineQuality = bundle.Settings.TryGetValue("surface_engine_quality", out var declaredQuality)
            ? declaredQuality
            : null;
        if (!string.IsNullOrWhiteSpace(quality.EngineQuality))
            engineQuality = quality.EngineQuality;

        // G-1 宿主合成真值登记（**基础层唯一装配入口**）：一份声明一次写入。
        // 所有权：装配期声明进进程级基础层（SurfaceHostFacts）；运行期窗口采集值进窗口覆盖层
        // （SurfaceHostFactOverlay），两者只经 SurfaceHostFactResolver 按字段合并 —— 本处**不得**写窗口槽。
        // 键展开（默认键 + 载体键）由 SurfaceHostFacts.DeclareForCarrier 单点决定，本处不再自己拼键。
        var hostDeclaration = new SurfaceHostDeclaration
        {
            Composition = new SurfaceCompositionCapability(
                SurfaceCompositionMode.EngineComposition,
                SurfaceAlphaMode.Premultiplied,
                SupportsOwnerDraw: true,
                SupportsGpuComposition: true,
                SupportsDesktopBackdrop: false,
                "winforms-owner-draw"),
            // 预算 = 生效质量档的唯一映射（minimal/balanced/full ⇒ T0/T2/T4）。
            Budget = SurfaceFrameBudget.FromQuality(SurfaceFrameBudget.ParseQuality(engineQuality)),
            // 声明上限：唯一推导入口（用户显式档优先，否则形态声明表最高档；两者皆无 ⇒ 未声明）。
            // 预算可达上限**不是声明**：它只作 Clamp 的 budget.quality 键参与 min，不得冒充 declared.tier。
            Declared = SurfaceDeclaredTier.ForCarrier(quality.Tier, bundle.GlassLook),
            // 玻璃形态：声明表唯一值源（tier 参数/染色），选层不再按 tier 硬编码。
            Look = bundle.GlassLook ?? SurfaceGlassLookTable.Empty,
        };
        SurfaceEngineFramePump.Enabled = engineEnabled;
        // 覆盖项被清空 ⇒ 回到声明默认（原先只在非空时赋值，清空设置后旧档位残留）。
        SurfaceEngineFramePump.Quality = string.IsNullOrWhiteSpace(engineQuality) ? "balanced" : engineQuality!;
        // 引擎光 look 子集：生效快照唯一来源，泵只负责把 JSON 交给引擎（引擎侧仍可派生缺省字段）。
        target.SetEngineLight(bundle.EngineLight);
        // 能力契约（结构槽已迁入 SurfaceCapabilityContract；求值在 SurfacePlanBuilder 一次完成）。
        // 与 ambient/quality 开关解耦：声明不满足即红——不再用 ambient.HasScene 门控（那会让静音档静默合法）。
        var contract = bundle.Contract;
        SkinDiagnostics.RecordContract(contract);
        // 属性通道契约：同一求值入口 + 同一张逐槽裁决表，只把写面通道换成属性面（无属性通道 ⇒ 显式空契约）。
        // 用途 = 属性面分类（Glass ⇒ 染色近似；NonGlass ⇒ contract-slot-not-glass:<slot>），不是发布阻断。
        SkinDiagnostics.RecordPropertyContract(string.IsNullOrWhiteSpace(target.PropertyChannelId)
            ? SurfaceCapabilityContract.Empty
            : SurfaceCapabilityContract.Evaluate(
                program, context, carrierId, profile, target.PropertyChannelId));
        // 契约准入进宿主事实：让 WinForms 的选层带上「本载体 backdrop 是 supported / emulated / unsupported」，
        // 不再默认 Unknown（那会让 Unsupported 也照出玻璃，与契约结论相反）。
        SurfaceHostFacts.DeclareForCarrier(carrierId, SurfaceHostFacts.DefaultView, hostDeclaration with
        {
            Admission = contract?.BackdropAdmission ?? SurfaceBackdropAdmission.Unknown,
        });
        // D1（方案 11 §5）：声明期缺陷（A 类）在装配期 fail-fast —— 不再「记日志后继续出兜底像素」。
        // 分级单源 = SurfaceCapabilityContract.IsDeclarationFault；本处只汇总「契约违例 ∪ 计划降级」，不持第二份码表。
        var declarationFaults = new List<SurfaceIssue>(contract.DeclarationFaults);
        foreach (var issue in bundle.Degradations)
        {
            if (SurfaceCapabilityContract.IsDeclarationFault(issue.Code) && !declarationFaults.Contains(issue))
            {
                declarationFaults.Add(issue);
            }
        }

        var decorUndeclared = string.Join(",", contract.Violations
            .Where(issue => string.Equals(issue.Code, "decor-undeclared", StringComparison.Ordinal))
            .Select(issue => issue.Detail));
        if (declarationFaults.Count > 0)
        {
            // G8：失败信封单实现（调用点不再手拼「前缀: 码:详情; …」）。
            throw new InvalidOperationException(FailureEnvelope.FormatIssues(
                "surface.declaration-fault",
                declarationFaults.Select(issue => (issue.Code, (string?)issue.Detail))));
        }


        // C-2/E-5：同一契约的两个投影（Violations / Unmet）不得给出相反结论（AX.StateSnapshot）。
        // 判据：violations 非空 ⇒ unmet 不得是 None。Unmet 是分类标签，未覆盖的类别不得把
        // 「有违例」压成「无未达」；此处取首个违例的分类码作为可见值（受控词来自 issue.Code）。
        var violations = contract.Violations;
        var unmetText = violations.Count > 0
            && string.Equals(contract.Unmet.ToString(), "None", StringComparison.OrdinalIgnoreCase)
                ? violations[0].Code
                : contract.Unmet.ToString();

        // A 类已 fail-fast；剩余只可能是 B 类（能力归属）：D2 前保持可见化，D2 后由矩阵单值承担。
        if (violations.Count > 0)
        {
            SurfaceCompatLog.Log("SkinAppearance_ContractViolation", new
            {
                profile,
                carrier = carrierId,
                requires = contract.Requires.ToString(),
                violations = violations
                    .Select(issue => FailureEnvelope.CodeDetail(issue.Code, issue.Detail))
                    .ToArray(),
            });
        }


        // 安装期裁决汇总（一条事实）：让「这个载体为什么没玻璃」在启动期可读，不必等运行时从帧行反推。
        // 不复用 SkinAppearance_Install：该模板占位符集封闭，多出的字段不会被打印（静默丢弃），故走独立 id
        // （未注册时按既有降级路径落 DEBUG 原始载荷，payload 全量可见）。
        var glassSlots = contract.SlotVerdicts
            .Where(verdict => verdict.Verdict == UiGlassVerdict.Glass)
            .Select(verdict => verdict.Slot)
            .OrderBy(slot => slot, StringComparer.Ordinal)
            .ToArray();
        // 语义分列（不再用 Math.Max 兜底掩盖自相矛盾）：
        // - Unmet     = 载体未兑现已声明图元（真违例），来自 SlotVerdicts 与 Degradations 两个观察点；
        // - Degraded  = 载体以 emulated 兑现（已准入），只来自 Degradations 的 carrier-degraded 码。
        // 二者此前共用 carrier-unmet 码，导致「已准入」被计入未兑现；现由码本身承载语义。
        var carrierUnmetBySlot = contract.SlotVerdicts.Count(
            verdict => verdict.Verdict == UiGlassVerdict.CarrierUnmet);
        var carrierUnmetByDegradation = contract.Degradations.Count(
            issue => issue.Code.ToString().StartsWith("carrier-unmet", StringComparison.OrdinalIgnoreCase));
        var carrierUnmet = Math.Max(carrierUnmetBySlot, carrierUnmetByDegradation);
        var carrierDegraded = contract.Degradations.Count(
            issue => issue.Code.ToString().StartsWith("carrier-degraded", StringComparison.OrdinalIgnoreCase));
        // 契约保真等级（与能力准入分轴）：admitsGlass=true 只说明能力门放行，不说明声明档已达成。
        // Unmet 或 Degraded 任一非 0 ⇒ emulated；无玻璃槽 ⇒ opaque；两者皆 0 才是 exact。
        var fidelity = glassSlots.Length == 0
            ? "opaque"
            : (carrierUnmet > 0
               || carrierDegraded > 0
               || !string.Equals(unmetText, "None", StringComparison.OrdinalIgnoreCase))
                ? "emulated"
                : "exact";
        SurfaceCompatLog.Log("SkinAppearance_ContractVerdict", new
        {
            profile,
            carrier = carrierId,
            channel = contract.Channel,
            backdropAdmission = contract.BackdropAdmission.ToString(),
            admitsGlass = contract.AdmitsGlassBackdrop,
            requires = contract.Requires.ToString(),
            effectiveRequires = contract.EffectiveRequires.ToString(),
            unmet = unmetText,
            fidelity,
            slots = contract.SlotVerdicts.Count,
            glassSlots = glassSlots.Length,
            glassSlotNames = string.Join(",", glassSlots),
            carrierUnmet,
            carrierDegraded,
            degradations = SummarizeDegradations(contract.Degradations),
            // 登记表读取面（R-04）：All 的唯一读者是诊断（装配期落一条载体清单），不参与像素裁决。
            carriers = Share.Conversation.Rendering.Surface.SurfaceCarrierRegistry.All.Count,
        });
        var global = SelectGlobal(byKey, SurfaceSlotNames.PanelSurface);
        // 材质解析按通道读同一张 Card 决策表（alpha 唯一裁决点）；无决策源 ⇒ null ⇒ 已登记降级口径。
        var propertyDecisions = SurfacePlanBuilder.DecisionsFor(target.SurfaceDecisions, target.PropertyChannelId);
        var drawDecisions = SurfacePlanBuilder.DecisionsFor(target.SurfaceDecisions, "draw");
        // C3：与机制层同档时，材质/兜底由 Card 计划给出；不同档保持机制层映射（禁跨档错配）。
        Func<string, UiMaterialChoice?>? materialChooser = target.SurfaceDecisions is { } decisionSource
            && string.Equals(decisionSource.Profile, profile, StringComparison.OrdinalIgnoreCase)
                ? slot => decisionSource.MaterialFor(slot, "root")
                : null;
        // 属性通道全局回退：优先声明档的 row_surface（实心 muted 材质），缺失才回落面板槽（零回归）。
        var globalProperty = SurfaceResolver.ResolveProfileSlot(
                                program, context, profile, carrierId, SurfaceSlotNames.RowSurface,
                                target.PropertyChannelId, propertyDecisions, materialChooser)
                            ?? SelectGlobal(byKeyProperty, SurfaceSlotNames.PanelSurface);
        // 族槽目录：槽名来自族声明（不是装配器硬编码），draw / property 各解析一次。
        var familyProperty = SurfaceFamilyMaterialIndex.Build(SurfaceControlFamilyRegistry.Families, slot => SurfaceResolver.ResolveProfileSlot(
                program, context, profile, carrierId, slot, target.PropertyChannelId, propertyDecisions, materialChooser));
        var familyDraw = SurfaceFamilyMaterialIndex.Build(SurfaceControlFamilyRegistry.Families, slot => SurfaceResolver.ResolveProfileSlot(
                program, context, profile, carrierId, slot, channel: null, decisions: drawDecisions, materialChooser: materialChooser));
        var controlFace = familyProperty.TryGetValue(SurfaceSlotNames.ControlFace, out var face) ? face : null;
        // 发布面（唯一写入口）：七个面（draw/property 容器目录、draw/property 族槽、draw/property 全局回退、页面底色）
        // 一次整份快照发布，代次只 +1；「哪些字段必须一起换」由类型固定，不再靠调用方纪律。
        // 绘制容器目录必须发布：只发属性通道会让 owner-draw 查找恒 miss（catalogEntries=0 直到别的插件写入）。
        // 载荷先构造后发布：构造期抛异常 ⇒ 目录与底色保持上一次装配结果，不产生半发布状态。
        // 属性通道磨砂（声明单源）：只读本档 values.property_frost；缺省/未知 ⇒ 关（零回归）。
        var propertyFrost = program.Profiles.TryGetValue(profile, out var profileDeclaration)
                            && profileDeclaration.Values is { } profileValues
                            && profileValues.TryGetValue("property_frost", out var frostText)
                            && (string.Equals(frostText, "on", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(frostText, "true", StringComparison.OrdinalIgnoreCase)
                                || frostText == "1");
        var publication = new SurfaceMaterialPublication(
            byKey, byKeyProperty, familyDraw, familyProperty, global, globalProperty, pageBackground,
            propertyFrost);
        SurfaceMaterialCatalog.Publish(publication);
        // 页色端口（进程级·唯一写者）：与目录发布同一次装配写一次，页色与 body 姿态成对给出；
        // 四个页底写点（窗体/叶子/合成基/控制器）此后只读本端口（禁各自读计划/目录）。
        // 页色 = 本档 page_fill 令牌（按 skin 取值）；body 姿态 = 同一窗口级页底决策。
        PageColorSource.Publish(
            pageBackground is { } publishedPage ? unchecked((uint)publishedPage.ToArgb()) : null,
            windowPage.HtmlBody == UiHtmlBodyKind.Transparent);
        // 启用判据单源（禁各自数自己那份目录）：装配器与宿主都读同一谓词。
        var enabled = SkinMaterialCatalog.HasPublishedSurfaces;
        target.OwnerDrawEnabled = enabled;


        // 指针光（声明令牌单源）：weight = 峰值权重（0 = 关闭/回滚），sigma = 半径系数，boost = 高光增幅。
        var tokens = bundle.Tokens;
        // 鼠标光源（用户态，画质面板）：关闭 ⇒ 指针不再是光源成员（不采样/不发布/不生成 HTML 指针变量）；
        // 环境光与静止光场不受影响。未记录 ⇒ 开启（升级前后行为一致）。
        var pointerEnabled = quality.PointerEnabled ?? true;
        SurfaceLightPointer.ConfigureEnabled(pointerEnabled);
        var pointerWeight = SurfaceLightPointer.PointerWeight;
        var pointerSigma = SurfaceLightPointer.PointerSigma;
        var pointerBoost = SurfaceLightPointer.SpecBoost;
        if (tokens.TryGetValue("light_pointer_weight", out var weightText)
            && float.TryParse(weightText, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsedWeight))
        {
            pointerWeight = parsedWeight;
        }
        if (tokens.TryGetValue("light_pointer_sigma", out var sigmaText)
            && float.TryParse(sigmaText, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsedSigma))
        {
            pointerSigma = parsedSigma;
        }
        if (tokens.TryGetValue("light_pointer_spec_boost", out var boostText)
            && float.TryParse(boostText, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var boost))
        {
            pointerBoost = boost;
        }
        SurfaceLightPointer.Configure(pointerWeight, pointerSigma, pointerBoost);

        // HTML 载体本地读指针（显式豁免）：声明默认 1（WebView2 吞掉父窗体 MouseMove，C# 单源在页面内恒空）；
        // 令牌为 0 即回滚到「不注入脚本、不生成 --sl-pointer-*」。
        var htmlLocal = SurfaceLightPointer.HtmlLocalReadConfigured;
        if (tokens.TryGetValue("light_pointer_html_local", out var htmlText)
            && int.TryParse(htmlText, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsedHtml))
        {
            htmlLocal = parsedHtml != 0;
        }
        SurfaceLightPointer.ConfigureHtmlLocal(htmlLocal);
        // 唯一发射点：weight 只报存储值（开关关闭时不再改写成 0），开关状态由 enabled 单独承载。
        LogPointerLight();
        // 指针开关已在上面按本次装配读到的 quality 写入（ConfigureEnabled），此处不再第二次读配置
        // （同一次安装只读一次配置存储：第二次读到的必然是同一值，恒为 no-op）。
        // 档位上限表随装配发布（三处宿主读同一份）：程序对象不是可发布声明，
        // 声明级发布只经 SurfaceRuntime.Publish(SurfaceDeclarationSnapshot)（构造器 internal）。
        SurfaceTierCapTable.Publish(SurfaceTierCapTable.FromSettings(program.Settings));
        // 换档/重装配：目录已换，已挂控件必须按新目录重挂（否则切到 show 档仍画旧 quiet 材质）。
        if (enabled) target.RefreshAttached();
        else target.DisableOwnerDraw();
        // 边框模型可见化：遮挡/多描边/非法宽度都在安装期落日志，避免「边被盖掉」静默。
        var border = global is null ? null : BorderSpecProjection.Inspect(global);
        SkinDiagnostics.RecordInstall(
            enabled, profile, carrierId, program.Fingerprint, byKey.Count, global, globalProperty);
        // 装配可见化：unresolvedTokens>0 表示层值仍是 token 名（运行期会解析成透明），
        // 由 assert skin-binding 判红；此处落日志便于在「框架日志」直接看到。
        SurfaceCompatLog.Log("SkinAppearance_Install", new
        {
            enabled,
            profile,
            carrier = carrierId,
            catalog = byKey.Count,
            catalogProperty = byKeyProperty.Count,
            catalogDraw = SkinMaterialCatalog.Count,
            familyProperty = familyProperty.Count,
            familyDraw = familyDraw.Count,
            published = SkinMaterialCatalog.HasPublishedSurfaces,
            global = global?.MaterialId,
            globalProperty = globalProperty?.MaterialId,
            controlFace = controlFace?.MaterialId,
            layers = global?.Layers.Count ?? 0,
            unresolvedTokens = SkinDiagnostics.Current.UnresolvedTokenCount,
            borderStrokes = border?.Spec.Strokes.Count ?? 0,
            borderIssues = border?.Issues.Count ?? 0,
            borderIssueCodes = border is null
                ? string.Empty
                : string.Join(",", border.Issues.Select(issue => issue.Code).Distinct()),
            ambient = ambient.HasScene,
            ambientScene = ambient.HasScene,
            engineEnabled = SurfaceEngineFramePump.Enabled,
            engineQuality = SurfaceEngineFramePump.Quality,
            pageBackground = pageBackground?.ToArgb(),
            ambientGutter = ambient.Gutter,
            ambientRibbon = ambient.RibbonWidth,
            decorUndeclared,
        });
        return enabled;
    }

    /// <summary>
    /// 页底色唯一解析：本档 <c>page_fill</c> 令牌（CSS <c>#RRGGBB</c>/<c>#RRGGBBAA</c>）→ 计划平铺值兜底。
    /// <para>令牌缺声明/非法时才回落计划平铺值，并落一条带原因的日志：<b>缺声明</b>与<b>取错档</b>
    /// 是两种缺陷，不允许在像素上同形。</para>
    /// </summary>
    /// <param name="tokens">本档令牌值表（<see cref="SurfaceResolver.TokensForProfile"/>）。</param>
    /// <param name="planPageColor">计划平铺页色（无档位维，仅兜底）。</param>
    /// <param name="profile">当前外观档（记账用）。</param>
    private static Color? ResolvePageBackground(
        IReadOnlyDictionary<string, string> tokens, uint? planPageColor, string profile)
    {
        var tokenId = TokenRoles.Pairs
            .First(pair => string.Equals(pair.Role, TokenRoles.PageBackground, StringComparison.Ordinal))
            .SurfaceToken;

        if (tokens.TryGetValue(tokenId, out var text) && SurfaceColor.TryParseHex(text, out var argb))
        {
            return Color.FromArgb(argb);
        }

        if (planPageColor is { } flat)
        {
            SurfaceCompatLog.Log("page-color-flat-fallback", new
            {
                profile,
                argb = flat.ToString("X8", System.Globalization.CultureInfo.InvariantCulture),
                reason = string.IsNullOrWhiteSpace(text) ? "token-absent" : "token-invalid",
            });
            return Color.FromArgb(unchecked((int)flat));
        }

        return null;
    }

    /// <summary>
    /// 运行期同步「鼠标光源」用户开关（面板切换后立即生效，不重装材质目录）。
    /// <para>面板侧 <c>Ui_SurfaceParamSave</c> 只落盘、不重装光态也不标脏，故由指针消息侧按节流复核后调用本方法；
    /// 返回值只表示「开关值变了」，重绘标脏由调用方负责。</para>
    /// </summary>
    /// <returns>true = 开关值已变化并已应用（<see cref="SurfaceLightPointer.ConfigureEnabled"/>）。</returns>
    public static bool SyncPointerSwitch()
    {
        var enabled = SurfaceAppearancePorts.RequirePreferences().LoadOverrides().PointerEnabled ?? true;
        if (enabled == SurfaceLightPointer.PointerEnabled) return false;

        SurfaceLightPointer.ConfigureEnabled(enabled);
        LogPointerLight();
        return true;
    }

    /// <summary>
    /// 指针光日志（**唯一发射点**：装配期与运行期开关同步共用）。
    /// <para><c>weight</c> 只报存储值 <see cref="SurfaceLightPointer.PointerWeight"/>（声明令牌单源），
    /// 关闭时不再改写成 0 —— 历史上「weight=0」被读成「权重被配成 0」正是双口径造成的；
    /// 开关状态由 <c>enabled</c> 单独承载，两者正交可判。</para>
    /// </summary>
    private static void LogPointerLight()
        => SurfaceCompatLog.Log("SkinAppearance_PointerLight", new
        {
            enabled = SurfaceLightPointer.PointerEnabled,
            weight = SurfaceLightPointer.PointerWeight,
            sigma = SurfaceLightPointer.PointerSigma,
            specBoost = SurfaceLightPointer.SpecBoost,
            // htmlLocal 是生效值（配置开关 ∧ 用户总开关）：关闭指针光后页面不注入监听，与 enabled 一致可对账。
            htmlLocal = SurfaceLightPointer.HtmlLocalRead,
        });

    /// <summary>全局回退材质（唯一实现：<see cref="SurfaceSlotSelection.SelectGlobal"/>）。</summary>
    private static ResolvedMaterial? SelectGlobal(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> byKey, string slot)
        => SurfaceSlotSelection.SelectGlobal(byKey, slot);

    /// <summary>
    /// 降级明细按「码」聚合：同码 18 条串（载体/槽位不同、判定结论相同）只留一条样例 + 条数。
    /// <para>条数即发生量（theorems:TH-23：折叠不丢发生量）；逐槽位身份由 <c>glassSlotNames</c>
    /// 与 <c>carrierDegraded</c> 承载，不再逐条复述同一结论。</para>
    /// </summary>
    private static string[] SummarizeDegradations(IEnumerable<SurfaceIssue> issues)
        => issues
            .GroupBy(issue => issue.Code.ToString(), StringComparer.Ordinal)
            .Select(group =>
            {
                var sample = FailureEnvelope.CodeDetail(group.First().Code, group.First().Detail);
                return group.Count() == 1 ? sample : sample + " (x" + group.Count() + ")";
            })
            .ToArray();

    /// <summary>卸载外观（清目录 + 清全局材质 + 全量 Detach）。</summary>
    public static void Uninstall()
    {
        var target = SurfaceAppearancePorts.RequireInstallTarget();
        // 清目录（唯一写入口）：draw/property 容器目录、draw/property 族槽、draw/property 全局回退、页面底色一并清空。
        SkinMaterialCatalog.Clear();
        // 页色端口同步清空（卸载后读方回到「未装配」显式分支，禁保留上一档底色）。
        PageColorSource.Clear();
        SurfaceAmbientScene.Reset();
        target.DisableOwnerDraw();
        SkinDiagnostics.RecordUninstall();
        // 组合根同步释放（不触碰目录；目录清理已由上方唯一写入口完成）。
        SurfaceRuntime.Reset();
        // E-21：卸载即清宿主事实，避免测试/重装配串状态。
        SurfaceHostFacts.Reset();
    }
}
