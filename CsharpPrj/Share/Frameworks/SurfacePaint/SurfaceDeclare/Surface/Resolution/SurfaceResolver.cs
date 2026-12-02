#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Card.Contract.Plan;
using Modules.CapabilityResolution;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>一次解析用到的声明派生输入（能力矩阵 / 层规格 / 资源问题）。</summary>
/// <param name="Capabilities">载体 × 通道 × 图元能力矩阵。</param>
/// <param name="LayerSpecs">层名 → 内核层规格（资源 id 已换 src）。</param>
/// <param name="AssetIssuesByLayer">层名 → 资源问题（未声明 asset）。</param>
public sealed record SurfaceResolveContext(
    CapabilityMatrix Capabilities,
    IReadOnlyDictionary<string, LayerSpec> LayerSpecs,
    IReadOnlyDictionary<string, SurfaceIssue> AssetIssuesByLayer);

/// <summary>
/// 面能力解析摘要（可观测字段；纯函数产物）。
/// <para>用途：让「某通道的面为何落到 L2 / 为何按不透明放行」可直接从摘要判定，
/// 不必再从层栈/像素反推（基线可判定性要求）。</para>
/// </summary>
/// <param name="Fill">该通道 fill 图元的能力词（supported / supported-opaque / emulated / unsupported）。</param>
/// <param name="Alpha">alpha 处理结论（preserve / alpha-opaque-only / face-unsupported）。</param>
public readonly record struct SurfaceFaceSummary(string Fill, string Alpha);

/// <summary>
/// 表面解析器（**纯函数**）：程序 + 视图 + 档 + 载体 + token 表 → <see cref="ResolvedSurface"/>。
/// <para>
/// 结构解析（映射）与外观解析（材质/层/能力）分离：结构不随档变，外观只由档 + 载体能力决定；
/// 容器与部件共用 <see cref="ResolveMaterial"/>，故气泡与面板是同一套材质系统。
/// </para>
/// <para>一切缺失/不支持进 Issues 并影响指纹（禁静默回退到某个默认载体）。</para>
/// </summary>
public static class SurfaceResolver
{
    /// <summary>缺省外观档 id（声明面 <c>surface_profile_default</c>）。</summary>
    public const string DefaultProfile = "default";

    /// <summary>控件面槽 id：属性通道唯一允许保留 fill 到 L2 的槽（页面/宿主槽不得走梯度保留）。</summary>
    public const string ControlFaceSlot = "control_face";

    /// <summary>实心面图元：fill。</summary>
    private const string FillPrimitive = "fill";

    /// <summary>实心面图元：gradient。</summary>
    private const string GradientPrimitive = "gradient";

    /// <summary>背景采样图元（真玻璃的唯一声明证据）。</summary>
    private const string BackdropPrimitive = "backdrop";

    /// <summary>
    /// 解析外观档的单个语义槽材质（**与容器同一个 <see cref="ResolveMaterial"/>**，不写第二套）。
    /// <para>用途：属性通道全局回退（<c>row_surface</c>）等「不挂在容器上的槽」只能从档位取，禁止调用方自建解析。</para>
    /// <para>档/槽缺失 ⇒ null（调用方回落既有选择，零回归）。</para>
    /// </summary>
    /// <param name="program">表面程序。</param>
    /// <param name="context">解析上下文（能力矩阵 / 层规格 / 资源问题）。</param>
    /// <param name="profileId">外观档（空 ⇒ <see cref="DefaultProfile"/>；未知 ⇒ 回落默认档）。</param>
    /// <param name="carrierId">载体 id。</param>
    /// <param name="slot">语义槽名（<c>panel_surface</c> / <c>row_surface</c> …）。</param>
    /// <param name="channel">写面通道（空 ⇒ <see cref="CapabilityMatrix.DefaultChannel"/>）。</param>
    public static ResolvedMaterial? ResolveProfileSlot(
        SurfaceProgramDeclaration program,
        SurfaceResolveContext context,
        string? profileId,
        string carrierId,
        string slot,
        string? channel = null,
        IReadOnlyDictionary<string, UiSurfaceDecision>? decisions = null,
        Func<string, UiMaterialChoice?>? materialChooser = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(slot)) return null;

        var profileName = string.IsNullOrWhiteSpace(profileId) ? DefaultProfile : profileId!;
        var profile = program.EffectiveProfile(profileName) ?? program.EffectiveProfile(DefaultProfile);

        // C3：Card 计划按槽给出「材质 + 兜底」时优先使用；未给（无决策源/档不同名）才读机制层档位映射。
        var choice = materialChooser?.Invoke(slot);
        var materialId = choice?.Material;
        if (string.IsNullOrWhiteSpace(materialId))
        {
            if (profile is null || !profile.Materials.TryGetValue(slot, out var declared)) return null;
            materialId = declared;
        }

