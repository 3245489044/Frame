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
    private const string FillPrimitive = SurfaceLayerPrimitives.Fill;

    /// <summary>实心面图元：gradient。</summary>
    private const string GradientPrimitive = SurfaceLayerPrimitives.Gradient;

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
    /// <param name="options">状态/预算/DPI/最低档等选项（null ⇒ 全部缺省）。</param>
    public static ResolvedMaterial? ResolveProfileSlot(
        SurfaceProgramDeclaration program,
        SurfaceResolveContext context,
        string? profileId,
        string carrierId,
        string slot,
        string? channel = null,
        IReadOnlyDictionary<string, UiSurfaceDecision>? decisions = null,
        Func<string, UiMaterialChoice?>? materialChooser = null,
        SurfaceMaterialResolveOptions? options = null,
        IReadOnlyDictionary<string, string>? tokens = null,
        IReadOnlyDictionary<string, string>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(slot)) return null;

        var profileName = string.IsNullOrWhiteSpace(profileId) ? DefaultProfile : profileId!;
        // 与视图解析使用同一令牌快照：调用方传入 effective tokens + 原始 alpha 覆盖；
        // 未传时保留旧行为（仅按档读取），避免其他调用点悄悄改变。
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
            values,
            string.IsNullOrWhiteSpace(channel) ? CapabilityMatrix.DefaultChannel : channel!,
            context.AssetIssuesByLayer,
            decisions,
            choice?.Fallback,
            options);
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
    /// <param name="options">状态/预算/DPI/最低档等选项（null ⇒ 全部缺省）。</param>
    public static ResolvedSurface Resolve(
        SurfaceProgramDeclaration program,
        string view,
        string carrierId,
        string? profileId = null,
        IReadOnlyDictionary<string, string>? tokens = null,
        IReadOnlyDictionary<string, string>? overrides = null,
        string? channel = null,
        IReadOnlyDictionary<string, UiSurfaceDecision>? decisions = null,
        SurfaceMaterialResolveOptions? options = null)
        => Resolve(program, Prepare(program), view, carrierId, profileId, tokens, overrides, channel, decisions,
            materialChooser: null, options);

    /// <summary>解析一次视图 × 档 × 载体 × 通道（复用已构建的解析上下文；每视图只建一次矩阵/层规格）。</summary>
    /// <param name="program">表面程序（未装配 ⇒ 返回空容器 + program-unavailable）。</param>
    /// <param name="context">解析上下文（能力矩阵 / 层规格 / 资源问题）。</param>
    /// <param name="view">视图键。</param>
    /// <param name="carrierId">载体 id（html/winforms/text…）。</param>
    /// <param name="profileId">外观档（空 ⇒ <see cref="DefaultProfile"/>）。</param>
    /// <param name="tokens">token 值表（键名 → 值）。</param>
    /// <param name="overrides">显式覆盖（最高优先级；并入指纹）。</param>
    /// <param name="channel">写面通道（空 ⇒ <see cref="CapabilityMatrix.DefaultChannel"/>）。</param>
    /// <param name="options">状态/预算/DPI/最低档等选项（null ⇒ 全部缺省）。</param>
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
        Func<string, UiMaterialChoice?>? materialChooser = null,
        SurfaceMaterialResolveOptions? options = null)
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
            return new ResolvedSurface(view ?? string.Empty, profileName, carrier, Fingerprint(program, view, profileName, carrier, overrides, fingerprintChannel, options), Array.Empty<ResolvedContainer>(), issues);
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
            return new ResolvedSurface(view ?? string.Empty, profileName, carrier, Fingerprint(program, view, profileName, carrier, overrides, fingerprintChannel, options), containers, issues);
        }

        foreach (var key in keys)
        {
            var container = program.Container(view!, key);
            if (container is null)
            {
                issues.Add(new SurfaceIssue("container-undeclared", view + ":" + key));
                continue;
            }

            containers.Add(ResolveContainer(program, container, profile, carrier, values, capabilities, layerSpecs, assetIssuesByLayer, resolvedChannel, decisions, materialChooser, options));
        }

        return new ResolvedSurface(view!, profileName, carrier, Fingerprint(program, view, profileName, carrier, overrides, fingerprintChannel, options), containers, issues);
    }

    /// <summary>解析指纹（program + 视图 + 档 + 载体 + 覆盖 + 非默认通道 + 状态/DPI/预算；确定性）。</summary>
    private static string Fingerprint(
        SurfaceProgramDeclaration program, string? view, string profile, string carrier,
        IReadOnlyDictionary<string, string>? overrides, string? channel = null,
        SurfaceMaterialResolveOptions? options = null)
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

        // 状态/DPI/预算进入指纹：同一视图在不同状态、不同 DPI 下是不同的解析产物，
        // 缓存键不带上它们会把 hover/press 或 96/144 的结果互相冒充。
        if (options?.State is { } state)
        {
            builder.Append("|state=").Append(state.StateId);
            if (state.TokenOverrides is { Count: > 0 } stateTokens)
            {
                foreach (var pair in stateTokens.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    builder.Append('|').Append(pair.Key).Append('=').Append(pair.Value);
                }
            }
        }

        if (options?.Raster is { } raster) builder.Append("|dpi=").Append(raster.Dpi);
        if (options?.Budget is { } budget)
        {
            builder.Append("|max-blur-sigma=")
                .Append(budget.MaxBlurSigma.ToString("R", CultureInfo.InvariantCulture));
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
        Func<string, UiMaterialChoice?>? materialChooser = null,
        SurfaceMaterialResolveOptions? options = null)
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
                assetIssuesByLayer, decisions, choice?.Fallback, options);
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
        string? fallbackOverride = null,
        SurfaceMaterialResolveOptions? options = null)
    {
        // alpha 的**唯一裁决点** = Card 写出口决策（`UiSurfacePolicy.Decide`，判据 = 出口×合成能力）。
        // 决策源存在且覆盖该槽 ⇒ 用它的 alpha/原因码；否则由解析器按面能力（能力矩阵）裁决。
        UiAlphaHandling? alphaOverride = null;
        var alphaReason = UiAlphaRules.ReasonOpaqueOnly;
        if (decisions is not null && decisions.TryGetValue(slot, out var slotDecision))
        {
            alphaOverride = slotDecision.Alpha;
            alphaReason = slotDecision.Reason;
        }

        // 声明 → 统一解析器（材质 × 状态 × 能力 × 预算 × DPI）：层栈/档位/σ/原因码只在这里裁决一次。
        var resolveOptions = (options ?? new SurfaceMaterialResolveOptions()) with
        {
            Channel = channel,
            Tokens = tokens,
            FallbackOverride = fallbackOverride,
            AlphaOverride = alphaOverride,
            AlphaOpaqueReason = alphaReason,
        };
        return MaterialResolver.Resolve(
            program,
            new SurfaceResolveContext(capabilities, layerSpecs, assetIssuesByLayer),
            carrierId,
            slot,
            materialId,
            resolveOptions);
    }

    /// <summary>
    /// 通道级面能力摘要（**纯函数**）：只读能力矩阵，不改任何解析结果。
    /// <para>与 <see cref="MaterialResolver"/> 的面协商同一判据（fill/gradient 是否可用、是否全部接受 alpha），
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
