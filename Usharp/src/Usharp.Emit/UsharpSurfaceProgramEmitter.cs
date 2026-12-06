#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Plate.DslMethod.Usharp;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

/// <summary>表面程序发射产物（<c>surface-v1</c> + 指纹 + 诊断）。</summary>
public sealed record UsharpSurfaceProgramResult(
    string? Json, string? Fingerprint, IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// 表面程序发射器：容器 / 映射 → 一个产物（<c>surface-v1</c>）。
/// <para>
/// 记录前缀：<c>surface_container_*</c>（容器：结构寻址单位）／<c>surface_mapping_*</c>（容器→载体结构映射）。
/// 视图不再单独声明：视图索引 = 容器 <c>view</c> 列派生（容器是唯一结构寻址来源）。
/// </para>
/// <para>
/// 容器标识 = <c>view:key</c>：DOM 名 <c>key</c> 只在所属视图内唯一（现状 <c>region-seg</c> 同属 history/task/node），
/// 故以「视图 + 键」作全局主键；<c>owner</c> 必须等于 <c>view</c>。
/// </para>
/// <para>纪律：发射器不含载体字面量（载体 id 只作嵌套记录字段名）；结构完整性判据在此闭合（缺映射/写模式非法 ⇒ 不产出）。</para>
/// </summary>
public static class UsharpSurfaceProgramEmitter
{
    public const string Schema = "surface-v1";
    public const string ContainerPrefix = "surface_container_";
    public const string MappingPrefix = "surface_mapping_";
    public const string PrimitivePrefix = "surface_primitive_";
    public const string LayerPrefix = "surface_layer_";
    public const string MaterialPrefix = "surface_material_";
    public const string ProfilePrefix = "surface_profile_";
    public const string CarrierPrefix = "surface_carrier_";
    public const string StatePrefix = "surface_state_";
    public const string AssetPrefix = "surface_asset_";
    public const string SettingPrefix = "surface_setting_";
    public const string TokenPrefix = "surface_token_";

    /// <summary>容器写模式受控词。</summary>
    public static readonly IReadOnlySet<string> WriteModes =
        new HashSet<string>(new[] { "replace", "append", "leaf" }, StringComparer.Ordinal);

    /// <summary>档级能力下界受控词表原文（诊断文案与校验共用，禁两处各写一份）。</summary>
    private static readonly string[] DecorationWordList =
        { "pagefield", "chrome", "ring", "edgeband", "texture", "backdrop" };

    /// <summary>
    /// 档级能力下界受控词（与 SurfaceDecoration 位一一对应；不新造词）。
    /// 声明侧（SurfaceProfile.requires）与材质侧（SurfaceMaterial.decor）共用同一词表。
    /// </summary>
    public static readonly IReadOnlySet<string> DecorationWords =
        new HashSet<string>(DecorationWordList, StringComparer.OrdinalIgnoreCase);

    /// <summary>映射目标种类受控词。</summary>
    public static readonly IReadOnlySet<string> MappingKinds =
        new HashSet<string>(new[] { "container", "item", "cell" }, StringComparer.Ordinal);

    /// <summary>相交策略受控词（材质 <c>overlap</c> 列）。缺键 = 未声明 ⇒ 消费侧按 <c>stack</c> 运行（现状语义）。</summary>
    public static readonly IReadOnlySet<string> OverlapModes =
        new HashSet<string>(new[] { "stack", "penetrate" }, StringComparer.Ordinal);

    /// <summary>发射（结构不闭合 ⇒ 不产出 + 诊断）。</summary>
    /// <param name="compilation">声明编译结果。</param>
    /// <param name="tokens">token/皮肤表（null ⇒ 不做值替换，与历史产物等价）。</param>
    /// <param name="provenance">源输入摘要（null ⇒ 产物不带 provenance，旧行为；生产必须提供）。</param>
    public static UsharpSurfaceProgramResult Emit(
        UsharpCompilation compilation,
        SurfaceTokenTable? tokens = null,
        SurfaceProgramProvenance? provenance = null)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        var file = compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)";
        var diagnostics = new List<UsharpDiagnostic>();
        var mappings = new JsonObject();
        var containers = new JsonObject();
        var primitives = new JsonArray();
        var states = new JsonArray();
        var layers = new JsonObject();
        var materials = new JsonObject();
        var profiles = new JsonObject();
        var carriers = new JsonObject();
        var assets = new JsonObject();
        var settings = new JsonObject();
        // 表面令牌：name → { value(缺省/主档) + tiers(档位覆盖) }；层参数只引用名字，两档取值在此。
        var surfaceTokens = new JsonObject();
        var profileSources = new Dictionary<string, (string File, int Line)>(StringComparer.Ordinal);
        var invalidProfiles = new HashSet<string>(StringComparer.Ordinal);

        foreach (var record in compilation.Records)
        {
            if (!IsSurfaceRecord(record.RecordId)) continue;

            // E43：所有 Surface 记录统一检查声明层未解析行，坏记录不得静默少字段/少条目。
            if (!UsharpRecordJson.ReportUnparsedLines(
                    record, diagnostics, UsharpCodes.UiDeclarationShapeInvalid)) continue;

            if (record.RecordId.StartsWith(MappingPrefix, StringComparison.Ordinal))
            {
                var id = UsharpRecordJson.Str(record.Body, "id", record.RecordId[MappingPrefix.Length..]);
                var kind = UsharpRecordJson.Str(record.Body, "kind", "container");
                if (!MappingKinds.Contains(kind))
                {
                    diagnostics.Add(Error(file, $"映射 '{id}' 的 kind 非法：{kind}（须 ∈ {{container,item,cell}}）"));
                    continue;
                }

                var mapping = new JsonObject
                {
                    ["id"] = id,
                    ["target"] = UsharpRecordJson.Str(record.Body, "target", id),
                    ["kind"] = kind,
                    ["carriers"] = Carriers(record.Body),
                };
                AddUnique(mappings, id, mapping, record, "mapping id", diagnostics);
            }
            else if (record.RecordId.StartsWith(TokenPrefix, StringComparison.Ordinal))
            {
                var name = UsharpRecordJson.Str(record.Body, "name", record.RecordId[TokenPrefix.Length..]);
                var value = UsharpRecordJson.Str(record.Body, "value", string.Empty);
                if (value.Length == 0 && record.Body.TryGet("tiers", out var tiers) && tiers is UsharpRecord tierRecord)
                {
                    // 未声明缺省值：取任一档位值作基线（禁空令牌）。
                    value = UsharpRecordJson.Props(tierRecord).Select(pair => pair.Value?.GetValue<string>() ?? string.Empty)
                        .FirstOrDefault(text => text.Length > 0) ?? string.Empty;
                }

                if (value.Length == 0)
                {
                    diagnostics.Add(Error(file, $"表面令牌 '{name}' 缺 value/tiers（禁空令牌）"));
                    continue;
                }

                var token = new JsonObject
                {
                    ["name"] = name,
                    ["kind"] = UsharpRecordJson.Str(record.Body, "kind", "color"),
                    ["value"] = value,
                    ["tiers"] = Nested(record.Body, "tiers"),
                };
                AddUnique(surfaceTokens, name, token, record, "surface token name", diagnostics);
            }
            else if (record.RecordId.StartsWith(SettingPrefix, StringComparison.Ordinal))
            {
                var name = UsharpRecordJson.Str(record.Body, "name", record.RecordId[SettingPrefix.Length..]);
                AddUnique(settings, name,
                    JsonValue.Create(UsharpRecordJson.Str(record.Body, "value", string.Empty)),
                    record, "setting name", diagnostics);
            }
            else if (record.RecordId.StartsWith(ContainerPrefix, StringComparison.Ordinal))
            {
                var key = UsharpRecordJson.Str(record.Body, "key", record.RecordId[ContainerPrefix.Length..]);
                var view = UsharpRecordJson.Str(record.Body, "view", string.Empty);
                var owner = UsharpRecordJson.Str(record.Body, "owner", view);
                var write = UsharpRecordJson.Str(record.Body, "write", "replace");
                var mapping = UsharpRecordJson.Str(record.Body, "mapping", string.Empty);

                if (view.Length == 0 || owner.Length == 0)
                {
                    diagnostics.Add(Error(file, $"容器 '{key}' 缺 view/owner（结构寻址不闭合）"));
                    continue;
                }

                if (!string.Equals(view, owner, StringComparison.Ordinal))
                {
                    diagnostics.Add(Error(file, $"容器 '{key}' 的 owner='{owner}' ≠ view='{view}'（所有者唯一）"));
                    continue;
                }

                if (!WriteModes.Contains(write))
                {
                    diagnostics.Add(Error(file, $"容器 '{view}:{key}' 的 write 非法：{write}（须 ∈ {{replace,append,leaf}}）"));
                    continue;
                }

                var node = new JsonObject
                {
                    ["key"] = key,
                    ["view"] = view,
                    ["owner"] = owner,
                    ["role"] = UsharpRecordJson.Str(record.Body, "role", "region"),
                    ["slot"] = UsharpRecordJson.Str(record.Body, "slot", "content"),
                    ["mapping"] = mapping,
                    ["write"] = write,
                    ["lifecycle"] = UsharpRecordJson.Str(record.Body, "lifecycle", "on-demand"),
                    ["parent"] = UsharpRecordJson.Str(record.Body, "parent", string.Empty),
                    ["region"] = UsharpRecordJson.Str(record.Body, "region", string.Empty),
                };

                if (record.Body.TryGet("appearance", out var appearance) && appearance is UsharpRecord slots)
                {
                    node["appearance"] = UsharpRecordJson.Props(slots);
                }

                AddUnique(containers, view + ":" + key, node, record, "container view:key", diagnostics);
            }
            else if (record.RecordId.StartsWith(PrimitivePrefix, StringComparison.Ordinal))
            {
                primitives.Add(JsonValue.Create(UsharpRecordJson.Str(record.Body, "name", record.RecordId[PrimitivePrefix.Length..])));
            }
            else if (record.RecordId.StartsWith(StatePrefix, StringComparison.Ordinal))
            {
                states.Add(JsonValue.Create(UsharpRecordJson.Str(record.Body, "name", record.RecordId[StatePrefix.Length..])));
            }
            else if (record.RecordId.StartsWith(LayerPrefix, StringComparison.Ordinal))
            {
                var name = UsharpRecordJson.Str(record.Body, "name", record.RecordId[LayerPrefix.Length..]);
                var layer = new JsonObject
                {
                    ["name"] = name,
                    ["primitive"] = UsharpRecordJson.Str(record.Body, "primitive", string.Empty),
                    // z 发数字：读取侧按 JSON 数字解析层序，发字符串会让所有层 z 退化为 0（描边被填充覆盖）。
                    ["z"] = LayerZ(record.Body, diagnostics, file, name),
                };
                // 体积列：显式声明才发（未声明 = Unknown），显式 0 = 零厚度薄片（NotApplicable）。
                // 两者在产物里必须是不同事实，禁补默认值把「没写」压平成 0。
                LayerVolume(layer, record.Body, diagnostics, file, name);
                layer["params"] = Nested(record.Body, "params");
                AddUnique(layers, name, layer, record, "layer name", diagnostics);
            }
            else if (record.RecordId.StartsWith(MaterialPrefix, StringComparison.Ordinal))
            {
                var name = UsharpRecordJson.Str(record.Body, "name", record.RecordId[MaterialPrefix.Length..]);
                // 相交策略：**显式声明才发**（缺键 = 未声明 ⇒ 消费侧按缺省 stack 运行，与显式 stack 是两个事实）。
                var overlap = string.Empty;
                if (UsharpRecordJson.Has(record.Body, "overlap"))
                {
                    overlap = UsharpRecordJson.Str(record.Body, "overlap", string.Empty).Trim();
                    if (!OverlapModes.Contains(overlap))
                    {
                        diagnostics.Add(Error(file, $"材质 '{name}' 的 overlap 非法：'{overlap}'（须 ∈ {{stack,penetrate}}）"));
                        continue;
                    }
                }

                var material = new JsonObject
                {
                    ["name"] = name,
                    ["fallback"] = UsharpRecordJson.Str(record.Body, "fallback", string.Empty),
                    // 装饰能力显式声明（pageField/chrome/ring/edgeBand/texture）。
                    // decor_declared 区分「显式写 decor=""（本面不承接装饰）」与「根本没写（静默缺声明）」，
                    // 该区别是 decorUndeclared 非空即红的判据，必须在产物里保真。
                    ["decor"] = UsharpRecordJson.Str(record.Body, "decor", string.Empty),
                    ["decor_declared"] = UsharpRecordJson.Has(record.Body, "decor"),
                };
                if (overlap.Length > 0) material["overlap"] = overlap;
                material["layers"] = Nested(record.Body, "layers");
                // 通用材质声明（算子/族/前置/回退/值）：显式声明才发，缺键 = Unknown。
                foreach (var column in new[] { "family", "ops", "requires", "op_fallback" })
                {
                    if (UsharpRecordJson.Has(record.Body, column))
                    {
                        material[column] = UsharpRecordJson.Str(record.Body, column, string.Empty);
                    }
                }

                if (UsharpRecordJson.Has(record.Body, "values"))
                {
                    material["values"] = Nested(record.Body, "values");
                }

                AddUnique(materials, name, material, record, "material name", diagnostics);
            }
            else if (record.RecordId.StartsWith(ProfilePrefix, StringComparison.Ordinal))
            {
                var name = UsharpRecordJson.Str(record.Body, "name", record.RecordId[ProfilePrefix.Length..]);
                // 档级下界必须显式决策：写了 requires（含空串）才算决策，没写 = 结构不闭合 ⇒ 不产出。
                if (!UsharpRecordJson.Has(record.Body, "requires"))
                {
                    diagnostics.Add(Error(file, $"外观档 '{name}' 缺 requires（档级能力下界必须显式声明，空 = requires = \"\"）"));
                    continue;
                }

                var requiresText = UsharpRecordJson.Str(record.Body, "requires", string.Empty);
                var requiresValid = true;
                foreach (var word in SplitWords(requiresText))
                {
                    if (DecorationWords.Contains(word)) continue;
                    diagnostics.Add(Error(file, $"外观档 '{name}' 的 requires 含未知能力词：{word}（须 ∈ {{{string.Join(",", DecorationWordList)}}}）"));
                    requiresValid = false;
                }

                if (!requiresValid) continue;

                var profile = new JsonObject
                {
                    ["name"] = name,
                    ["extends"] = UsharpRecordJson.Str(record.Body, "extends", string.Empty),
                    ["requires"] = requiresText,
                    ["values"] = Nested(record.Body, "values"),
                    ["materials"] = Nested(record.Body, "materials"),
                };
                if (AddUnique(profiles, name, profile, record, "profile name", diagnostics))
                    profileSources[name] = (record.SourceFile, record.LineNumber);
            }
            else if (record.RecordId.StartsWith(AssetPrefix, StringComparison.Ordinal))
            {
                var id = UsharpRecordJson.Str(record.Body, "id", record.RecordId[AssetPrefix.Length..]);
                var kind = UsharpRecordJson.Str(record.Body, "kind", "texture");
                var src = UsharpRecordJson.Str(record.Body, "src", string.Empty);
                if (kind != "texture" && kind != "decal")
                {
                    diagnostics.Add(Error(file, $"资源 '{id}' 的 kind 非法：{kind}（须 ∈ {{texture,decal}}）"));
                    continue;
                }

                if (src.Length == 0 || System.IO.Path.IsPathRooted(src) || src.Contains(':'))
                {
                    diagnostics.Add(Error(file, $"资源 '{id}' 的 src 必须为载体无关相对路径（禁绝对路径）：'{src}'"));
                    continue;
                }

                var asset = new JsonObject
                {
                    ["id"] = id,
                    ["kind"] = kind,
                    ["src"] = src,
                    ["slice"] = UsharpRecordJson.Str(record.Body, "slice", string.Empty),
                    ["repeat"] = UsharpRecordJson.Str(record.Body, "repeat", "repeat"),
                    ["anchor"] = UsharpRecordJson.Str(record.Body, "anchor", "top-left"),
                };
                AddUnique(assets, id, asset, record, "asset id", diagnostics);
            }
            else if (record.RecordId.StartsWith(CarrierPrefix, StringComparison.Ordinal))
            {
                var id = UsharpRecordJson.Str(record.Body, "id", record.RecordId[CarrierPrefix.Length..]);
                var carrier = new JsonObject
                {
                    ["id"] = id,
                    ["dialect"] = UsharpRecordJson.Str(record.Body, "dialect", string.Empty),
                    ["caps"] = Nested(record.Body, "caps"),
                };
                if (UsharpRecordJson.Has(record.Body, "fulfillment"))
                {
                    carrier["fulfillment"] = Nested(record.Body, "fulfillment");
                }

                AddUnique(carriers, id, carrier, record, "carrier id", diagnostics);
            }
        }

        // 继承图必须先于 token 落地校验：环/超深链不得进入 EffectiveValue 的截断路径。
        foreach (var profileName in profiles.Select(p => p.Key).ToList())
        {
            ValidateProfileInheritance(
                profileName, profiles, profileSources, invalidProfiles, diagnostics);
        }

        // token 值落地（发射期）：层参数换字面值（按 active_profile 档位）；同时把「令牌 → 档位 → 值」发进产物，
        // 运行期切档时由 SurfaceResolver 按当前 Profile 的 ui_skin 重新取值（两档同键两值，载体零分支）。
        var tokenTiers = new JsonObject();
        if (tokens is not null && invalidProfiles.Count == 0)
            ApplyTokens(layers, profiles, settings, tokens, surfaceTokens, tokenTiers, diagnostics, file);

        if (containers.Count == 0)
        {
            diagnostics.Add(Error(file, "表面程序不可产出：缺 [Record] surface_container_*（容器是唯一结构寻址单位）"));
            return new UsharpSurfaceProgramResult(null, null, diagnostics);
        }

        if (mappings.Count == 0)
        {
            diagnostics.Add(Error(file, "表面程序不可产出：缺 [Record] surface_mapping_*（映射是容器与载体的唯一桥）"));
            return new UsharpSurfaceProgramResult(null, null, diagnostics);
        }

        // 容器 → 映射闭合（结构事实，可外部复算）。
        foreach (var pair in containers)
        {
            var node = (JsonObject)pair.Value!;
            var mapping = node["mapping"]?.GetValue<string>() ?? string.Empty;
            if (mapping.Length == 0 || !mappings.ContainsKey(mapping))
            {
                diagnostics.Add(Error(file, $"容器 '{pair.Key}' 的 mapping='{mapping}' 不存在（映射闭合失败）"));
            }
        }

        // 视图 → 容器闭合改为「容器 view 自洽」：视图索引由容器派生，故视图不再单独声明。
        // 判据：每个视图组必须恰有一个 seg 槽根容器（否则该视图只有孤立容器 = 结构不闭合）。
        var viewContainers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var viewRoots = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in containers)
        {
            var node = (JsonObject)pair.Value!;
            var view = node["view"]?.GetValue<string>() ?? string.Empty;
            var owner = node["owner"]?.GetValue<string>() ?? string.Empty;
            var slot = node["slot"]?.GetValue<string>() ?? string.Empty;
            if (view.Length == 0)
            {
                diagnostics.Add(Error(file, $"容器 '{pair.Key}' 缺 view（视图索引无法派生）"));
                continue;
            }

            if (!string.Equals(view, owner, StringComparison.Ordinal))
            {
                diagnostics.Add(Error(file, $"容器 '{pair.Key}' 的 view='{view}' ≠ owner='{owner}'（所有者唯一）"));
                continue;
            }

            if (!viewContainers.TryGetValue(view, out var members))
            {
                members = new List<string>();
                viewContainers[view] = members;
            }

            members.Add(node["key"]?.GetValue<string>() ?? string.Empty);
            if (string.Equals(slot, "seg", StringComparison.Ordinal))
            {
                viewRoots.TryGetValue(view, out var count);
                viewRoots[view] = count + 1;
            }
        }

        foreach (var pair in viewContainers)
        {
            viewRoots.TryGetValue(pair.Key, out var roots);
            if (roots != 1)
            {
                diagnostics.Add(Error(file,
                    $"视图 '{pair.Key}' 的 seg 槽根容器 = {roots}（期望 1；容器集：{string.Join(",", pair.Value)}）"));
            }
        }

        // 外观闭合：层→图元 / 材质→层+fallback / Profile→材质 / 载体 caps 词表（结构事实）。
        var primitiveSet = new HashSet<string>(primitives.Select(p => p?.GetValue<string>() ?? string.Empty), StringComparer.Ordinal);
        foreach (var pair in layers)
        {
            var primitive = ((JsonObject)pair.Value!)["primitive"]?.GetValue<string>() ?? string.Empty;
            if (!primitiveSet.Contains(primitive))
            {
                diagnostics.Add(Error(file, $"层 '{pair.Key}' 的 primitive='{primitive}' 未在图元词表声明"));
            }
        }

        foreach (var pair in materials)
        {
            var node = (JsonObject)pair.Value!;
            foreach (var layerRef in node["layers"]!.AsObject().Select(p => p.Value?.GetValue<string>() ?? string.Empty))
            {
                if (layerRef.Length > 0 && !layers.ContainsKey(layerRef))
                {
                    diagnostics.Add(Error(file, $"材质 '{pair.Key}' 引用了未声明层 '{layerRef}'"));
                }
            }

            var fallback = node["fallback"]?.GetValue<string>() ?? string.Empty;
            if (fallback.Length > 0 && !materials.ContainsKey(fallback))
            {
                diagnostics.Add(Error(file, $"材质 '{pair.Key}' 的 fallback='{fallback}' 未声明"));
            }
        }

        foreach (var pair in profiles)
        {
            var node = (JsonObject)pair.Value!;
            var extends = node["extends"]?.GetValue<string>() ?? string.Empty;
            if (extends.Length > 0 && !profiles.ContainsKey(extends))
            {
                diagnostics.Add(Error(file, $"Profile '{pair.Key}' 的 extends='{extends}' 未声明"));
            }

            foreach (var materialRef in node["materials"]!.AsObject().Select(p => p.Value?.GetValue<string>() ?? string.Empty))
            {
                if (materialRef.Length > 0 && !materials.ContainsKey(materialRef))
                {
                    diagnostics.Add(Error(file, $"Profile '{pair.Key}' 引用了未声明材质 '{materialRef}'"));
                }
            }
        }

        if (settings["active_profile"]?.GetValue<string>() is { Length: > 0 } activeProfile
            && !profiles.ContainsKey(activeProfile))
        {
            diagnostics.Add(Error(file, $"active_profile='{activeProfile}' 未在 profiles 声明（禁悬空默认档）"));
        }

        foreach (var pair in carriers)
        {
            foreach (var cap in ((JsonObject)pair.Value!)["caps"]!.AsObject())
            {
                // 能力键文法：<primitive>（默认绘制通道）或 <channel>_<primitive>（写面细分）。
                var separator = cap.Key.IndexOf('_');
                var channel = separator <= 0 ? "draw" : cap.Key[..separator];
                var primitive = separator <= 0 ? cap.Key : cap.Key[(separator + 1)..];
                if (channel is not ("draw" or "property" or "css" or "text"))
                {
                    diagnostics.Add(Error(file, $"载体 '{pair.Key}' 的 caps 键 '{cap.Key}' 通道前缀 '{channel}' 非法（须 draw/property/css/text）"));
                }

                if (!primitiveSet.Contains(primitive))
                {
                    diagnostics.Add(Error(file, $"载体 '{pair.Key}' 的 caps 键 '{cap.Key}' 不在图元词表"));
                }

                var state = cap.Value?.GetValue<string>() ?? string.Empty;
                if (state != "supported" && state != "supported-opaque" && state != "emulated" && state != "unsupported")
                {
                    diagnostics.Add(Error(file, $"载体 '{pair.Key}' 的 caps['{cap.Key}'] 非法：{state}（须 supported/supported-opaque/emulated/unsupported）"));
                }
            }
        }

        if (diagnostics.Count > 0) return new UsharpSurfaceProgramResult(null, null, diagnostics);

        var body = new JsonObject
        {
            ["schema"] = Schema,
            ["containers"] = containers,
            ["mappings"] = mappings,
            ["appearance"] = new JsonObject
            {
                ["primitives"] = primitives,
                ["states"] = states,
                ["layers"] = layers,
                ["tokens"] = tokenTiers,
                ["materials"] = materials,
                ["profiles"] = profiles,
                ["carriers"] = carriers,
                ["assets"] = assets,
                ["settings"] = settings,
            },
        };

        // provenance 参与正文自哈希：手改 provenance 也会被「自洽」校验发现。
        if (provenance is not null) body.Insert(1, SurfaceProgramProvenance.PropertyName, provenance.ToJson());

        // 自哈希与运行期/门禁共用同一 canonicalizer 口径；provenance 已在正文中，哈希范围不变。
        var (json, hash) = UsharpRecordJson.SealFingerprint(body);
        return new UsharpSurfaceProgramResult(json, hash, diagnostics);
    }

    /// <summary>一层嵌套标量记录 → JSON 对象（params/layers/values/materials/caps）。</summary>
    private static JsonObject Nested(UsharpRecord record, string name)
        => record.TryGet(name, out var value) && value is UsharpRecord nested
            ? UsharpRecordJson.Props(nested)
            : new JsonObject();

    /// <summary>mapping.carriers → { 载体 id: { 属性: 值 } }（properties 归一：element → tag）。</summary>
    private static JsonObject Carriers(UsharpRecord record)
    {
        var node = new JsonObject();
        if (!record.TryGet("carriers", out var value) || value is not UsharpRecord carriers) return node;

        foreach (var pair in carriers.Fields)
        {
            if (pair.Value is not UsharpRecord carrier) continue;
            var props = UsharpRecordJson.Props(carrier);
            if (props.TryGetPropertyValue("element", out var element))
            {
                props.Remove("element");
                props["tag"] = element;
            }

            node[pair.Key] = props;
        }

        return node;
    }

    private static readonly string[] SurfaceRecordPrefixes =
    {
        ContainerPrefix, MappingPrefix, PrimitivePrefix, LayerPrefix, MaterialPrefix,
        ProfilePrefix, CarrierPrefix, StatePrefix, AssetPrefix, SettingPrefix, TokenPrefix,
    };

    private static bool IsSurfaceRecord(string recordId)
        => SurfaceRecordPrefixes.Any(prefix => recordId.StartsWith(prefix, StringComparison.Ordinal));

    private static bool AddUnique(
        JsonObject target, string key, JsonNode? value, UsharpRecordDecl record, string subject,
        List<UsharpDiagnostic> diagnostics)
        => UsharpRecordJson.TryAddUnique(
            target, key, value, record, subject, UsharpCodes.UiDeclarationShapeInvalid, diagnostics);

    /// <summary>继承链最多允许 16 个已解析 Profile；环与超长链均显式报错，禁止静默截断。</summary>
    private static void ValidateProfileInheritance(
        string start,
        JsonObject profiles,
        IReadOnlyDictionary<string, (string File, int Line)> sources,
        HashSet<string> invalid,
        List<UsharpDiagnostic> diagnostics)
    {
        if (invalid.Contains(start)) return;

        var chain = new List<string>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        var current = start;
        while (current.Length > 0)
        {
            // 已确认无效的后缀会让当前链同样无效；根因诊断已在首次发现处报出。
            if (invalid.Contains(current))
            {
                invalid.UnionWith(chain);
                return;
            }

            if (positions.TryGetValue(current, out var cycleStart))
            {
                var cycle = chain.Skip(cycleStart).Append(current);
                AddProfileError(current,
                    $"Profile extends 存在环：{string.Join(" -> ", cycle)}", sources, diagnostics);
                invalid.UnionWith(chain);
                return;
            }

            // 缺失父档由既有“extends 未声明”判据报告，不计入已解析链深度。
            if (profiles[current] is not JsonObject node) return;

            if (chain.Count >= 16)
            {
                AddProfileError(current,
                    $"Profile extends 链超过 16 层（禁止截断）：{string.Join(" -> ", chain)} -> {current}",
                    sources, diagnostics);
                invalid.Add(current);
                invalid.UnionWith(chain);
                return;
            }

            positions.Add(current, chain.Count);
            chain.Add(current);
            current = node["extends"]?.GetValue<string>() ?? string.Empty;
        }
    }

    private static void AddProfileError(
        string profile,
        string message,
        IReadOnlyDictionary<string, (string File, int Line)> sources,
        List<UsharpDiagnostic> diagnostics)
    {
        // 显式目标类型：条件表达式两个分支若元素名不一致，var 会推断为 (string, int) 而丢掉 File/Line。
        (string File, int Line) at = sources.TryGetValue(profile, out var source)
            ? source
            : ("(memory)", 1);
        diagnostics.Add(UsharpDiagnosticFactory.Create(
            UsharpCodes.UiDeclarationShapeInvalid, message, at.File, at.Line));
    }

    private static UsharpDiagnostic Error(string file, string message)
        => UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible, message, file, 1);

    /// <summary>能力词串拆分（逗号/分号/竖线/空白皆可分隔；空串 ⇒ 空序列）。</summary>
    private static IEnumerable<string> SplitWords(string text)
    {
        foreach (var part in text.Split(new[] { ',', ';', '|', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = part.Trim();
            if (word.Length > 0) yield return word;
        }
    }

    /// <summary>参与色值落地的图元（其余图元用 asset / 纯数值）。</summary>
    private static readonly HashSet<string> ColorPrimitives =
        new(StringComparer.Ordinal) { "fill", "gradient", "stroke", "shadow", "innerShadow", "backdrop", "specular" };

    /// <summary>体积列（层表新增两列的唯一读写口径）。</summary>
    private static readonly string[] VolumeColumns = { "depth", "thickness" };

    /// <summary>层参数换字面值 + 色值落地校验 + 「令牌 → 档位 → 值」产出（两档同键两值）。</summary>
    private static void ApplyTokens(
        JsonObject layers,
        JsonObject profiles,
        JsonObject settings,
        SurfaceTokenTable tokens,
        JsonObject surfaceTokens,
        JsonObject tokenTiers,
        List<UsharpDiagnostic> diagnostics,
        string file)
    {
        var profile = settings["active_profile"]?.GetValue<string>();
        var skin = EffectiveValue(profiles, profile, "ui_skin");
        if (!string.IsNullOrWhiteSpace(skin) && !tokens.Skins.ContainsKey(skin!))
        {
            diagnostics.Add(Error(file, $"Profile '{profile}' 的 ui_skin='{skin}' 未在皮肤表声明（禁悬空皮肤）"));
            return;
        }

        // 当前档位 = ui_skin 值；空档位落到 default（内容 token 走皮肤基表）。
        var tier = string.IsNullOrWhiteSpace(skin) ? "default" : skin!;

        // 解析值 = 内容 token（按档位皮肤）+ 表面 token（按同档位取值）。两者共用同一档位键。
        var values = new Dictionary<string, string>(tokens.For(skin), StringComparer.Ordinal);
        foreach (var pair in surfaceTokens)
        {
            if (pair.Value is not JsonObject token) continue;
            values[pair.Key] = TierValue(token, tier);
        }

        foreach (var pair in layers)
        {
            if (pair.Value is not JsonObject layer || layer["params"] is not JsonObject parameters) continue;

            // 层参数保留 token 名（不在发射期落地）：运行期按当前档位取值，切档才能作用到同一份产物。
            var primitive = layer["primitive"]?.GetValue<string>() ?? string.Empty;
            if (!ColorPrimitives.Contains(primitive)) continue;

            var value = parameters["value"]?.GetValue<string>() ?? string.Empty;
            foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (IsLiteralValue(part) || values.ContainsKey(part)) continue;
                diagnostics.Add(Error(file, $"层 '{pair.Key}' 的色值无法落地：{part}（非字面色值且非已声明 token）"));
                break;
            }
        }

        // 产出：每个 token 在各档位的取值。内容 token 取各皮肤解析值；表面 token 取 tiers 覆盖（缺省回 value）。
        var tiers = new List<string>(tokens.Skins.Keys) { "default" };
        foreach (var pair in tokens.Base)
        {
            var map = new JsonObject();
            foreach (var candidate in tiers)
            {
                var perSkin = tokens.For(candidate == "default" ? null : candidate);
                map[candidate] = perSkin.TryGetValue(pair.Key, out var text) ? text : pair.Value;
            }

            tokenTiers[pair.Key] = map;
        }

        foreach (var pair in surfaceTokens)
        {
            if (pair.Value is not JsonObject token) continue;
            var map = new JsonObject { ["default"] = token["value"]?.GetValue<string>() ?? string.Empty };
            if (token["tiers"] is JsonObject declared)
            {
                foreach (var entry in declared) map[entry.Key] = entry.Value?.GetValue<string>() ?? string.Empty;
            }

            tokenTiers[pair.Key] = map;
        }
    }

    /// <summary>取某档位的表面 token 值（无该档位 → 缺省 value；缺省也空 → 任一档位值）。</summary>
    private static string TierValue(JsonObject token, string tier)
    {
        if (token["tiers"] is JsonObject declared && declared[tier]?.GetValue<string>() is { Length: > 0 } exact) return exact;
        if (token["value"]?.GetValue<string>() is { Length: > 0 } fallback) return fallback;
        if (token["tiers"] is JsonObject any)
        {
            foreach (var entry in any)
            {
                if (entry.Value?.GetValue<string>() is { Length: > 0 } text) return text;
            }
        }

        return string.Empty;
    }

    /// <summary>档位值沿 <c>extends</c> 链合并（父先子后；子覆盖父）。调用前已完成环/深度校验。</summary>
    private static string? EffectiveValue(JsonObject profiles, string? profileName, string key)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return null;

        var chain = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? current = profileName;
        while (!string.IsNullOrWhiteSpace(current) && visited.Add(current))
        {
            if (profiles[current] is not JsonObject node) break;
            chain.Add(current);
            current = node["extends"]?.GetValue<string>();
        }

        for (var i = chain.Count - 1; i >= 0; i--)
        {
            if (profiles[chain[i]] is JsonObject node
                && node["values"] is JsonObject values
                && values[key]?.GetValue<string>() is { Length: > 0 } value)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>字面值判定（#hex / 数值 / 非标识符形态如 rgb(...)；不承担色名解析）。</summary>
    private static bool IsLiteralValue(string text)
    {
        if (text.Length == 0) return false;
        if (text[0] == '#')
        {
            return text.Length is 4 or 7 or 9 && text.Skip(1).All(Uri.IsHexDigit);
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return true;
        return !IsIdentifier(text);
    }

    private static bool IsIdentifier(string text)
        => (char.IsLetter(text[0]) || text[0] == '_')
           && text.All(c => char.IsLetterOrDigit(c) || c == '_');

    /// <summary>层 z（发 JSON 数字：读取侧按数字解析层序）。</summary>
    private static JsonNode LayerZ(
        UsharpRecord record, List<UsharpDiagnostic> diagnostics, string file, string name)
    {
        var raw = UsharpRecordJson.Str(record, "z", "0");
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var z))
        {
            return JsonValue.Create(z)!;
        }

        diagnostics.Add(Error(file, $"层 '{name}' 的 z 非法：{raw}（须整数）"));
        return JsonValue.Create(0)!;
    }

    /// <summary>
    /// 层体积列（<c>depth</c> / <c>thickness</c>）：**显式声明才发**。
    /// <para>未声明 = Unknown（该层是否参与体积求值未知）；显式 0 = 零厚度薄片（NotApplicable，与现状逐像素等价）。
    /// 两者必须是产物里的两个不同事实，故不补缺省值。取值原样发字符串：深度是抽象单位，转 double 会引入格式漂移。</para>
    /// </summary>
    private static void LayerVolume(
        JsonObject layer, UsharpRecord record, List<UsharpDiagnostic> diagnostics, string file, string name)
    {
        foreach (var column in VolumeColumns)
        {
            if (!UsharpRecordJson.Has(record, column)) continue;

            var raw = UsharpRecordJson.Str(record, column, string.Empty).Trim();
            if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
            {
                diagnostics.Add(Error(file, $"层 '{name}' 的 {column} 非法：'{raw}'（须非负十进制）"));
                continue;
            }

            layer[column] = raw;
        }
    }
}