        var material = ResolveMaterial(
            program,
            carrierId ?? string.Empty,
            slot,
            materialId!,
            context.Capabilities,
            context.LayerSpecs,
            TokensForProfile(program, profileName),
            string.IsNullOrWhiteSpace(channel) ? CapabilityMatrix.DefaultChannel : channel!,
            context.AssetIssuesByLayer,
            decisions,
            choice?.Fallback);
        return material.Layers.Count > 0 ? material : null;
    }

    /// <summary>解析一次视图 × 档 × 载体。</summary>
    /// <param name="program">表面程序（未装配 ⇒ 返回空容器 + program-unavailable）。</param>
    /// <param name="view">视图键。</param>
    /// <param name="carrierId">载体 id（html/winforms/text…）。</param>
    /// <param name="profileId">外观档（空 ⇒ <see cref="DefaultProfile"/>）。</param>
    /// <param name="tokens">token 值表（来自 <see cref="UiDeclaration"/> 解析结果；键名 → 值）。</param>
    /// <param name="overrides">显式覆盖（最高优先级；并入指纹）。</param>
    /// <summary>
    /// 兼容重载（六参数，channel=draw）：保护已烘焙调用方的二进制绑定（禁以可选参数替代重载）。
    /// </summary>
    /// <param name="program">表面程序。</param>
    /// <param name="view">视图键。</param>
    /// <param name="carrierId">载体 id。</param>
    /// <param name="profileId">外观档（空 ⇒ 默认档）。</param>
    /// <param name="tokens">token 值表。</param>
    /// <param name="overrides">显式覆盖。</param>
    public static ResolvedSurface Resolve(
        SurfaceProgramDeclaration program,
        string view,
        string carrierId,
        string? profileId,
        IReadOnlyDictionary<string, string>? tokens,
        IReadOnlyDictionary<string, string>? overrides)
        => Resolve(program, view, carrierId, profileId, tokens, overrides, channel: null);

    /// <summary>解析一次视图 × 档 × 载体 × 通道。</summary>
    /// <param name="program">表面程序（未装配 ⇒ 返回空容器 + program-unavailable）。</param>
    /// <param name="view">视图键。</param>
    /// <param name="carrierId">载体 id（html/winforms/text…）。</param>
    /// <param name="profileId">外观档（空 ⇒ <see cref="DefaultProfile"/>）。</param>
    /// <param name="tokens">token 值表（键名 → 值）。</param>
    /// <param name="overrides">显式覆盖（最高优先级；并入指纹）。</param>
    /// <param name="channel">写面通道（空 ⇒ <see cref="CapabilityMatrix.DefaultChannel"/>）。</param>
    public static ResolvedSurface Resolve(
        SurfaceProgramDeclaration program,
        string view,
        string carrierId,
        string? profileId = null,
        IReadOnlyDictionary<string, string>? tokens = null,
        IReadOnlyDictionary<string, string>? overrides = null,
        string? channel = null,
        IReadOnlyDictionary<string, UiSurfaceDecision>? decisions = null)
        => Resolve(program, Prepare(program), view, carrierId, profileId, tokens, overrides, channel, decisions);

    /// <summary>解析一次视图 × 档 × 载体 × 通道（复用已构建的解析上下文；每视图只建一次矩阵/层规格）。</summary>
    /// <param name="program">表面程序（未装配 ⇒ 返回空容器 + program-unavailable）。</param>
    /// <param name="context">解析上下文（能力矩阵 / 层规格 / 资源问题）。</param>
    /// <param name="view">视图键。</param>
    /// <param name="carrierId">载体 id（html/winforms/text…）。</param>
    /// <param name="profileId">外观档（空 ⇒ <see cref="DefaultProfile"/>）。</param>
    /// <param name="tokens">token 值表（键名 → 值）。</param>
    /// <param name="overrides">显式覆盖（最高优先级；并入指纹）。</param>
    /// <param name="channel">写面通道（空 ⇒ <see cref="CapabilityMatrix.DefaultChannel"/>）。</param>
    public static ResolvedSurface Resolve(
        SurfaceProgramDeclaration program,
        SurfaceResolveContext context,
        string view,
        string carrierId,
        string? profileId = null,
        IReadOnlyDictionary<string, string>? tokens = null,
        IReadOnlyDictionary<string, string>? overrides = null,
        string? channel = null,
        IReadOnlyDictionary<string, UiSurfaceDecision>? decisions = null,
        Func<string, UiMaterialChoice?>? materialChooser = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(context);
        var carrier = carrierId ?? string.Empty;
        var profileName = string.IsNullOrWhiteSpace(profileId) ? DefaultProfile : profileId!;
        // 档位令牌表（program.tokens）先铺底，调用方显式 token 覆盖，最后用户覆盖（最高优先级）。
        var values = new Dictionary<string, string>(TokensForProfile(program, profileName), StringComparer.Ordinal);
        if (tokens is not null)
        {
            foreach (var pair in tokens) values[pair.Key] = pair.Value;
        }

        if (overrides is not null)
        {
            foreach (var pair in overrides) values[pair.Key] = pair.Value;
            SurfaceTokenAlphaOverrides.Apply(values, overrides);
        }

        var issues = new List<SurfaceIssue>();
        var resolvedChannel = string.IsNullOrWhiteSpace(channel) ? CapabilityMatrix.DefaultChannel : channel!;
        var fingerprintChannel = string.Equals(resolvedChannel, CapabilityMatrix.DefaultChannel, StringComparison.Ordinal)
            ? null
            : resolvedChannel;

        if (!program.IsDeclared)
        {
            issues.Add(new SurfaceIssue("program-unavailable", "surface.generated.json 未装配"));
            return new ResolvedSurface(view ?? string.Empty, profileName, carrier, Fingerprint(program, view, profileName, carrier, overrides, fingerprintChannel), Array.Empty<ResolvedContainer>(), issues);
        }

        var profile = program.EffectiveProfile(profileName);
        if (profile is null)
        {
            issues.Add(new SurfaceIssue("profile-unknown", profileName));
            profile = program.EffectiveProfile(DefaultProfile);
        }

        if (!program.Carriers.ContainsKey(carrier)) issues.Add(new SurfaceIssue(ResolutionIssueCodes.CarrierUndeclared, carrier));

        var capabilities = context.Capabilities;
        var layerSpecs = context.LayerSpecs;
        var assetIssuesByLayer = context.AssetIssuesByLayer;

        var containers = new List<ResolvedContainer>();
        if (!program.Views.TryGetValue(view ?? string.Empty, out var keys))
        {
            issues.Add(new SurfaceIssue("view-undeclared", view ?? string.Empty));
            return new ResolvedSurface(view ?? string.Empty, profileName, carrier, Fingerprint(program, view, profileName, carrier, overrides, fingerprintChannel), containers, issues);
        }

        foreach (var key in keys)
        {
            var container = program.Container(view!, key);
            if (container is null)
            {
                issues.Add(new SurfaceIssue("container-undeclared", view + ":" + key));
                continue;
            }

            containers.Add(ResolveContainer(program, container, profile, carrier, values, capabilities, layerSpecs, assetIssuesByLayer, resolvedChannel, decisions, materialChooser));
        }

        return new ResolvedSurface(view!, profileName, carrier, Fingerprint(program, view, profileName, carrier, overrides, fingerprintChannel), containers, issues);
    }

    /// <summary>解析指纹（program + 视图 + 档 + 载体 + 覆盖 + 非默认通道；确定性）。</summary>
    private static string Fingerprint(
        SurfaceProgramDeclaration program, string? view, string profile, string carrier,
        IReadOnlyDictionary<string, string>? overrides, string? channel = null)
    {
        var builder = new StringBuilder();
        builder.Append(program.Fingerprint).Append('|').Append(view ?? string.Empty).Append('|')
            .Append(profile).Append('|').Append(carrier);
        if (channel is not null) builder.Append('|').Append(channel);
        if (overrides is { Count: > 0 })
        {
            foreach (var pair in overrides.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                builder.Append('|').Append(pair.Key).Append('=').Append(pair.Value);
            }
        }

        return Signature.Sha256(builder.ToString());
    }

    /// <summary>
    /// 取某外观档的令牌值表（token → 值）：档位 = <c>Profile.values.ui_skin</c>，缺该档位回 <c>default</c>。
    /// <para>这是「两档同键两值」的唯一解析入口：载体只传档，不写颜色分支。</para>
    /// </summary>
    /// <param name="program">表面程序。</param>
    /// <param name="profileId">外观档（空 ⇒ 声明 active_profile）。</param>
    public static IReadOnlyDictionary<string, string> TokensForProfile(
        SurfaceProgramDeclaration program,
        string? profileId)
    {
        ArgumentNullException.ThrowIfNull(program);
        return TokensForSkin(program, SkinForProfile(program, profileId));
    }

    /// <summary>
    /// 取某皮肤档的令牌值表（token → 值）：<paramref name="skin"/> = 令牌档位键，缺该档位回 <c>default</c>。
    /// <para>这是「档位 → 值」的唯一实现；<see cref="TokensForProfile"/> 只做 profile→skin 的桥接。</para>
    /// </summary>
    /// <param name="program">表面程序。</param>
    /// <param name="skin">皮肤档（空 ⇒ 只取 default）。</param>
    public static IReadOnlyDictionary<string, string> TokensForSkin(
        SurfaceProgramDeclaration program,
        string? skin)
    {
        ArgumentNullException.ThrowIfNull(program);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (program.Tokens.Count == 0) return map;

        var tier = string.IsNullOrWhiteSpace(skin) ? null : skin;

        foreach (var pair in program.Tokens)
        {
            // 档位键存在但值为空 = 该档显式关闭此令牌（例如深档关闭页面装饰层，保持像素等价）。
            if (tier is not null && pair.Value.TryGetValue(tier, out var exact))
            {
                if (exact.Length > 0) map[pair.Key] = exact;
                continue;
            }

            if (pair.Value.TryGetValue("default", out var fallback) && fallback.Length > 0)
            {
                map[pair.Key] = fallback;
            }
        }

        return map;
    }

    /// <summary>
    /// 取某外观档的皮肤档位（<c>Profile.values.ui_skin</c>）：档未声明/无值 ⇒ 空字符串。
    /// <para>**唯一取值入口**：令牌两档解析与 CSS 投影都从这里取，禁止各读一次 <c>ui_skin</c>。</para>
    /// </summary>
    /// <param name="program">表面程序。</param>
    /// <param name="profileId">外观档（空 ⇒ 声明 active_profile）。</param>
    public static string SkinForProfile(SurfaceProgramDeclaration program, string? profileId)
    {
        ArgumentNullException.ThrowIfNull(program);
        var name = string.IsNullOrWhiteSpace(profileId) ? program.ActiveProfile : profileId!;
        return program.EffectiveProfile(name)?.Values.TryGetValue("ui_skin", out var skin) == true
            ? skin
            : string.Empty;
    }

    /// <summary>构建解析上下文（纯函数；同一 program 的多次解析可只建一次，避免重复构建能力矩阵/层规格）。</summary>
    /// <param name="program">表面程序。</param>
    public static SurfaceResolveContext Prepare(SurfaceProgramDeclaration program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var capabilities = CapabilityMatrix.FromStrings(
            program.Carriers.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyDictionary<string, string>)pair.Value.Caps,
                StringComparer.Ordinal));

        var layerSpecs = new Dictionary<string, LayerSpec>(program.Layers.Count, StringComparer.Ordinal);
        var assetIssuesByLayer = new Dictionary<string, SurfaceIssue>(StringComparer.Ordinal);
        foreach (var pair in program.Layers)
        {
            var parameters = new Dictionary<string, string>(pair.Value.Params.Count, StringComparer.Ordinal);
            foreach (var parameter in pair.Value.Params)
            {
                // 资源 id → 载体无关相对路径（**单一转换点**）：未声明 ⇒ 保留 id 并可见化（按材质归集）。
                if (!string.Equals(parameter.Key, "asset", StringComparison.Ordinal))
                {
                    parameters[parameter.Key] = parameter.Value;
                    continue;
                }

                if (!program.Assets.TryGetValue(parameter.Value, out var asset))
                {
                    assetIssuesByLayer[pair.Key] = new SurfaceIssue("asset-unknown", parameter.Value);
                    parameters[parameter.Key] = parameter.Value;
                    continue;
                }

                parameters[parameter.Key] = asset.Src;
                if (!pair.Value.Params.ContainsKey("slice") && asset.Slice.Length > 0) parameters["slice"] = asset.Slice;
                if (!pair.Value.Params.ContainsKey("repeat") && asset.Repeat.Length > 0) parameters["repeat"] = asset.Repeat;
                if (!pair.Value.Params.ContainsKey("anchor") && asset.Anchor.Length > 0) parameters["anchor"] = asset.Anchor;
            }

            layerSpecs[pair.Key] = new LayerSpec(pair.Value.Name, pair.Value.Primitive, pair.Value.Z, parameters);
        }

        return new SurfaceResolveContext(capabilities, layerSpecs, assetIssuesByLayer);
    }

    private static ResolvedContainer ResolveContainer(
        SurfaceProgramDeclaration program,
        SurfaceContainerSpec container,
        SurfaceProfileSpec? profile,
        string carrierId,
        IReadOnlyDictionary<string, string> tokens,
        CapabilityMatrix capabilities,
        IReadOnlyDictionary<string, LayerSpec> layerSpecs,
        IReadOnlyDictionary<string, SurfaceIssue> assetIssuesByLayer,
        string channel,
        IReadOnlyDictionary<string, UiSurfaceDecision>? decisions,
        Func<string, UiMaterialChoice?>? materialChooser = null)
    {
        var issues = new List<SurfaceIssue>();

        IReadOnlyDictionary<string, string> structure = new Dictionary<string, string>(StringComparer.Ordinal);
        if (program.Mappings.TryGetValue(container.Mapping, out var mapping))
        {
            var props = mapping.Carrier(carrierId);
            if (props is null) issues.Add(new SurfaceIssue("mapping-missing", container.Mapping + "@" + carrierId));
            else structure = props;
        }
        else
        {
            issues.Add(new SurfaceIssue("mapping-undeclared", container.Mapping));
        }

        // 槽来源：容器角色派生槽 → 容器显式 appearance 覆盖（容器级优先于档）。
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        if (profile is not null)
        {
            foreach (var slot in DerivedSlots(container))
            {
                if (profile.Materials.TryGetValue(slot, out var material)) slots[slot] = material;
            }
        }

        foreach (var pair in container.Appearance) slots[pair.Key] = pair.Value;

        var materials = new Dictionary<string, ResolvedMaterial>(StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            // 容器显式 appearance 是更强的声明，保持原值；派生槽允许 Card 计划给材质/兜底。
            var choice = container.Appearance.ContainsKey(slot.Key) ? null : materialChooser?.Invoke(slot.Key);
            materials[slot.Key] = ResolveMaterial(
                program, carrierId, slot.Key, choice?.Material ?? slot.Value, capabilities, layerSpecs, tokens, channel,
                assetIssuesByLayer, decisions, choice?.Fallback);
        }

        return new ResolvedContainer(
            container.Id,
            container.Key,
            container.Role,
            container.Slot,
            container.Write,
            container.Parent.Length == 0 ? null : container.Parent,
            structure,
            materials,
            issues);
    }

    /// <summary>
    /// 容器角色 → 外观槽（与声明面 Profile.materials 的语义槽同名）。
    /// <para>为什么 <c>content</c> 派 <c>region_surface</c> 而不是 <c>panel_surface</c>：内容容器是**区域**，
    /// 不是卡面。卡面语义（玻璃体积 + 6px 谱环 + 1px 边 + 投影 + backdrop 模糊）只属于卡这一层；
    /// 区域再来一张完整卡 ⇒ 每层嵌套各套一张卡（层叠声明的 <c>region_surface → panel_region_ref</c>
    /// 反倒永不被派生，成了死槽）。嵌套 n 层时 backdrop 层数应恒为 1（只有卡面那层），本映射是它的声明侧保证。</para>
    /// </summary>
    private static IEnumerable<string> DerivedSlots(SurfaceContainerSpec container)
    {
        // 单源（M2 尾片）：容器槽 → 材质槽来自声明（生成表 ContainerSlots）；本方法不再持第二张表。
        var key = container.IsStream ? ContainerSlotStreamKey : (container.Slot ?? string.Empty);
        return SurfaceSlotsGenerated.ContainerSlots.TryGetValue(key, out var slot) && !string.IsNullOrWhiteSpace(slot)
            ? new[] { slot }
            : Array.Empty<string>();
    }

    /// <summary>流式容器的派生槽键（与声明 <c>@containerSlot slot=@stream</c> 同源）。</summary>
    private const string ContainerSlotStreamKey = "@stream";

    /// <summary>
    /// 解析一个槽的材质：**委托通用内核**（层 × 能力 × 通道 × 值域 × fallback）。
    /// <para>本方法只做「声明 → 内核输入」适配与 issue 归集，不再自带层解析逻辑（单实现）。</para>
    /// <para>
    /// <b>issue 归属契约（单层登记，禁向上复制）</b>：一条事实只在**拥有它的那一层**登记一次。
    /// <list type="bullet">
    /// <item>材质级 = 本方法返回的 <see cref="ResolvedMaterial.Issues"/>：图元不支持/模拟、资源缺失、装饰未知、材质未知；</item>
    /// <item>容器级 = <see cref="ResolveContainer"/> 自有的 <c>issues</c>：<c>mapping-missing</c> / <c>mapping-undeclared</c>；</item>
    /// <item>视图级 = <see cref="Resolve"/> 自有的 <c>issues</c>：<c>view-undeclared</c> / <c>profile-unknown</c> / <c>carrier-undeclared</c> / <c>program-unavailable</c>。</item>
    /// </list>
    /// 理由：<see cref="SurfacePlanBuilder"/> 的定位前缀按层级拼装（<c>view[:container[:slot]]:detail</c>），
    /// 若解析期把材质级问题复制进容器级，同一事实会以「少一段 slot」的平行前缀再登记一次，
    /// 去重键必然合不掉（历史缺陷：<c>PlanEmulated</c> 106 = 53×2）。
    /// 聚合只允许发生在**读取侧**（如 WinForms 描述符的诊断日志），不允许发生在解析期。
    /// </para>
    /// </summary>
    private static ResolvedMaterial ResolveMaterial(
        SurfaceProgramDeclaration program,
        string carrierId,
        string slot,
        string materialId,
        CapabilityMatrix capabilities,
        IReadOnlyDictionary<string, LayerSpec> layerSpecs,
        IReadOnlyDictionary<string, string> tokens,
        string channel,
        IReadOnlyDictionary<string, SurfaceIssue> assetIssuesByLayer,
        IReadOnlyDictionary<string, UiSurfaceDecision>? decisions = null,
        string? fallbackOverride = null)
    {
        if (materialId.Length == 0)
        {
            return new ResolvedMaterial(slot, string.Empty, null, Array.Empty<ResolvedLayer>(), Array.Empty<SurfaceIssue>());
        }

        if (!program.Materials.TryGetValue(materialId, out var material))
        {
            // 槽位已由材质级定位前缀承载（view:container:slot:materialId）⇒ Detail 只写材质 id，禁止再拼 slot。
            var missing = new SurfaceIssue("material-unknown", materialId);
            return new ResolvedMaterial(slot, materialId, null, Array.Empty<ResolvedLayer>(), new[] { missing });
        }

        // C3：Card 计划给出的兜底优先（同一槽同一档只有一个兜底结论）；未给才读材质声明。
        var fallbackName = string.IsNullOrWhiteSpace(fallbackOverride) ? material.Fallback : fallbackOverride!;
        IReadOnlyDictionary<string, string>? fallbackRefs = null;
        if (!string.IsNullOrWhiteSpace(fallbackName)
            && program.Materials.TryGetValue(fallbackName, out var fallbackMaterial))
        {
            fallbackRefs = fallbackMaterial.Layers;
        }

        // 面能力协商（只喂事实）：实心面图元是否可用 / 能否承载 alpha、该通道能否承载 backdrop、材质是否声明 backdrop。
        // 等级与 alpha 处理一律由 Modules 的透明策略裁决；本层不再按通道名写 Opaque，也不再强制 L2。
        var faceAvailable = false;
        var faceAcceptsAlpha = true;
        var declaresBackdrop = false;
        foreach (var layerName in ReferencedLayers(material, fallbackRefs))
        {
            if (!layerSpecs.TryGetValue(layerName, out var layerSpec)) continue;
            if (string.Equals(layerSpec.Primitive, BackdropPrimitive, StringComparison.Ordinal))
            {
                declaresBackdrop = true;
                continue;
            }

            if (!IsSolidFacePrimitive(layerSpec.Primitive)) continue;
            var spec = capabilities.SpecOf(carrierId, channel, layerSpec.Primitive);
            if (!spec.Supported) continue;
            faceAvailable = true;
            if (!spec.Accepts(CapabilityStates.DomainAlpha)) faceAcceptsAlpha = false;
        }

        // alpha 的**唯一裁决点** = Card 写出口决策（`UiSurfacePolicy.Decide`，判据 = 出口×合成能力）。
        // 本层只承载：取到决策就用它的 alpha/原因码；取不到（探针/测试宿主或决策源未覆盖该槽）
        // 才走已登记降级口径（面能力），且决策源存在而槽缺失必须记账（禁静默第二套规则）。
        UiAlphaHandling alphaKind;
        string alphaReason;
        if (decisions is not null && decisions.TryGetValue(slot, out var slotDecision))
        {
            alphaKind = slotDecision.Alpha;
            alphaReason = slotDecision.Reason;
        }
        else
        {
            // 已登记降级口径：无决策源（探针/测试宿主）或该槽未进决策表（派生材质键）时按面能力落笔。
            alphaKind = UiAlphaRules.Decide(faceAvailable, faceAcceptsAlpha);
            alphaReason = UiAlphaRules.ReasonOpaqueOnly;
        }

        // 完整层栈（Full）的语义是「任一层降级 ⇒ 整栈换 fallback 实色」；
        // 只有**原生精确**承载 backdrop 的通道才允许这套语义。emulated / supported-opaque 通道是近似通道，
        // 若按 Supported 放行，property 通道（backdrop=emulated、shadow/specular=unsupported）会整栈退回
        // flat 材质，把玻璃 fill/edge 一起换成 #a7b6c7 纯色块（R6 实测）。
        var backdropSpec = capabilities.SpecOf(carrierId, channel, BackdropPrimitive);
        // 「本通道原生精确承载背板」的唯一谓词：能力协商与像素身份共用同一结果，禁止两处各写一遍内联表达式。
        var provesBackdrop = backdropSpec.State == CapabilityState.Supported;
        var plan = SurfaceFaceFallbackPolicy.Negotiate(
            AlphaEntryOf(alphaKind),
            alphaReason,
            carrierCanBackdrop: provesBackdrop,
            declaresBackdrop);

        // 令牌换值（两条通道共用同一映射：未命中 ⇒ 原样）。
        Func<string, string> resolveToken = value =>
            tokens.TryGetValue(value, out var resolved) ? resolved : value;
        var domainClassifier = SurfaceFaceFallbackPolicy.Classifier(SurfaceColorDomain.Classify, plan);
        var resolution = plan.Strategy == SurfaceFaceStrategy.Graded
            ? LayeredResolver.ResolveGraded(
                layerSpecs,
                material.Layers,
                capabilities,
                carrierId,
                resolveToken,
                fallbackName,
                fallbackRefs,
                channel,
                domainClassifier)
            : LayeredResolver.Resolve(
                layerSpecs,
                material.Layers,
                capabilities,
                carrierId,
                resolveToken,
                fallbackName,
                fallbackRefs,
                channel,
                domainClassifier);

        var issues = new List<SurfaceIssue>(resolution.Issues.Count + 1);
        // 同因多报去重：载体未声明已在表面级报过一次，此处不逐层重复（内核保持「每层可见」，去重归口调用方）。
        var carrierDeclared = capabilities.HasCarrier(carrierId);
        foreach (var issue in resolution.Issues)
        {
            if (!carrierDeclared && string.Equals(issue.Code, ResolutionIssueCodes.CarrierUndeclared, StringComparison.Ordinal))
            {
                continue;
            }

            issues.Add(new SurfaceIssue(issue.Code, issue.Detail));
        }

        foreach (var layerName in ReferencedLayers(material, fallbackRefs))
        {
            if (assetIssuesByLayer.TryGetValue(layerName, out var assetIssue))
            {
                issues.Add(new SurfaceIssue(assetIssue.Code, material.Name + ":" + layerName + ":" + assetIssue.Detail));
            }
        }

        // 装饰能力：取**实际生效材质**的显式声明（回退时按回退材质算，避免声明与层栈错位）。
        var decorSource = material;
        if (!string.IsNullOrEmpty(resolution.FallbackUsed)
            && program.Materials.TryGetValue(resolution.FallbackUsed, out var effectiveMaterial))
        {
            decorSource = effectiveMaterial;
        }

        var decoration = SurfaceDecorPlan.Parse(decorSource.Decor, out var unknownDecor);
        // 是否声明过由产物保真（decor="" 也算声明）；不能再按「非空」推断，否则静默缺声明永远合法。
        var decorDeclared = decorSource.DecorDeclared;
        foreach (var token in unknownDecor)
        {
            issues.Add(new SurfaceIssue("decor-unknown", decorSource.Name + ":" + token));
        }

        var effectiveLayers = new List<Modules.CapabilityResolution.ResolvedLayer>(resolution.Layers.Count);
        var layers = new List<ResolvedLayer>(resolution.Layers.Count);
        // 生效层栈来自哪张引用表（direct 或 fallback）：体积列必须与生效层栈同源，不能反读主材质。
        var effectiveRefs = resolution.FallbackUsed is null ? material.Layers : fallbackRefs ?? material.Layers;
        foreach (var layer in resolution.Layers)
        {
            // 全透明层（#RRGGBB00）在解析期剔除，不进入渲染栈：它本来就不可见，
            // 但 GDI+ 抗锯齿仍会在圆角边缘留下 1 通道级的合成残差。剔除后
            // 「某档把 token 置为全透明」= 该档像素与没有此层时逐像素一致（深档等价判据）。
            if (IsInvisible(layer)) continue;
            effectiveLayers.Add(layer);
            layers.Add(new ResolvedLayer(layer.Role, layer.Primitive, layer.Z, layer.Params)
            {
                // 体积列：声明缺列 ⇒ null（Unknown），显式 "0" ⇒ 0。两者不互相冒充（禁「缺省即 0」压平）。
                Depth = VolumeColumnOf(program, effectiveRefs, layer.Role, "depth", l => l.Depth, material.Name, issues),
                Thickness = VolumeColumnOf(program, effectiveRefs, layer.Role, "thickness", l => l.Thickness, material.Name, issues),
            });
        }

        // 等级裁决（单一入口）：实际层栈 + 降级事实 → 等级 + alpha 处理 + 原因码。
        var decision = SurfaceFaceFallbackPolicy.Decide(new SurfaceFaceFacts(
            plan,
            SurfaceFallbackStepPolicy.HasSolidFace(effectiveLayers),
            resolution.Degraded,
            resolution.FallbackUsed));
        // alpha 被预合成（裁决为 PrecompositeOpaque，如控件不能兑现透明背景）与「本面是否声明 backdrop」无关：
        // 不记这一条，属性通道的平涂就没有任何结构事实可读（诊断 07 A3：静默压平）。
        // 真实材质回退（flat / 父面合成）同样必须可归因，不能被 alpha 记账条件吞掉。
        // 降级事实单一口径：档位（FallbackStep）是唯一口径，原因码只在非 L0 时派生。
        // 预合成不透明（L2）与真实材质回退（L3）都由档位表达，不再用三条件析取各判一次。
        var alphaOpaqueOnly = decision.Alpha == SurfaceAlphaHandling.PrecompositeOpaque;
        if (decision.Step != SurfaceFallbackStep.L0Full && decision.Reason.Length > 0)
        {
            issues.Add(new SurfaceIssue("face-degraded", material.Name + ":" + decision.Reason));
        }

        // 像素承载方式（身份 × alpha 的**唯一绑定**）：
        //   预合成不透明（属性通道）⇒ FlatOnly；回退到无 backdrop 声明的材质（如 flat）⇒ FlatOnly；
        //   其余按「本通道是否原生精确承载 backdrop」落 ProvedGlass / EmulatedGlass。
        // 这样「声称玻璃但像素是 flat_fill」在解析期就被收敛掉，下游拿不到非法组合。
        var effectiveDeclaresBackdrop = DeclaresBackdropLayer(effectiveRefs, layerSpecs);
        var glassIdentity = SurfaceGlassIdentityRules.ForPixels(
            effectiveDeclaresBackdrop,
            provedPixels: provesBackdrop,
            precompositeOpaque: alphaOpaqueOnly);

        return new ResolvedMaterial(slot, materialId, resolution.FallbackUsed, layers, issues)
            with
            {
                GlassIdentity = glassIdentity,
                FallbackStep = decision.Step,
                // 声明面原样带出（不是 FallbackUsed）：玻璃回退形态只认材质/计划写了什么。
                Fallback = fallbackName,
                Decoration = decoration,
                DecorDeclared = decorDeclared,
                // 相交行为与装饰同源（生效材质）：未声明 ⇒ null，显式 stack ⇒ Stack，禁把缺省写回。
                Overlap = OverlapOf(decorSource.Overlap, decorSource.Name, issues),
                // 板介质节点与装饰同源（生效材质）：声明键缺省 ⇒ 空串（显式缺失，不猜节点）。
                VoxelNode = VoxelNodeOf(program, resolution.FallbackUsed ?? materialId),
            };
    }

    /// <summary>实心面图元（材质能否承载 alpha 的判据面；与 <see cref="SurfaceFallbackStepPolicy.HasSolidFace"/> 同口径）。</summary>
    private static bool IsSolidFacePrimitive(string primitive)
        => string.Equals(primitive, FillPrimitive, StringComparison.Ordinal)
           || string.Equals(primitive, GradientPrimitive, StringComparison.Ordinal);

    /// <summary>层不可见 = 主色 alpha 为 00（只识别 <c>#RRGGBBAA</c> 的完全透明，其余原样保留）。</summary>
    private static bool IsInvisible(Modules.CapabilityResolution.ResolvedLayer layer)
        => layer.Params.TryGetValue("value", out var value)
           && value.Length == 9
           && value[0] == '#'
           && string.Equals(value.Substring(7, 2), "00", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> ReferencedLayers(
        SurfaceMaterialSpec material,
        IReadOnlyDictionary<string, string>? fallbackRefs)
    {
        foreach (var layerRef in material.Layers.Values) yield return layerRef;
        if (fallbackRefs is null) yield break;
        foreach (var layerRef in fallbackRefs.Values) yield return layerRef;
    }

    /// <summary>某引用表里是否含 backdrop 层（生效层栈的身份判据；回退到 <c>flat</c> 时为 false）。</summary>
    /// <param name="refs">层引用表（角色 → 层名）。</param>
    /// <param name="layerSpecs">层规格表。</param>
    private static bool DeclaresBackdropLayer(
        IReadOnlyDictionary<string, string>? refs,
        IReadOnlyDictionary<string, LayerSpec> layerSpecs)
    {
        if (refs is null) return false;
        foreach (var layerName in refs.Values)
        {
            if (layerSpecs.TryGetValue(layerName, out var spec)
                && string.Equals(spec.Primitive, BackdropPrimitive, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 层体积列的唯一读取点（角色 → 生效引用表的层名 → 声明列原文 → 可空浮点）。
    /// <para>缺列 = <c>null</c>（Unknown），显式 <c>"0"</c> = <c>0</c>（NotApplicable）——两者是两个事实；
    /// 非法值产材质级 <c>&lt;column&gt;-invalid</c> 并同样返回 <c>null</c>（不静默取 0）。</para>
    /// <para>单位 = 声明深度单位（<c>appearance.ushar</c> 的中性体积坐标系），不是 DIP：本层不做任何 cm/DIP 桥换算。</para>
    /// </summary>
    /// <param name="program">表面程序（声明列来源）。</param>
    /// <param name="refs">生效层引用表（角色 → 层名；direct 或 fallback）。</param>
    /// <param name="role">层角色。</param>
    /// <param name="column">列名（<c>depth</c> / <c>thickness</c>；仅用于问题码定位）。</param>
    /// <param name="read">列取值器。</param>
    /// <param name="materialName">材质名（问题定位前缀）。</param>
    /// <param name="issues">材质级问题登记。</param>
    private static float? VolumeColumnOf(
        SurfaceProgramDeclaration program,
        IReadOnlyDictionary<string, string> refs,
        string role,
        string column,
        Func<SurfaceLayerSpec, string> read,
        string materialName,
        List<SurfaceIssue> issues)
    {
        if (!refs.TryGetValue(role, out var layerName)) return null;
        if (!program.Layers.TryGetValue(layerName, out var layer)) return null;

        var raw = read(layer);
        if (raw.Length == 0) return null;
        if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && float.IsFinite(value))
        {
            return value;
        }

        issues.Add(new SurfaceIssue(column + "-invalid", materialName + ":" + layerName + "=" + raw));
        return null;
    }

    /// <summary>
    /// 相交行为列的唯一解析点（<c>stack</c> / <c>penetrate</c>）。
    /// <para>缺列 ⇒ <c>null</c>（Unknown，下游自选缺省）；未知词 ⇒ <c>overlap-unknown</c> 记账并同样返回 <c>null</c>，
    /// 禁静默落成 <see cref="SurfaceOverlap.Stack"/>（那会把「没声明」伪装成「声明过层叠」）。</para>
    /// </summary>
    /// <param name="raw">列原文。</param>
    /// <param name="materialName">材质名（问题定位）。</param>
    /// <param name="issues">材质级问题登记。</param>
    private static SurfaceOverlap? OverlapOf(string raw, string materialName, List<SurfaceIssue> issues)
    {
        if (raw.Length == 0) return null;
        if (string.Equals(raw, "stack", StringComparison.Ordinal)) return SurfaceOverlap.Stack;
        if (string.Equals(raw, "penetrate", StringComparison.Ordinal)) return SurfaceOverlap.Penetrate;

        issues.Add(new SurfaceIssue("overlap-unknown", materialName + ":" + raw));
        return null;
    }

    /// <summary>板介质节点列的唯一读取点（<c>material_&lt;id&gt;_voxel_node</c>；缺键 ⇒ 空串，不猜节点）。</summary>
    /// <param name="program">声明程序。</param>
    /// <param name="materialId">生效材质 id（回退时为回退材质）。</param>
    private static string VoxelNodeOf(SurfaceProgramDeclaration program, string materialId)
        => program.Settings.TryGetValue("material_" + materialId + "_voxel_node", out var node)
            ? node.Trim()
            : string.Empty;

    /// <summary>
    /// 通道级面能力摘要（**纯函数**）：只读能力矩阵，不改任何解析结果。
    /// <para>与 <see cref="ResolveMaterial"/> 的面协商同一判据（fill/gradient 是否可用、是否全部接受 alpha），
    /// 因此摘要里的原因码与逐材质裁决一致（如属性通道 fill=supported 但裁决为预合成 ⇒ <c>alpha-opaque-only</c>）。</para>
    /// </summary>
    /// <param name="context">解析上下文。</param>
    /// <param name="carrierId">载体 id。</param>
    /// <param name="channel">通道（空 ⇒ <see cref="CapabilityMatrix.DefaultChannel"/>）。</param>
    public static SurfaceFaceSummary SummarizeFace(
        SurfaceResolveContext context,
        string carrierId,
        string? channel = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var carrier = carrierId ?? string.Empty;
        var resolvedChannel = string.IsNullOrWhiteSpace(channel) ? CapabilityMatrix.DefaultChannel : channel!;
        var fill = context.Capabilities.SpecOf(carrier, resolvedChannel, FillPrimitive);
        var gradient = context.Capabilities.SpecOf(carrier, resolvedChannel, GradientPrimitive);
        var faceAvailable = fill.Supported || gradient.Supported;
        var faceAcceptsAlpha = (!fill.Supported || fill.Accepts(CapabilityStates.DomainAlpha))
                               && (!gradient.Supported || gradient.Accepts(CapabilityStates.DomainAlpha));
        var alphaKind = UiAlphaRules.Decide(faceAvailable, faceAcceptsAlpha);
        var alpha = alphaKind switch
        {
            UiAlphaHandling.Preserve => nameof(UiAlphaHandling.Preserve).ToLowerInvariant(),
            UiAlphaHandling.PrecompositeOpaque => UiAlphaRules.ReasonOpaqueOnly,
            _ => SurfaceFaceFallbackPolicy.ReasonFaceUnsupported,
        };

        return new SurfaceFaceSummary(FaceWord(fill), alpha);
    }

    /// <summary>Card alpha 词 → 内核承载枚举（唯一映射点；内核不引用 Card）。</summary>
    /// <param name="alpha">Card 的 alpha 裁决结果。</param>
    private static SurfaceAlphaHandling AlphaEntryOf(UiAlphaHandling alpha) => alpha switch
    {
        UiAlphaHandling.Preserve => SurfaceAlphaHandling.Preserve,
        UiAlphaHandling.PrecompositeOpaque => SurfaceAlphaHandling.PrecompositeOpaque,
        _ => SurfaceAlphaHandling.Unavailable,
    };

    /// <summary>能力条目 → 声明面词（与 <see cref="CapabilityStates.ParseSpec"/> 互逆；诊断单源）。</summary>
    private static string FaceWord(CapabilitySpec spec)
        => !spec.Supported
            ? CapabilityStates.Unsupported
            : spec.State == CapabilityState.Emulated
                ? CapabilityStates.Emulated
                : spec.Accepts(CapabilityStates.DomainAlpha)
                    ? CapabilityStates.Supported
                    : CapabilityStates.SupportedOpaque;
}
