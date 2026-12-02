#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Plate.JsonMethod.Utilities;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 表面程序（生成物 <c>surface.generated.json</c>，哨兵 <c>surface-v1</c>）：容器 / 映射 / 外观三段的**唯一读取模型**。
/// <para>
/// 真源 = <c>Config\ui\surface.ushar + appearance.ushar</c>；本类零载体字面量、零 I/O（文本由装配方读入）。
/// 不可解析 / 未装配 ⇒ <see cref="Empty"/>（可见降级，禁静默伪造）。
/// </para>
/// </summary>
public sealed class SurfaceProgramDeclaration
{
    /// <summary>产物哨兵。</summary>
    public const string SchemaName = "surface-v1";

    /// <summary>空程序（未装配）：容器/材质一律缺失，解析方走可见降级。</summary>
    public static readonly SurfaceProgramDeclaration Empty = new(
        string.Empty,
        string.Empty,
        new Dictionary<string, SurfaceContainerSpec>(StringComparer.Ordinal),
        new Dictionary<string, SurfaceMappingSpec>(StringComparer.Ordinal),
        Array.Empty<string>(),
        Array.Empty<string>(),
        new Dictionary<string, SurfaceLayerSpec>(StringComparer.Ordinal),
        new Dictionary<string, SurfaceMaterialDeclaration>(StringComparer.Ordinal),
        new Dictionary<string, SurfaceProfileSpec>(StringComparer.Ordinal),
        new Dictionary<string, SurfaceCarrierSpec>(StringComparer.Ordinal),
        new Dictionary<string, SurfaceAssetSpec>(StringComparer.Ordinal),
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal),
        Array.Empty<SurfaceTierCapSpec>(),
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal),
        declared: false);

    private SurfaceProgramDeclaration(
        string schema,
        string fingerprint,
        IReadOnlyDictionary<string, SurfaceContainerSpec> containers,
        IReadOnlyDictionary<string, SurfaceMappingSpec> mappings,
        IReadOnlyList<string> primitives,
        IReadOnlyList<string> states,
        IReadOnlyDictionary<string, SurfaceLayerSpec> layers,
        IReadOnlyDictionary<string, SurfaceMaterialDeclaration> materials,
        IReadOnlyDictionary<string, SurfaceProfileSpec> profiles,
        IReadOnlyDictionary<string, SurfaceCarrierSpec> carriers,
        IReadOnlyDictionary<string, SurfaceAssetSpec> assets,
        IReadOnlyDictionary<string, string> settings,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> tokens,
        IReadOnlyList<SurfaceTierCapSpec> tierCaps,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> tokenTiers,
        bool declared)
    {
        Schema = schema;
        Fingerprint = fingerprint;
        Containers = containers;
        Views = GroupViews(containers);
        Mappings = mappings;
        Primitives = primitives;
        States = states;
        Layers = layers;
        Materials = materials;
        Profiles = profiles;
        Carriers = carriers;
        Assets = assets;
        Settings = settings;
        Tokens = tokens;
        TierCaps = tierCaps;
        TokenTiers = tokenTiers;
        IsDeclared = declared;
    }

    /// <summary>产物哨兵值。</summary>
    public string Schema { get; }

    /// <summary>声明指纹（外观缓存与写槽键的失效依据）。</summary>
    public string Fingerprint { get; }

    /// <summary>是否来自可用声明。</summary>
    public bool IsDeclared { get; }

    /// <summary>
    /// 视图 → 容器键列表（顺序即结构序）。
    /// <para>派生自 <see cref="Containers"/>（容器自带 <c>view</c>，是唯一结构寻址单位）：按容器声明序首次出现归组，
    /// 组内保持声明序。声明面不再有 <c>views</c> 段，故不存在第二份视图表。</para>
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Views { get; }

    /// <summary>容器（view:key → 规格）。</summary>
    public IReadOnlyDictionary<string, SurfaceContainerSpec> Containers { get; }

    /// <summary>结构映射（id → 规格）。</summary>
    public IReadOnlyDictionary<string, SurfaceMappingSpec> Mappings { get; }

    /// <summary>图元词表。</summary>
    public IReadOnlyList<string> Primitives { get; }

    /// <summary>状态词表（单源）。</summary>
    public IReadOnlyList<string> States { get; }

    /// <summary>层（name → 规格）。</summary>
    public IReadOnlyDictionary<string, SurfaceLayerSpec> Layers { get; }

    /// <summary>材质（name → 规格）。</summary>
    public IReadOnlyDictionary<string, SurfaceMaterialDeclaration> Materials { get; }

    /// <summary>外观档（name → 规格；extends 未合并）。</summary>
    public IReadOnlyDictionary<string, SurfaceProfileSpec> Profiles { get; }

    /// <summary>载体能力（id → 规格）。</summary>
    public IReadOnlyDictionary<string, SurfaceCarrierSpec> Carriers { get; }

    /// <summary>资源（id → 规格；层 <c>params.asset</c> 引用 id，解析期换成 <c>src</c>）。</summary>
    public IReadOnlyDictionary<string, SurfaceAssetSpec> Assets { get; }

    /// <summary>表面设置（name → value；<c>active_profile</c> 为默认外观档，声明式、可运行期覆盖）。</summary>
    public IReadOnlyDictionary<string, string> Settings { get; }

    /// <summary>
    /// 表面令牌（token → 档位 → 值）。档位键 = Profile 的 <c>values.ui_skin</c>；<c>default</c> 缺省值兜底。
    /// 层参数在发射期已落地为 active_profile 的字面值；切档时按本表重新取值（两档同键两值）。
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Tokens { get; }

    /// <summary>宿主事实 → 档位上限的声明行（quality / composition / backdrop）。</summary>
    public IReadOnlyList<SurfaceTierCapSpec> TierCaps { get; }

    /// <summary>令牌的档位键 → 值（token → tier → value；用于推导 material tiers）。</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> TokenTiers { get; }

    /// <summary>默认外观档（未声明 ⇒ 空字符串；解析方不得硬编码替代）。</summary>
    public string ActiveProfile
        => Settings.TryGetValue("active_profile", out var value) ? value : string.Empty;

    /// <summary>取容器（未声明 ⇒ null）。</summary>
    /// <param name="view">视图键。</param>
    /// <param name="key">DOM 名。</param>
    public SurfaceContainerSpec? Container(string view, string key)
        => view is not null && key is not null && Containers.TryGetValue(view + ":" + key, out var spec) ? spec : null;

    /// <summary>视图索引派生（**唯一实现**）：遍历容器声明序，按 <c>view</c> 归组，组内保持声明序。</summary>
    /// <param name="containers">容器表（<c>view:key</c> → 规格，保序）。</param>
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> GroupViews(
        IReadOnlyDictionary<string, SurfaceContainerSpec> containers)
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var container in containers.Values)
        {
            if (container.View.Length == 0) continue;
            if (!groups.TryGetValue(container.View, out var keys))
            {
                keys = new List<string>();
                groups[container.View] = keys;
            }

            keys.Add(container.Key);
        }

        var views = new Dictionary<string, IReadOnlyList<string>>(groups.Count, StringComparer.Ordinal);
        foreach (var pair in groups) views[pair.Key] = pair.Value;
        return views;
    }

    /// <summary>
    /// 展开外观档（extends 链合并：子覆盖父）。未声明 ⇒ null；环 ⇒ 截断并保留已合并部分。
    /// </summary>
    /// <param name="profileId">档名。</param>
    public SurfaceProfileSpec? EffectiveProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId) || !Profiles.TryGetValue(profileId, out var leaf)) return null;

        var materials = new Dictionary<string, string>(StringComparer.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var requires = string.Empty;
        var requiresDeclared = false;
        var chain = new List<SurfaceProfileSpec>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = leaf;
        while (current is not null && visited.Add(current.Name))
        {
            chain.Add(current);
            current = current.Extends.Length > 0 && Profiles.TryGetValue(current.Extends, out var parent) ? parent : null;
        }

        for (var i = chain.Count - 1; i >= 0; i--)
        {
            foreach (var pair in chain[i].Materials) materials[pair.Key] = pair.Value;
            foreach (var pair in chain[i].Values) values[pair.Key] = pair.Value;
            if (chain[i].RequiresDeclared)
            {
                requires = chain[i].Requires;
                requiresDeclared = true;
            }
        }

        return new SurfaceProfileSpec(leaf.Name, leaf.Extends, values, materials)
        {
            Requires = requires,
            RequiresDeclared = requiresDeclared,
        };
    }

    /// <summary>解析生成物（不可解析/哨兵不符 ⇒ <see cref="Empty"/>；禁抛给渲染路径）。</summary>
    /// <remarks>
    /// 违约即抛会让上游 catch 出一条「空声明 + 无失败」的路径：装载器把“解析失败”误当成
    /// “没有声明”。因此空文本 / 非 JSON 垃圾 / 根不是对象 / 哨兵不符一律返回 <see cref="Empty"/>，
    /// 由装载器按失败显影（<c>declaration-load-failed</c> / <c>empty-declaration</c>）。
    /// </remarks>
    /// <param name="json">生成物文本（可为 null / 空白 / 非 JSON）。</param>
    public static SurfaceProgramDeclaration Parse(string? json)
        => JsonTolerantReader.TryRootOrNull(json) is { ValueKind: JsonValueKind.Object } root
            ? Parse(root)
            : Empty;

    /// <summary>
    /// 从**已由装载器严格解析**的根元素读取（装载链路唯一入口）：不再重复解析文本、不引入第二套容错口径。
    /// </summary>
    /// <param name="root">产物根元素。</param>
    internal static SurfaceProgramDeclaration Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return Empty;
        if (!string.Equals(Str(root, "schema"), SchemaName, StringComparison.Ordinal)) return Empty;

        var containers = new Dictionary<string, SurfaceContainerSpec>(StringComparer.Ordinal);
        if (root.TryGetProperty("containers", out var containersElement) && containersElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in containersElement.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                var container = new SurfaceContainerSpec(
                    Str(entry.Value, "key"),
                    Str(entry.Value, "view"),
                    Str(entry.Value, "owner"),
                    Str(entry.Value, "role"),
                    Str(entry.Value, "slot"),
                    Str(entry.Value, "mapping"),
                    Str(entry.Value, "write"),
                    Str(entry.Value, "lifecycle"),
                    Str(entry.Value, "parent"),
                    Str(entry.Value, "region"),
                    StrMap(entry.Value, "appearance"));
                containers[container.Id] = container;
            }
        }

        var mappings = new Dictionary<string, SurfaceMappingSpec>(StringComparer.Ordinal);
        if (root.TryGetProperty("mappings", out var mappingsElement) && mappingsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in mappingsElement.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                mappings[entry.Name] = new SurfaceMappingSpec(
                    entry.Name,
                    Str(entry.Value, "target"),
                    Str(entry.Value, "kind"),
                    NestedMap(entry.Value, "carriers"));
            }
        }

        var primitives = Array.Empty<string>();
        var states = Array.Empty<string>();
        var layers = new Dictionary<string, SurfaceLayerSpec>(StringComparer.Ordinal);
        var materials = new Dictionary<string, SurfaceMaterialDeclaration>(StringComparer.Ordinal);
        var profiles = new Dictionary<string, SurfaceProfileSpec>(StringComparer.Ordinal);
        var carriers = new Dictionary<string, SurfaceCarrierSpec>(StringComparer.Ordinal);
        var assets = new Dictionary<string, SurfaceAssetSpec>(StringComparer.Ordinal);
        IReadOnlyDictionary<string, string> settings = new Dictionary<string, string>(StringComparer.Ordinal);
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> tokens =
            new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        IReadOnlyList<SurfaceTierCapSpec> tierCaps = Array.Empty<SurfaceTierCapSpec>();
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> tokenTiers =
            new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);


        if (root.TryGetProperty("appearance", out var appearance) && appearance.ValueKind == JsonValueKind.Object)
        {
            primitives = StrArray(appearance, "primitives");
            states = StrArray(appearance, "states");

            if (appearance.TryGetProperty("layers", out var layersElement) && layersElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in layersElement.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                    layers[entry.Name] = new SurfaceLayerSpec(
                        entry.Name,
                        Str(entry.Value, "primitive"),
                        Int(entry.Value, "z"),
                        StrMap(entry.Value, "params"))
                    {
                        // 体积列：产物缺该键 = 未声明（Unknown）；有键（含 "0"）= 已声明，逐字保留原值。
                        Depth = Str(entry.Value, "depth"),
                        Thickness = Str(entry.Value, "thickness"),
                    };
                }
            }

            if (appearance.TryGetProperty("materials", out var materialsElement) && materialsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in materialsElement.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                    materials[entry.Name] = new SurfaceMaterialDeclaration(
                        entry.Name, Str(entry.Value, "fallback"), StrMap(entry.Value, "layers"))
                    {
                        Decor = Str(entry.Value, "decor"),
                        // 旧产物没有 decor_declared：退化为「非空即已声明」，避免把旧格式误判成静默缺声明。
                        DecorDeclared = entry.Value.TryGetProperty("decor_declared", out var declaredDecor)
                            ? declaredDecor.ValueKind == JsonValueKind.True
                            : Str(entry.Value, "decor").Length > 0,
                        // 相交策略：产物缺该键 ⇒ 未声明（未知），不按缺省 stack 冒充「声明过 stack」。
                        Overlap = Str(entry.Value, "overlap"),
                        Family = Str(entry.Value, "family"),
                        Ops = SplitOps(Str(entry.Value, "ops")),
                        Values = StrMap(entry.Value, "values"),
                        Requires = SplitMap(Str(entry.Value, "requires")),
                        Tiers = ReadTiers(entry.Value),
                        OpFallback = SplitMap(Str(entry.Value, "op_fallback")),
                    };
                }
            }

            if (appearance.TryGetProperty("profiles", out var profilesElement) && profilesElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in profilesElement.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                    profiles[entry.Name] = new SurfaceProfileSpec(
                        entry.Name, Str(entry.Value, "extends"), StrMap(entry.Value, "values"), StrMap(entry.Value, "materials"))
                    {
                        Requires = Str(entry.Value, "requires"),
                        RequiresDeclared = entry.Value.TryGetProperty("requires", out var requiresElement)
                            && requiresElement.ValueKind == JsonValueKind.String,
                    };
                }
            }

            if (appearance.TryGetProperty("carriers", out var carriersElement) && carriersElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in carriersElement.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                    carriers[entry.Name] = new SurfaceCarrierSpec(
                        entry.Name, Str(entry.Value, "dialect"), StrMap(entry.Value, "caps"))
                    {
                        Fulfillment = StrMap(entry.Value, "fulfillment"),
                    };
                }
            }

            if (appearance.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in assetsElement.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                    assets[entry.Name] = new SurfaceAssetSpec(
                        entry.Name,
                        Str(entry.Value, "kind"),
                        Str(entry.Value, "src"),
                        Str(entry.Value, "slice"),
                        Str(entry.Value, "repeat"),
                        Str(entry.Value, "anchor"));
                }
            }

            settings = StrMap(appearance, "settings");
            tokens = NestedMap(appearance, "tokens");
            tierCaps = ReadTierCaps(appearance);
            if (tierCaps.Count == 0) tierCaps = ReadTierCapsFromSettings(settings);
            tokenTiers = NestedMap(appearance, "token_tiers");
            if (tokenTiers.Count == 0) tokenTiers = ReadTokenTiers(appearance);
        }

        return new SurfaceProgramDeclaration(
            SchemaName, Str(root, "fingerprint"), containers, mappings,
            primitives, states, layers, materials, profiles, carriers, assets, settings, tokens,
            tierCaps, tokenTiers,
            declared: containers.Count > 0);
    }

    /// <summary>逗号/分号分隔的算子列表（重复去重，保序）。</summary>
    private static IReadOnlyList<string> SplitOps(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var value = part.Trim();
            if (value.Length > 0 && seen.Add(value)) list.Add(value);
        }

        return list;
    }

    /// <summary>逗号/分号分隔的 <c>key=value</c> 或 <c>key-&gt;value</c> 映射。</summary>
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

    /// <summary>材质档位：兼容数组形态（<c>[{id,order}]</c>）与记录形态（<c>{t0={order=0}}</c>）。</summary>
    private static IReadOnlyList<SurfaceTierSpec> ReadTiers(JsonElement material)
    {
        var list = new List<SurfaceTierSpec>();
        if (!material.TryGetProperty("tiers", out var tiers)) return list;
        if (tiers.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in tiers.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var id = Str(item, "id");
                if (id.Length == 0) continue;
                list.Add(new SurfaceTierSpec(id, Int(item, "order"), StrMap(item, "overrides")));
            }

            return list;
        }

        if (tiers.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in tiers.EnumerateObject())
            {
                var order = entry.Value.ValueKind == JsonValueKind.Object
                    ? Int(entry.Value, "order")
                    : (int.TryParse(entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : null, out var parsed) ? parsed : -1);
                var id = entry.Value.ValueKind == JsonValueKind.Object ? Str(entry.Value, "id") : string.Empty;
                list.Add(new SurfaceTierSpec(id.Length > 0 ? id : entry.Name, order,
                    entry.Value.ValueKind == JsonValueKind.Object ? StrMap(entry.Value, "overrides") : SurfaceMaterialDeclaration.EmptyMap()));
            }
        }

        return list;
    }

    /// <summary>档位上限声明行（<c>appearance.tier_caps</c>；支持数组与对象）。</summary>
    private static IReadOnlyList<SurfaceTierCapSpec> ReadTierCaps(JsonElement appearance)
    {
        var list = new List<SurfaceTierCapSpec>();
        if (!appearance.TryGetProperty("tier_caps", out var caps)) return list;
        if (caps.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in caps.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var axis = Str(item, "axis");
                var value = Str(item, "value");
                if (axis.Length == 0 || value.Length == 0) continue;
                list.Add(new SurfaceTierCapSpec(Str(item, "id"), axis, value, Str(item, "max_tier")));
            }
        }
        else if (caps.ValueKind == JsonValueKind.Object)
        {
            foreach (var axisEntry in caps.EnumerateObject())
            {
                if (axisEntry.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var valueEntry in axisEntry.Value.EnumerateObject())
                {
                    list.Add(new SurfaceTierCapSpec(
                        axisEntry.Name + ":" + valueEntry.Name,
                        axisEntry.Name,
                        valueEntry.Name,
                        valueEntry.Value.ValueKind == JsonValueKind.String ? valueEntry.Value.GetString() ?? string.Empty : string.Empty));
                }
            }
        }

        return list;
    }

    /// <summary>档位上限（设置键 <c>tier_cap_&lt;axis&gt;_&lt;value&gt;</c> → 行）。</summary>
    private static IReadOnlyList<SurfaceTierCapSpec> ReadTierCapsFromSettings(IReadOnlyDictionary<string, string> settings)
    {
        var list = new List<SurfaceTierCapSpec>();
        foreach (var pair in settings)
        {
            if (!pair.Key.StartsWith("tier_cap_", StringComparison.Ordinal)) continue;
            var rest = pair.Key["tier_cap_".Length..];
            var separator = rest.IndexOf('_');
            if (separator <= 0) continue;
            list.Add(new SurfaceTierCapSpec(
                pair.Key,
                rest[..separator],
                rest[(separator + 1)..],
                pair.Value));
        }

        return list;
    }

    /// <summary>令牌的档位键（<c>appearance.tokens[*].tiers</c>）→ token → tier → value。</summary>
    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ReadTokenTiers(JsonElement appearance)
    {
        var map = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        if (!appearance.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Object) return map;
        foreach (var entry in tokens.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object) continue;
            if (entry.Value.TryGetProperty("tiers", out var tiers) && tiers.ValueKind == JsonValueKind.Object)
            {
                map[entry.Name] = StrMap(entry.Value, "tiers");
            }
        }

        return map;
    }

    private static string Str(JsonElement element, string name)
        => JsonTolerantReader.Str(element, name) ?? string.Empty;

    private static int Int(JsonElement element, string name)
        => JsonTolerantReader.Int(element, name) ?? 0;

    private static IReadOnlyList<string> StrList(JsonElement element, string name)
        => JsonTolerantReader.StrList(element, name) is { } list
            ? list.Where(static item => item.Length > 0).ToArray()
            : Array.Empty<string>();

    private static string[] StrArray(JsonElement element, string name) => StrList(element, name).ToArray();

    private static IReadOnlyDictionary<string, string> StrMap(JsonElement element, string name)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object) return map;

        foreach (var pair in value.EnumerateObject())
        {
            map[pair.Name] = pair.Value.ValueKind switch
            {
                JsonValueKind.String => pair.Value.GetString() ?? string.Empty,
                JsonValueKind.Number => pair.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => string.Empty,
            };
        }

        return map;
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> NestedMap(JsonElement element, string name)
    {
        var map = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object) return map;

        foreach (var pair in value.EnumerateObject())
        {
            if (pair.Value.ValueKind != JsonValueKind.Object) continue;
            map[pair.Name] = pair.Value.EnumerateObject().ToDictionary(
                prop => prop.Name,
                prop => prop.Value.ValueKind == JsonValueKind.String
                    ? prop.Value.GetString() ?? string.Empty
                    : prop.Value.ValueKind == JsonValueKind.Number
                        ? prop.Value.GetRawText()
                        : string.Empty,
                StringComparer.Ordinal);
        }

        return map;
    }
}
