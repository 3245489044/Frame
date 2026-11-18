#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>档位引用（材质 id + 档 id + **序**；序是唯一比较依据）。</summary>
/// <param name="MaterialId">材质 id。</param>
/// <param name="TierId">档 id（t0…）。</param>
/// <param name="Order">档位序；&lt;0 = 未达层。</param>
public readonly record struct SurfaceTierRef(string MaterialId, string TierId, int Order)
{
    /// <summary>未达层 / 未声明（不是 T0）。</summary>
    public static readonly SurfaceTierRef None = new(string.Empty, string.Empty, -1);

    /// <summary>是否可达某个档。</summary>
    public bool IsSupported => Order >= 0;
}

/// <summary>载体能力格（算子三态 + 兑现方式）。</summary>
/// <param name="Carrier">载体 id。</param>
/// <param name="OpId">算子 id。</param>
/// <param name="Support">三态词（supported / emulated / unsupported / supported-opaque）。</param>
/// <param name="Fulfillment">兑现方式（算子 / none；空 = 未声明）。</param>
public sealed record SurfaceCapabilityCell(string Carrier, string OpId, string Support, string Fulfillment)
{
    /// <summary>是否可产出像素（emulated 计入并必须记账）。</summary>
    public bool IsSupported => Support is "supported" or "emulated" or "supported-opaque";

    /// <summary>是否为近似兑现。</summary>
    public bool IsEmulated => Support is "emulated" or "supported-opaque";

    /// <summary>
    /// 兑现保真轴（**与 <see cref="IsSupported"/> 的能力轴分开**）：
    /// <c>exact</c> = 声明光学全兑现；<c>emulated</c> = 近似/预合成；<c>opaque</c> = 只能平涂；<c>unsupported</c> = 不可用。
    /// <para>为什么必须分开：`IsSupported` 回答「这个算子能不能产出像素」，`Fidelity` 回答「产出的像不像玻璃」。
    /// 把 emulated 计入 IsSupported 是能力口径，但不得据此声称声明档已达成（fidelity=exact）。</para>
    /// </summary>
    public string Fidelity => Support switch
    {
        "supported" => "exact",
        "emulated" => "emulated",
        "supported-opaque" => "opaque",
        "unsupported" => "unsupported",
        _ => "unknown",
    };
}

/// <summary>材质的内存形态（声明表 → 只读视图）。</summary>
/// <param name="Id">材质 id。</param>
/// <param name="Family">族（仅分组，不参与判定）。</param>
/// <param name="Ops">算子组合（有序）。</param>
/// <param name="Values">值（数字或 token 引用；声明原文）。</param>
/// <param name="ResolvedValues">值（数字原样 / token 解析为声明令牌值；解析不到 ⇒ 保留 token 名，禁静默丢）。</param>
/// <param name="Requires">能力前置。</param>
/// <param name="Tiers">档位（id + order）。</param>
/// <param name="OpFallback">算子回退。</param>
public sealed record SurfaceMaterialDefinition(
    string Id,
    string Family,
    IReadOnlyList<string> Ops,
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyDictionary<string, string> ResolvedValues,
    IReadOnlyDictionary<string, string> Requires,
    IReadOnlyList<SurfaceTierSpec> Tiers,
    IReadOnlyDictionary<string, string> OpFallback);

/// <summary>
/// 材质表（**唯一换算数据源**）：声明 → 材质 / 档位 / 载体能力格。
/// <para>本类不认识“玻璃/金属”；只回答 <c>ById / BestTier / Capability / HasOp</c>。</para>
/// </summary>
public sealed partial class SurfaceMaterialTable
{
    /// <summary>空表（未装配）：所有查询返回显式缺失，不伪造 supported。</summary>
    public static readonly SurfaceMaterialTable Empty = new(
        new Dictionary<string, SurfaceMaterialDefinition>(StringComparer.Ordinal),
        new Dictionary<string, SurfaceCarrierSpec>(StringComparer.Ordinal),
        Array.Empty<SurfaceTierCapSpec>());

    private readonly IReadOnlyDictionary<string, SurfaceMaterialDefinition> _materials;
    private readonly IReadOnlyDictionary<string, SurfaceCarrierSpec> _carriers;

