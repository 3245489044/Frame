#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Card.Contract.Plan;
using Card.Contract.Ports;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 用户态选择（唯一用户态载体；替代 <c>ui-layout-state.json</c> 的 profile/overrides 多处读取）。
/// </summary>
/// <param name="Profile">用户选择的档位（null/空 ⇒ 用声明默认值）。</param>
/// <param name="Overrides">用户态覆盖（键 → 值）。</param>
public sealed record UiUserSelection(string? Profile, IReadOnlyDictionary<string, string> Overrides)
{
    /// <summary>空选择（无用户覆盖）。</summary>
    public static UiUserSelection Empty { get; } = new(null, new Dictionary<string, string>(StringComparer.Ordinal));
}

/// <summary>
/// 入口登记的未迁移事实（可见化债务；禁静默省略）。
/// </summary>
/// <param name="Fact">事实键（如 <c>slots.matrix-source</c>）。</param>
/// <param name="Reason">未迁移原因（必须可复核）。</param>
/// <param name="Gate">处置（pending / block）。</param>
public sealed record UiKnownMissing(string Fact, string Reason, string Gate);

/// <summary>
/// 声明快照（<b>唯一</b>运行期读盘结果）：全部 UI 事实的只读视图。
/// <para>纪律：除 <see cref="UiDeclarationLoader"/> 外任何类不得自行读 <c>ui.generated.json</c>；
/// 任何类不得持有自己的 profile / composed / slot 表（14 号方案 §5.3）。</para>
/// </summary>
/// <param name="Schema">产物 schema（必须为 <see cref="ExpectedSchema"/>）。</param>
/// <param name="Fingerprint">内容指纹（= 入口 + 分节合成）。</param>
/// <param name="GeneratedFrom">入口相对路径。</param>
/// <param name="EntryFingerprint">入口文件自身指纹。</param>
/// <param name="Pipeline">呈现管线声明（auto / composed / legacy …）。</param>
/// <param name="RoleSlots">角色 → 材质槽（声明事实）。</param>
/// <param name="Slots">声明登记的材质槽（去重）。</param>
/// <param name="Tokens">令牌名。</param>
/// <param name="Materials">材质名。</param>
/// <param name="Profiles">档位名。</param>
/// <param name="Carriers">载体名。</param>
/// <param name="SlotRows">槽行（@slot 直投影；root/nested 已展开）。</param>
/// <param name="KnownMissing">未迁移事实（可见化）。</param>
/// <param name="Includes">参与指纹的分节路径。</param>
public sealed record UiDeclarationSnapshot(
    string Schema,
    string Fingerprint,
    string GeneratedFrom,
    string EntryFingerprint,
    IReadOnlyDictionary<string, string> Pipeline,
    IReadOnlyDictionary<string, string> RoleSlots,
    IReadOnlyList<string> Slots,
    IReadOnlyList<string> Tokens,
    IReadOnlyList<string> Materials,
    IReadOnlyList<string> Profiles,
    IReadOnlyList<string> Carriers,
    IReadOnlyList<UiSlotRow> SlotRows,
    IReadOnlyList<UiKnownMissing> KnownMissing,
    IReadOnlyList<string> Includes)
{
    /// <summary>唯一受支持 schema。</summary>
    public const string ExpectedSchema = "ui-declaration-v2";

    /// <summary>未装载占位（显式空，不冒充事实）。</summary>
    public static UiDeclarationSnapshot Empty { get; } = new(
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, string>(StringComparer.Ordinal),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<UiSlotRow>(),
        Array.Empty<UiKnownMissing>(),
        Array.Empty<string>());

    /// <summary>
    /// 取管线声明值（缺键 ⇒ 显式 fallback；调用方必须给出可与「未声明」区分的 fallback）。
    /// </summary>
    /// <param name="key">声明键（如 <c>presentModel</c>）。</param>
    /// <param name="fallback">缺键返回的显式常量。</param>
    public string PipelineValue(string key, string fallback)
    {
        // 加载期已归一到 canonical；这里再归一一次，覆盖调用方传入 snake_case 别名的场景。
        var canonical = UiPipelineVocabulary.Canonicalize(key);
        return Pipeline.TryGetValue(canonical, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;
    }
}

/// <summary>
/// 声明装载器（<b>唯一</b>读盘点）：读 <c>Config\ui\dist\ui.generated.json</c> → <see cref="UiDeclarationSnapshot"/>。
/// <para>失败姿态 = fail-fast（throw），禁静默降级成空快照：schema 不符 / 指纹缺失 / 文件不在位
/// 各自有可指认原因码，便于把「没生效」与「没读到」区分开（14 号方案 §5.3）。</para>
/// </summary>
public static class UiDeclarationLoader
{
    /// <summary>产物相对仓库根的标准落点。</summary>
    /// <param name="repoRoot">仓库根。</param>
    public static string DefaultPath(string repoRoot)
        => Path.Combine(repoRoot ?? throw new ArgumentNullException(nameof(repoRoot)), "Config", "ui", "dist", "ui.generated.json");

    /// <summary>
    /// 读盘并构造快照（唯一实现；调用方不得自行读 <c>ui.generated.json</c>）。
    /// </summary>
    /// <param name="generatedJsonPath">产物绝对路径。</param>
    public static UiDeclarationSnapshot Load(string generatedJsonPath)
    {
        if (string.IsNullOrWhiteSpace(generatedJsonPath))
        {
            throw new ArgumentException("ui-declaration-path-empty", nameof(generatedJsonPath));
        }

        if (!File.Exists(generatedJsonPath))
        {
            throw new FileNotFoundException($"ui-declaration-missing: {generatedJsonPath}", generatedJsonPath);
        }

        using var stream = File.OpenRead(generatedJsonPath);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;

        var schema = ReadString(root, "schema");
        if (!string.Equals(schema, UiDeclarationSnapshot.ExpectedSchema, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"ui-declaration-schema-mismatch: '{schema}'（期望 '{UiDeclarationSnapshot.ExpectedSchema}'）");
        }

        var fingerprint = ReadString(root, "fingerprint");
        if (string.IsNullOrWhiteSpace(fingerprint))
        {
            throw new InvalidOperationException("ui-declaration-fingerprint-missing（产物不可用于指纹对账）");
        }

        var derived = root.TryGetProperty("derived", out var derivedElement) ? derivedElement : default;

        return new UiDeclarationSnapshot(
            schema,
            fingerprint,
            ReadString(root, "generatedFrom"),
            ReadString(root, "entryFingerprint"),
            NormalizePipeline(ReadStringMap(root, "pipeline")),
            ReadStringMap(derived, "roleSlots"),
            ReadStringArray(derived, "slots"),
            ReadStringArray(derived, "tokens"),
            ReadStringArray(derived, "materials"),
            ReadStringArray(derived, "profiles"),
            ReadStringArray(derived, "carriers"),
            ReadSlotRows(derived),
            ReadKnownMissing(root),
            ReadIncludePaths(root));
    }

    private static string ReadString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(name, out var property)
           && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static IReadOnlyDictionary<string, string> ReadStringMap(JsonElement element, string name)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(name, out var map)
            || map.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var property in map.EnumerateObject())
        {
            result[property.Name] = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString() ?? string.Empty
                : property.Value.ToString();
        }

        return result;
    }

    /// <summary>
    /// 管线键归一 + 未知键拒绝：camelCase/snake_case 由 <see cref="UiPipelineVocabulary"/> 统一，
    /// 拼错键名不再静默落 fallback（构建期/加载期即红）。
    /// </summary>
    private static IReadOnlyDictionary<string, string> NormalizePipeline(IReadOnlyDictionary<string, string> raw)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in raw)
        {
            if (UiPipelineVocabulary.IsIgnored(pair.Key))
            {
                continue;
            }

            var canonical = UiPipelineVocabulary.Canonicalize(pair.Key);
            if (!UiPipelineVocabulary.IsKnown(canonical))
            {
                throw new InvalidOperationException(
                    $"ui-declaration-pipeline-key-unknown: '{pair.Key}'（不在管线键词表；写错键名会静默兜底，已在加载期拒绝）");
            }

            if (result.TryGetValue(canonical, out var existing)
                && !string.Equals(existing, pair.Value, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"ui-declaration-pipeline-key-duplicate: '{pair.Key}' 已归一到 '{canonical}' 且值冲突");
            }

            result[canonical] = pair.Value;
        }

        return result;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(name, out var array)
            || array.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return array.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString() ?? string.Empty)
            .Where(value => value.Length > 0)
            .ToArray();
    }

    private static IReadOnlyList<UiSlotRow> ReadSlotRows(JsonElement derived)
    {
        if (derived.ValueKind != JsonValueKind.Object
            || !derived.TryGetProperty("slotRows", out var rows)
            || rows.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<UiSlotRow>();
        }

        var items = new List<UiSlotRow>();
        foreach (var row in rows.EnumerateArray())
        {
            var slot = ReadString(row, "slot");
            if (string.IsNullOrWhiteSpace(slot)) continue;
            items.Add(new UiSlotRow(
                slot,
                ReadString(row, "tier"),
                ReadString(row, "role"),
                ReadString(row, "edge"),
                ReadString(row, "render"),
                ReadString(row, "surface")));
        }

        return items.ToArray();
    }

    private static IReadOnlyList<string> ReadIncludePaths(JsonElement root)
    {
        if (!root.TryGetProperty("bundle", out var bundle)
            || !bundle.TryGetProperty("includes", out var includes)
            || includes.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var paths = new List<string>();
        foreach (var item in includes.EnumerateArray())
        {
            var path = ReadString(item, "path");
            if (!string.IsNullOrWhiteSpace(path)) paths.Add(path);
        }

        return paths.ToArray();
    }

    private static IReadOnlyList<UiKnownMissing> ReadKnownMissing(JsonElement root)
    {
        if (!root.TryGetProperty("knownMissing", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<UiKnownMissing>();
        }

        var items = new List<UiKnownMissing>();
        foreach (var item in array.EnumerateArray())
        {
            items.Add(new UiKnownMissing(
                ReadString(item, "fact"),
                ReadString(item, "reason"),
                ReadString(item, "gate")));
        }

        return items.ToArray();
    }
}

/// <summary>
/// 渲染计划工厂（<b>唯一</b>裁决点）：声明 × 宿主事实 × 用户态 ⇒ <see cref="UiRenderPlan"/>。
/// <para>裁决规则表（14 号方案 §5.4），其余消费方只读结果，禁自行再判 <c>composed</c>：</para>
/// <list type="bullet">
/// <item>声明 <c>composed</c> ⇒ Composed（声明方为权威；宿主不满足时由门禁判红，不静默降级）。</item>
/// <item>声明 <c>legacy</c> ⇒ Legacy。</item>
/// <item>声明 <c>auto</c> ⇒ 宿主声明合成 ∧ 背板 supported|emulated ∧ 体积可用 ⇒ Composed，否则 Legacy。</item>
/// </list>
/// </summary>
public static class UiRenderPlanFactory
{
    /// <summary>槽计划来源说明（M2 未迁移期的显式可见化；空清单必须能解释）。</summary>
    public const string SlotsSourceUntilMatrixMigrated =
        "declaration.roleSlots（槽矩阵 M2 未迁移：SurfaceNodeMatrix 仍为唯一裁决）";

    /// <summary>
    /// 构造唯一渲染计划。
    /// </summary>
    /// <param name="snapshot">声明快照（须由 <see cref="UiDeclarationLoader"/> 产出）。</param>
    /// <param name="host">宿主事实。</param>
    /// <param name="selection">用户态选择（null ⇒ 无覆盖）。</param>
    public static UiRenderPlan Build(UiDeclarationSnapshot snapshot, HostEvidence host, UiUserSelection? selection = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var declaredPresentModel = snapshot.PipelineValue("presentModel", "auto");
        var declaredPageFieldSource = snapshot.PipelineValue("pageFieldSource", "matrix-base");
        var presentModel = ResolvePresentModel(declaredPresentModel, host);
        var backdrop = ResolveBackdrop(declaredPageFieldSource, host);
        var evalTier = ResolveEvalTier(snapshot.PipelineValue("evalTierMax", EvalTierComposite), host);

        var pipeline = new UiPipelinePlan(
            declaredPresentModel,
            declaredPageFieldSource,
            ParseBool(snapshot, "produceVolumes", true),
            ParseBool(snapshot, "writeSideband", true),
            ParseBool(snapshot, "paintFreeRequired", true),
            presentModel,
            backdrop,
            evalTier,
            ParseAlpha(snapshot, "alpha.composed"),
            ParseAlpha(snapshot, "alpha.legacy"),
            ParseAlpha(snapshot, "alpha.property"));

        var profile = selection?.Profile;
        if (string.IsNullOrWhiteSpace(profile))
        {
            profile = snapshot.PipelineValue("active_profile", string.Empty);
        }

        // 槽计划：声明行全量投影（root + nested 两键；消费方按 Tier 选择）；alpha 由唯一规则表给出。
        var slots = new List<UiSlotPlan>();
        foreach (var row in snapshot.SlotRows)
        {
            slots.Add(new UiSlotPlan(
                row.Slot,
                row.Tier,
                row.Role,
                row.EdgeOwner,
                row.RenderOwner,
                row.Surface,
                UiRenderPlan.ResolveAlphaPolicy(pipeline, row.RenderOwner)));
        }

        return new UiRenderPlan(
            profile ?? string.Empty,
            snapshot.Fingerprint,
            pipeline,
            slots.ToArray(),
            snapshot.RoleSlots,
            slots.Count > 0 ? "declaration.slotRows" : SlotsSourceUntilMatrixMigrated);
    }

    /// <summary>
    /// 呈现模型唯一裁决（声明 auto 时才用宿主事实；显式声明不被宿主覆盖）。
    /// </summary>
    /// <param name="declared">声明值（auto / composed / legacy）。</param>
    /// <param name="host">宿主事实。</param>
    public static UiPresentModel ResolvePresentModel(string declared, HostEvidence host)
    {
        if (string.Equals(declared, "composed", StringComparison.OrdinalIgnoreCase)) return UiPresentModel.Composed;
        if (string.Equals(declared, "legacy", StringComparison.OrdinalIgnoreCase)) return UiPresentModel.Legacy;

        var canCompose = host.DeclaresComposition && (host.BackdropSupported || host.BackdropEmulated) && host.VolumeAvailable;
        return canCompose ? UiPresentModel.Composed : UiPresentModel.Legacy;
    }

    /// <summary>
    /// 背板来源唯一裁决：声明 pagefield/wallpaper ⇒ PageField；否则 supported ⇒ MatrixBase、emulated ⇒ PageField、其余 ⇒ Uniform。
    /// </summary>
    /// <param name="declaredPageFieldSource">声明值。</param>
    /// <param name="host">宿主事实。</param>
    public static UiBackdropSource ResolveBackdrop(string declaredPageFieldSource, HostEvidence host)
    {
        if (string.Equals(declaredPageFieldSource, "pagefield", StringComparison.OrdinalIgnoreCase)
            || string.Equals(declaredPageFieldSource, "wallpaper", StringComparison.OrdinalIgnoreCase))
        {
            return UiBackdropSource.PageField;
        }

        if (host.BackdropSupported) return UiBackdropSource.MatrixBase;
        if (host.BackdropEmulated) return UiBackdropSource.PageField;
        return UiBackdropSource.Uniform;
    }

    /// <summary>声明缺 <c>evalTierMax</c> 时的过渡值（Frame 链在 P0.1 合并前仍产旧 schema；R3 批删除本常量）。</summary>
    private const string EvalTierComposite = "composite";

    /// <summary>
    /// 整屏求值档唯一裁决（声明上限 × 宿主能力取小）；与 Card 侧同一条 <see cref="UiEvalTierPolicy"/>。
    /// </summary>
    /// <param name="declared">声明词（pagefield / baked-faces / composite）。</param>
    /// <param name="host">宿主事实。</param>
    public static UiEvalTier ResolveEvalTier(string declared, HostEvidence host)
        => UiEvalTierPolicy.Min(ParseEvalTier(declared), host.EvalTierCapability);

    private static UiEvalTier ParseEvalTier(string declared)
        => declared.Trim().ToLowerInvariant() switch
        {
            "composite" => UiEvalTier.Composite,
            "baked-faces" => UiEvalTier.BakedFaces,
            _ => UiEvalTier.PageField,
        };

    private static bool ParseBool(UiDeclarationSnapshot snapshot, string key, bool fallback)
    {
        var raw = snapshot.PipelineValue(key, string.Empty);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) || raw == "1";
    }

    /// <summary>
    /// 透明度策略解析（声明词表 = structural / opaque，唯一解析点 = <see cref="UiAlphaPolicyWords"/>）。
    /// <para>缺键或值域外 ⇒ <b>fail-fast</b>（ERR-5）：声明删键时不允许运行期静默回落成另一套语义；
    /// 门禁 UB11 同时判「键存在 ∧ 值域合法」，两侧同口径。</para>
    /// </summary>
    /// <exception cref="InvalidOperationException">声明缺键或取值不在词表内。</exception>
    private static UiAlphaPolicy ParseAlpha(UiDeclarationSnapshot snapshot, string key)
    {
        var raw = snapshot.PipelineValue(key, string.Empty).Trim().ToLowerInvariant();
        return UiAlphaPolicyWords.TryParse(raw, out var policy)
            ? policy
            : throw new InvalidOperationException(
                $"ui-declaration-alpha-invalid: '{key}'='{raw}'（词表 {UiAlphaPolicyWords.Structural}"
                + $"|{UiAlphaPolicyWords.Opaque}；缺键即声明不合格）");
    }
}
