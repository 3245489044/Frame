#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 事实来源编号（与 01 表 B 的 <c>Sxx</c> 同号；只标来源，不标优先级）。
/// </summary>
public static class StyleFactSources
{
    /// <summary>appearance.ushar 的 <c>surface_token_*</c>。</summary>
    public const string SurfaceToken = "S01";

    /// <summary>appearance.ushar 的层 / 材质。</summary>
    public const string SurfaceMaterial = "S02";

    /// <summary>appearance.ushar 的外观档（extends / values / materials）。</summary>
    public const string SurfaceProfile = "S03";

    /// <summary>appearance.ushar 的载体能力。</summary>
    public const string SurfaceCarrier = "S04";

    /// <summary>ui.ushar 的 <c>ui_token_*</c> / <c>ui_skin_*</c>。</summary>
    public const string UiToken = "S08";
}

/// <summary>一条规范事实：同一「槽 × 档 × 事实」在某一来源里的现值。</summary>
/// <param name="Slot">槽（token / 材质槽 / <c>carrier:&lt;id&gt;</c> / profile）。</param>
/// <param name="Tier">档位（与档无关的事实记 <see cref="StyleFactView.AllTiers"/>）。</param>
/// <param name="Field">规范事实键（已登记角色用角色名，其余用声明原名）。</param>
/// <param name="Value">现值（单位less，原样声明值）。</param>
/// <param name="Source">来源编号（S01/S02/S03/S04/S08）。</param>
/// <param name="Origin">声明内原名（令牌名 / 材质名 / 档名）。</param>
public sealed record StyleFact(string Slot, string Tier, string Field, string Value, string Source, string Origin);

/// <summary>同一事实在一档内的两来源取值（<see cref="Matches"/> = 逐字相等）。</summary>
/// <param name="Tier">档位。</param>
/// <param name="UiValue">S08 侧取值。</param>
/// <param name="SurfaceValue">S01 侧取值。</param>
public sealed record StyleFactTierValue(string Tier, string UiValue, string SurfaceValue)
{
    /// <summary>两侧取值是否逐字相等（空串同样是值，不做缺省补齐）。</summary>
    public bool Matches => string.Equals(UiValue, SurfaceValue, StringComparison.Ordinal);
}

/// <summary>差异账条目：同一事实存在两个写者（值相同也算双写）。</summary>
/// <param name="Fact">规范事实键（= <see cref="TokenRoles"/> 的角色名）。</param>
/// <param name="UiToken">S08 侧令牌名。</param>
/// <param name="SurfaceToken">S01 侧令牌名。</param>
/// <param name="Tiers">两侧都能取到值的档位及取值。</param>
public sealed record StyleFactDiff(string Fact, string UiToken, string SurfaceToken, IReadOnlyList<StyleFactTierValue> Tiers)
{
    /// <summary>取值不一致的档位（有序）。</summary>
    public IReadOnlyList<string> MismatchedTiers
        => Tiers.Where(tier => !tier.Matches).Select(tier => tier.Tier).ToArray();
}

/// <summary>01 §4 表 B 已确认的重叠组（B0 只列出，不裁决、不改值）。</summary>
/// <param name="Id">01 的编号对（左↔右）。</param>
/// <param name="Left">左来源编号。</param>
/// <param name="Right">右来源编号。</param>
/// <param name="Observation">B0 的观测方式。</param>
/// <param name="Note">重叠内容（按 01 正文）。</param>
public sealed record StyleOverlap(string Id, string Left, string Right, string Observation, string Note);

/// <summary>
/// B0 只读事实视图：把 S01/S02/S03/S08 投影成「槽 × 档 × 事实」规范表，并输出双写事实的差异账。
/// <para>
/// 纪律：不写、不缓存、无生产调用方；取值只经现有解析点（<see cref="UiDeclaration.Resolve"/> /
/// <see cref="SurfaceResolver.TokensForSkin"/>），不另起第二套解档逻辑。
/// </para>
/// </summary>
public sealed class StyleFactView
{
    /// <summary>与档位无关的事实所用档位标记。</summary>
    public const string AllTiers = "*";