    private SurfaceMaterialTable(
        IReadOnlyDictionary<string, SurfaceMaterialDefinition> materials,
        IReadOnlyDictionary<string, SurfaceCarrierSpec> carriers,
        IReadOnlyList<SurfaceTierCapSpec> tierCaps)
    {
        _materials = materials;
        _carriers = carriers;
        TierCaps = tierCaps;
    }

    /// <summary>宿主事实 → 档位上限声明行。</summary>
    public IReadOnlyList<SurfaceTierCapSpec> TierCaps { get; }

    /// <summary>全部材质。</summary>
    public IReadOnlyCollection<SurfaceMaterialDefinition> Materials => _materials.Values.ToArray();

    /// <summary>从声明构建（唯一构建点）。</summary>
    /// <param name="declaration">表面声明。</param>
    public static SurfaceMaterialTable From(SurfaceProgramDeclaration declaration)
    {
        if (declaration is null || !declaration.IsDeclared) return Empty;
        var materials = new Dictionary<string, SurfaceMaterialDefinition>(StringComparer.Ordinal);
        foreach (var pair in declaration.Materials)
        {
            var spec = pair.Value;
            // 单源口径：settings 的 material_<id>_* 是**当前唯一可运行来源**（产物不回显材质列）；
            // 列只在 settings 缺该键时作为旧产物兼容回退，且回退面只此一处（禁各调用点自行判断）。
            var declaredOps = SplitOps(Setting(declaration, pair.Key, "ops"));
            var ops = declaredOps.Count > 0
                ? declaredOps
                : spec.Ops.Count > 0
                    ? spec.Ops
                    : OpsOf(declaration, spec);
            var declaredValues = SplitMap(Setting(declaration, pair.Key, "values"));
            var values = declaredValues.Count > 0
                ? declaredValues
                : spec.Values.Count > 0
                    ? spec.Values
                    : new Dictionary<string, string>(StringComparer.Ordinal);
            var declaredRequires = SplitMap(Setting(declaration, pair.Key, "requires"));
            var requires = declaredRequires.Count > 0
                ? declaredRequires
                : spec.Requires.Count > 0
                    ? spec.Requires
                    : new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["backdrop"] = ops.Contains("backdrop", StringComparer.OrdinalIgnoreCase) ? "true" : "false",
                    };
            var declaredFallback = SplitMap(Setting(declaration, pair.Key, "op_fallback"));
            var fallback = declaredFallback.Count > 0 ? declaredFallback : spec.OpFallback;
            var family = spec.Family.Length > 0 ? spec.Family : Setting(declaration, pair.Key, "family");
            var declaredTiers = SplitOps(Setting(declaration, pair.Key, "tiers"))
                .Select(id => SurfaceTierSpec.Of(id, SurfaceTierCompat.OrderOfId(id)))
                .Where(tier => tier.Order >= 0)
                .ToArray();
            var tiers = declaredTiers.Length > 0
                ? declaredTiers
                : spec.Tiers.Count > 0
                    ? spec.Tiers
                    : TiersOf(declaration, spec, ops, values);
            materials[pair.Key] = new SurfaceMaterialDefinition(
                pair.Key, family, ops, values, ResolveValues(declaration, values), requires, tiers, fallback);
        }

        return new SurfaceMaterialTable(materials, declaration.Carriers, declaration.TierCaps);
    }

    /// <summary>按 id 取材质（未声明 ⇒ null）。</summary>
    /// <param name="materialId">材质 id。</param>
    public SurfaceMaterialDefinition? ById(string? materialId)
        => materialId is not null && _materials.TryGetValue(materialId, out var material) ? material : null;

    /// <summary>是否含某算子（未声明材质 ⇒ false）。</summary>
    /// <param name="materialId">材质 id。</param>
    /// <param name="opId">算子 id。</param>
    public bool HasOp(string? materialId, string opId)
        => ById(materialId) is { } material
           && material.Ops.Contains(opId, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 取生效档：候选（声明 / 可达 / 预算）中序最小者；无候选 ⇒ 材质最高档；无档位 ⇒ <see cref="SurfaceTierRef.None"/>。
    /// </summary>
    /// <param name="materialId">材质 id。</param>
    /// <param name="candidates">候选档 id。</param>
    public SurfaceTierRef BestTier(string? materialId, params string?[] candidates)
    {
        var material = ById(materialId);
        if (material is null || material.Tiers.Count == 0) return SurfaceTierRef.None;

        var orders = new List<int>();
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var tier = material.Tiers.FirstOrDefault(item =>
                string.Equals(item.Id, candidate, StringComparison.OrdinalIgnoreCase));
            if (tier is not null) orders.Add(tier.Order);
            else
            {
                var parsed = SurfaceTierCompat.OrderOfId(candidate);
                if (parsed >= 0) orders.Add(parsed);
            }
        }

        if (orders.Count == 0)
        {
            var highest = material.Tiers.OrderByDescending(item => item.Order).First();
            return new SurfaceTierRef(material.Id, highest.Id, highest.Order);
        }

        var effective = orders.Min();
        var selected = material.Tiers
            .Where(item => item.Order == effective)
            .OrderBy(item => item.Id, StringComparer.Ordinal)
            .FirstOrDefault();
        return selected is null
            ? new SurfaceTierRef(material.Id, effective.ToString(System.Globalization.CultureInfo.InvariantCulture), effective)
            : new SurfaceTierRef(material.Id, selected.Id, selected.Order);
    }

    /// <summary>查载体 × 算子的能力格（draw 通道；未声明 ⇒ unsupported，不猜）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="opId">算子 id。</param>
    public SurfaceCapabilityCell Capability(string? carrier, string opId)
        => Capability(carrier, "draw", opId);

    /// <summary>
    /// 查载体 × 通道 × 算子的能力格（**通道感知**）：先查 <c>&lt;channel&gt;_&lt;op&gt;</c>，
    /// 仅 draw 通道回退裸 <c>&lt;op&gt;</c>；其余通道缺失即 unsupported（不得用 draw 的能力冒充）。
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">通道 id（draw / css / property…）。</param>
    /// <param name="opId">算子 id。</param>
    public SurfaceCapabilityCell Capability(string? carrier, string channel, string opId)
    {
        var carrierId = carrier ?? string.Empty;
        var channelId = string.IsNullOrWhiteSpace(channel) ? "draw" : channel.Trim();
        if (!_carriers.TryGetValue(carrierId, out var spec))
        {
            return new SurfaceCapabilityCell(carrierId, opId, "unsupported", string.Empty);
        }

        var fulfillment = spec.Fulfillment.TryGetValue(opId, out var declared) ? declared : string.Empty;
        if (spec.Caps.TryGetValue(channelId + "_" + opId, out var channelSupport))
        {
            return new SurfaceCapabilityCell(carrierId, opId, channelSupport, fulfillment);
        }

        if (string.Equals(channelId, "draw", StringComparison.OrdinalIgnoreCase)
            && spec.Caps.TryGetValue(opId, out var support))
        {
            return new SurfaceCapabilityCell(carrierId, opId, support, fulfillment);
        }

        return new SurfaceCapabilityCell(carrierId, opId, "unsupported", string.Empty);
    }

    /// <summary>
    /// 该载体是否**显式声明**了某通道算子的能力键（区别于「未声明」——未声明不等于不支持）。
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">通道 id（draw / css / property…）。</param>
    /// <param name="opId">算子 id。</param>
    public bool IsCapabilityDeclared(string? carrier, string channel, string opId)
    {
        var carrierId = carrier ?? string.Empty;
        var channelId = string.IsNullOrWhiteSpace(channel) ? "draw" : channel.Trim();
        if (!_carriers.TryGetValue(carrierId, out var spec)) return false;
        return spec.Caps.ContainsKey(channelId + "_" + opId)
               || (string.Equals(channelId, "draw", StringComparison.OrdinalIgnoreCase)
                   && spec.Caps.ContainsKey(opId));
    }

    /// <summary>
    /// 解析材质值：数字原样；token 引用取声明令牌（<c>token_tiers</c> 的 <c>default</c>/唯一值，或 <c>tokens[*].value</c>）；
    /// 解析不到 ⇒ 保留 token 名（禁静默丢值）。
    /// </summary>
    private static IReadOnlyDictionary<string, string> ResolveValues(
        SurfaceProgramDeclaration declaration,
        IReadOnlyDictionary<string, string> values)
    {
        var resolved = new Dictionary<string, string>(values.Count, StringComparer.Ordinal);
        foreach (var pair in values)
        {
            var raw = pair.Value?.Trim() ?? string.Empty;
            if (raw.Length == 0)
            {
                resolved[pair.Key] = raw;
                continue;
            }

            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                resolved[pair.Key] = raw;
                continue;
            }

            if (declaration.TokenTiers.TryGetValue(raw, out var tiers))
            {
                if (tiers.TryGetValue("default", out var fallback) && fallback.Length > 0)
                {
                    resolved[pair.Key] = fallback;
                    continue;
                }

                if (tiers.Count == 1)
                {
                    resolved[pair.Key] = tiers.Values.First();
                    continue;
                }
            }

            if (declaration.Tokens.TryGetValue(raw, out var token)
                && token.TryGetValue("value", out var literal)
                && literal.Length > 0)
            {
                resolved[pair.Key] = literal;
                continue;
            }

            resolved[pair.Key] = raw;
        }

        return resolved;
    }

    private static string Setting(SurfaceProgramDeclaration declaration, string materialId, string suffix)
        => declaration.Settings.TryGetValue("material_" + materialId + "_" + suffix, out var value)
            ? value
            : string.Empty;

    private static IReadOnlyList<string> SplitOps(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var value = part.Trim();
            if (value.Length > 0 && seen.Add(value)) list.Add(value);
        }

        return list;
    }

    private static IReadOnlyDictionary<string, string> SplitMap(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return map;
        foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var value = part.Trim();
            if (value.Length == 0) continue;
            var arrow = value.IndexOf("->", StringComparison.Ordinal);
            if (arrow > 0)
            {
                map[value[..arrow].Trim()] = value[(arrow + 2)..].Trim();
                continue;
            }

            var eq = value.IndexOf('=');
            if (eq > 0) map[value[..eq].Trim()] = value[(eq + 1)..].Trim();
            else map[value] = "true";
        }

        return map;
    }

    private static IReadOnlyList<string> OpsOf(SurfaceProgramDeclaration declaration, SurfaceMaterialSpec material)
    {
        var ops = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var layerName in material.Layers.Values)
        {
            if (!declaration.Layers.TryGetValue(layerName, out var layer)) continue;
            if (layer.Primitive.Length > 0 && seen.Add(layer.Primitive)) ops.Add(layer.Primitive);
        }

        return ops;
    }

    private static IReadOnlyList<SurfaceTierSpec> TiersOf(
        SurfaceProgramDeclaration declaration,
        SurfaceMaterialSpec material,
        IReadOnlyList<string> ops,
        IReadOnlyDictionary<string, string> values)
    {
        var token = TierTokenOf(declaration, material, ops, values);
        if (token is null || !declaration.TokenTiers.TryGetValue(token, out var tiers))
        {
            return Array.Empty<SurfaceTierSpec>();
        }

        var list = new List<SurfaceTierSpec>(tiers.Count);
        foreach (var pair in tiers)
        {
            var order = SurfaceTierCompat.OrderOfId(pair.Key);
            if (order >= 0) list.Add(SurfaceTierSpec.Of(pair.Key, order));
        }

        return list.OrderBy(item => item.Order).ToArray();
    }

    private static string? TierTokenOf(
        SurfaceProgramDeclaration declaration,
        SurfaceMaterialSpec material,
        IReadOnlyList<string> ops,
        IReadOnlyDictionary<string, string> values)
    {
        foreach (var value in values.Values)
        {
            if (declaration.TokenTiers.ContainsKey(value)) return value;
        }

        foreach (var layerName in material.Layers.Values)
        {
            if (!declaration.Layers.TryGetValue(layerName, out var layer)) continue;
            foreach (var value in layer.Params.Values)
            {
                if (declaration.TokenTiers.ContainsKey(value)) return value;
            }
        }

        // 兼容旧玻璃声明：玻璃材质的层参数不一定直接引用带 tiers 的令牌。
        return ops.Contains("backdrop", StringComparer.OrdinalIgnoreCase)
               && declaration.TokenTiers.ContainsKey("glass_blur_sigma")
            ? "glass_blur_sigma"
            : null;
    }
}