    private static readonly IReadOnlyList<StyleOverlap> OverlapRegistry = new[]
    {
        new StyleOverlap("S01↔S08", StyleFactSources.SurfaceToken, StyleFactSources.UiToken, "computed",
            "page.background / radius.control：TokenRoles.Pairs 已登记的同义对"),
        new StyleOverlap("S02↔S16", StyleFactSources.SurfaceMaterial, "S16", "listed",
            "材质槽 vs 控件族：S16 是 SurfaceControlFamily 代码表，无声明面可逐值对照"),
        new StyleOverlap("S03↔S08", StyleFactSources.SurfaceProfile, StyleFactSources.UiToken, "existence-checked",
            "SurfaceProfile.values.ui_skin ↔ UiSkin：同名档必须两侧都存在"),
        new StyleOverlap("S04↔S11", StyleFactSources.SurfaceCarrier, "S11", "listed",
            "caps 声明 vs SurfaceResolver 能力摘要（派生物，B0 不反算）"),
        new StyleOverlap("S05↔S16", "S05", "S16", "listed",
            "role_*_slot 声明 vs 族表兜底（代码兜底无声明面）"),
        new StyleOverlap("S06↔S16", "S06", "S16", "listed",
            "容器结构（HTML）vs 控件类型结构（WinForms）"),
    };

    private StyleFactView(
        IReadOnlyList<StyleFact> facts,
        IReadOnlyList<StyleFactDiff> diffs,
        IReadOnlyList<string> tiers,
        IReadOnlyList<string> diagnostics)
    {
        Facts = facts;
        Diffs = diffs;
        Tiers = tiers;
        Diagnostics = diagnostics;
    }

    /// <summary>全部规范事实（按槽 / 事实 / 档 / 来源有序）。</summary>
    public IReadOnlyList<StyleFact> Facts { get; }

    /// <summary>差异账：双写事实逐条（条目数即棘轮计数面）。</summary>
    public IReadOnlyList<StyleFactDiff> Diffs { get; }

    /// <summary>参与投影的档位（有序；来源 = S03 的 <c>values.ui_skin</c>）。</summary>
    public IReadOnlyList<string> Tiers { get; }

    /// <summary>投影期可见诊断（缺档 / 缺声明 / 双写未就绪，禁静默）。</summary>
    public IReadOnlyList<string> Diagnostics { get; }

    /// <summary>01 表 B 已确认的 6 组重叠（只读登记表）。</summary>
    public static IReadOnlyList<StyleOverlap> Overlaps => OverlapRegistry;

    /// <summary>纯投影：读两份已解析声明 → 事实表 + 差异账（零 I/O、零写）。</summary>
    /// <param name="ui">UI 声明（S08）。</param>
    /// <param name="surface">表面程序（S01/S02/S03/S04）。</param>
    public static StyleFactView Project(UiDeclaration ui, SurfaceProgramDeclaration surface)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(surface);

        var diagnostics = new List<string>();
        var tiers = TiersOf(ui, surface, diagnostics);
        var uiByTier = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        var surfaceByTier = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var tier in tiers)
        {
            if (ui.SkinNames.Contains(tier)) uiByTier[tier] = ui.Resolve(tier).Tokens;
            surfaceByTier[tier] = SurfaceResolver.TokensForSkin(surface, tier);
        }

        var facts = new List<StyleFact>();
        AddTokenFacts(ui, surface, tiers, uiByTier, surfaceByTier, facts);
        AddProfileFacts(surface, facts, diagnostics);
        AddMaterialFacts(surface, facts, diagnostics);
        AddCarrierFacts(surface, facts);

        var diffs = BuildDiffs(ui, surface, tiers, uiByTier, surfaceByTier, diagnostics);

        facts.Sort(CompareFacts);
        diffs.Sort((left, right) => string.CompareOrdinal(left.Fact, right.Fact));
        return new StyleFactView(facts, diffs, tiers, diagnostics);
    }

    /// <summary>可复算文本报告（有序输出；<paramref name="includeFacts"/> = 是否逐条展开事实表）。</summary>
    /// <param name="includeFacts">是否输出全部事实行。</param>
    public string Dump(bool includeFacts = false)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# StyleFactView（B0 · 只读事实视图 + 差异账）");
        builder.AppendLine($"tiers={string.Join(",", Tiers)} facts={Facts.Count} diffs={Diffs.Count} overlaps={Overlaps.Count}");
        builder.AppendLine("[facts] " + string.Join(" ", Facts
            .GroupBy(fact => fact.Source, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => group.Key + "=" + group.Count())));
        foreach (var overlap in Overlaps)
        {
            builder.AppendLine($"[overlap] {overlap.Id} {overlap.Observation} · {overlap.Note}");
        }

        foreach (var diff in Diffs)
        {
            builder.AppendLine($"[diff] {diff.Fact} ui={diff.UiToken} surface={diff.SurfaceToken} mismatch={string.Join(",", diff.MismatchedTiers)}");
            foreach (var tier in diff.Tiers)
            {
                builder.AppendLine($"  {tier.Tier}: {tier.UiValue} | {tier.SurfaceValue}{(tier.Matches ? string.Empty : "  *")}");
            }
        }

        foreach (var diagnostic in Diagnostics)
        {
            builder.AppendLine($"[diag] {diagnostic}");
        }

        if (!includeFacts) return builder.ToString();
        foreach (var fact in Facts)
        {
            builder.AppendLine($"[fact] {fact.Source} {fact.Slot} {fact.Tier} {fact.Field} = {fact.Value} ({fact.Origin})");
        }

        return builder.ToString();
    }

    private static IReadOnlyList<string> TiersOf(
        UiDeclaration ui, SurfaceProgramDeclaration surface, List<string> diagnostics)
    {
        var tiers = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var profileId in surface.Profiles.Keys)
        {
            var profile = surface.EffectiveProfile(profileId);
            if (profile is null) continue;
            if (profile.Values.TryGetValue("ui_skin", out var skin) && skin.Length > 0) tiers.Add(skin);
        }

        if (tiers.Count == 0)
        {
            // 表面档缺失时只投影组件侧；这是可见降级，不是「两侧同档」。
            foreach (var skin in ui.SkinNames) tiers.Add(skin);
            diagnostics.Add("stylefact-tiers-from-ui-only");
        }

        foreach (var tier in tiers)
        {
            if (!ui.SkinNames.Contains(tier)) diagnostics.Add($"stylefact-tier-without-ui-skin:{tier}");
        }

        return tiers.ToArray();
    }

    private static void AddTokenFacts(
        UiDeclaration ui,
        SurfaceProgramDeclaration surface,
        IReadOnlyList<string> tiers,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> uiByTier,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> surfaceByTier,
        List<StyleFact> facts)
    {
        var canonical = CanonicalFields();
        var uiTokens = ui.TokenSpecs.Select(token => token.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var surfaceTokens = surface.Tokens.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray();

        foreach (var tier in tiers)
        {
            if (uiByTier.TryGetValue(tier, out var uiValues))
            {
                foreach (var name in uiTokens)
                {
                    var value = uiValues.TryGetValue(name, out var resolved) ? resolved : string.Empty;
                    facts.Add(new StyleFact("token", tier, FieldOf(canonical, name), value,
                        StyleFactSources.UiToken, name));
                }
            }

            var surfaceValues = surfaceByTier[tier];
            foreach (var name in surfaceTokens)
            {
                var value = surfaceValues.TryGetValue(name, out var resolved) ? resolved : string.Empty;
                facts.Add(new StyleFact("token", tier, FieldOf(canonical, name), value,
                    StyleFactSources.SurfaceToken, name));
            }
        }
    }

    private static void AddProfileFacts(
        SurfaceProgramDeclaration surface, List<StyleFact> facts, List<string> diagnostics)
    {
        foreach (var profileId in surface.Profiles.Keys.OrderBy(name => name, StringComparer.Ordinal))
        {
            var profile = surface.EffectiveProfile(profileId);
            if (profile is null)
            {
                diagnostics.Add($"stylefact-profile-missing:{profileId}");
                continue;
            }

            var skin = profile.Values.TryGetValue("ui_skin", out var declared) ? declared : string.Empty;
            var tier = skin.Length > 0 ? skin : profileId;
            if (!profile.RequiresDeclared) diagnostics.Add($"stylefact-requires-undeclared:{profileId}");

            facts.Add(new StyleFact("profile", tier, "profile.requires", profile.Requires,
                StyleFactSources.SurfaceProfile, profileId));
            if (skin.Length > 0)
            {
                facts.Add(new StyleFact("profile", tier, "profile.skin", skin,
                    StyleFactSources.SurfaceProfile, profileId));
            }

            foreach (var slot in profile.Materials.Keys.OrderBy(name => name, StringComparer.Ordinal))
            {
                facts.Add(new StyleFact(slot, tier, "material." + slot, profile.Materials[slot],
                    StyleFactSources.SurfaceProfile, profileId));
            }
        }
    }

    private static void AddMaterialFacts(
        SurfaceProgramDeclaration surface, List<StyleFact> facts, List<string> diagnostics)
    {
        foreach (var name in surface.Materials.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            var material = surface.Materials[name];
            if (!material.DecorDeclared) diagnostics.Add($"stylefact-decor-undeclared:{name}");

            facts.Add(new StyleFact("material", AllTiers, "material." + name + ".fallback",
                material.Fallback, StyleFactSources.SurfaceMaterial, name));
            facts.Add(new StyleFact("material", AllTiers, "material." + name + ".decor",
                material.Decor, StyleFactSources.SurfaceMaterial, name));
            facts.Add(new StyleFact("material", AllTiers, "material." + name + ".overlap",
                material.Overlap, StyleFactSources.SurfaceMaterial, name));

            foreach (var slot in material.Layers.Keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                facts.Add(new StyleFact("material:" + name, AllTiers, "material." + name + ".layer." + slot,
                    material.Layers[slot], StyleFactSources.SurfaceMaterial, name));
            }
        }

        foreach (var name in surface.Layers.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            var layer = surface.Layers[name];
            facts.Add(new StyleFact("layer:" + name, AllTiers, "layer." + name + ".primitive",
                layer.Primitive, StyleFactSources.SurfaceMaterial, name));
            facts.Add(new StyleFact("layer:" + name, AllTiers, "layer." + name + ".z",
                layer.Z.ToString(CultureInfo.InvariantCulture), StyleFactSources.SurfaceMaterial, name));
            facts.Add(new StyleFact("layer:" + name, AllTiers, "layer." + name + ".depth",
                layer.Depth, StyleFactSources.SurfaceMaterial, name));
            facts.Add(new StyleFact("layer:" + name, AllTiers, "layer." + name + ".thickness",
                layer.Thickness, StyleFactSources.SurfaceMaterial, name));
        }
    }

    private static void AddCarrierFacts(SurfaceProgramDeclaration surface, List<StyleFact> facts)
    {
        foreach (var carrierId in surface.Carriers.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            var carrier = surface.Carriers[carrierId];
            facts.Add(new StyleFact("carrier:" + carrierId, AllTiers, "caps." + carrierId + ".dialect",
                carrier.Dialect, StyleFactSources.SurfaceCarrier, carrierId));

            foreach (var cap in carrier.Caps.Keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                facts.Add(new StyleFact("carrier:" + carrierId, AllTiers, "caps." + carrierId + "." + cap,
                    carrier.Caps[cap], StyleFactSources.SurfaceCarrier, carrierId));
            }
        }
    }

    private static List<StyleFactDiff> BuildDiffs(
        UiDeclaration ui,
        SurfaceProgramDeclaration surface,
        IReadOnlyList<string> tiers,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> uiByTier,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> surfaceByTier,
        List<string> diagnostics)
    {
        var diffs = new List<StyleFactDiff>();
        foreach (var (role, uiToken, surfaceToken) in TokenRoles.Pairs)
        {
            // 双写 = 两侧都定义；只有一侧定义是单写者，不进差异账。
            if (ui.Token(uiToken) is null || !surface.Tokens.ContainsKey(surfaceToken))
            {
                diagnostics.Add($"stylefact-dualwriter-not-ready:{role}");
                continue;
            }

            var perTier = new List<StyleFactTierValue>();
            foreach (var tier in tiers)
            {
                if (!uiByTier.TryGetValue(tier, out var uiValues)) continue;
                if (!uiValues.TryGetValue(uiToken, out var uiValue)) continue;
                var surfaceValue = surfaceByTier[tier].TryGetValue(surfaceToken, out var resolved)
                    ? resolved
                    : string.Empty;
                perTier.Add(new StyleFactTierValue(tier, uiValue, surfaceValue));
            }

            diffs.Add(new StyleFactDiff(role, uiToken, surfaceToken, perTier));
        }

        return diffs;
    }

    private static IReadOnlyDictionary<string, string> CanonicalFields()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (role, uiToken, surfaceToken) in TokenRoles.Pairs)
        {
            if (!map.ContainsKey(uiToken)) map[uiToken] = role;
            if (!map.ContainsKey(surfaceToken)) map[surfaceToken] = role;
        }

        return map;
    }

    private static string FieldOf(IReadOnlyDictionary<string, string> canonical, string token)
        => canonical.TryGetValue(token, out var role) ? role : token;

    private static int CompareFacts(StyleFact left, StyleFact right)
    {
        var result = string.CompareOrdinal(left.Slot, right.Slot);
        if (result != 0) return result;
        result = string.CompareOrdinal(left.Field, right.Field);
        if (result != 0) return result;
        result = string.CompareOrdinal(left.Tier, right.Tier);
        return result != 0 ? result : string.CompareOrdinal(left.Source, right.Source);
    }
}
