#nullable enable

using System;
using System.Collections.Generic;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 管线声明键词表（唯一权威）：canonical 键 + 可接受别名。
/// <para>Frame 产物用 camelCase（<c>evalTierMax</c>），Card 产物用 snake_case（<c>eval_tier_max</c>）。
/// 过去 <see cref="UiDeclarationSnapshot.PipelineValue"/> 用 <see cref="StringComparer.Ordinal"/> 精确匹配，
/// 写错键名不报错、只静默落 fallback；本词表把「写法差异」与「拼错」区分开：别名归一，未知键 fail-fast。</para>
/// <para>门禁 <c>UiPipelineParity</c> 使用同一张表（PS 侧镜像）做两份产物对拍。</para>
/// </summary>
public static class UiPipelineVocabulary
{
    public const string PresentModel = "presentModel";
    public const string PageFieldSource = "pageFieldSource";
    public const string ActiveProfile = "active_profile";
    public const string ProduceVolumes = "produceVolumes";
    public const string WriteSideband = "writeSideband";
    public const string EvalTierMax = "evalTierMax";
    public const string PaintFreeRequired = "paintFreeRequired";
    public const string AlphaComposed = "alpha.composed";
    public const string AlphaLegacy = "alpha.legacy";
    public const string AlphaProperty = "alpha.property";
    public const string FallbackDefault = "fallback_default";

    /// <summary>非语义键（schema 版本等）：不参与归一对拍，也不触发未知键拒绝。</summary>
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "version",
    };

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["present_model"] = PresentModel,
        ["page_field_source"] = PageFieldSource,
        ["activeprofile"] = ActiveProfile,
        ["produce_volumes"] = ProduceVolumes,
        ["write_sideband"] = WriteSideband,
        ["eval_tier_max"] = EvalTierMax,
        ["paint_free_required"] = PaintFreeRequired,
        ["alpha_composed"] = AlphaComposed,
        ["alpha_legacy"] = AlphaLegacy,
        ["alpha_property"] = AlphaProperty,
        ["fallbackdefault"] = FallbackDefault,
    };

    private static readonly HashSet<string> Canonical = new(StringComparer.Ordinal)
    {
        PresentModel,
        PageFieldSource,
        ActiveProfile,
        ProduceVolumes,
        WriteSideband,
        EvalTierMax,
        PaintFreeRequired,
        AlphaComposed,
        AlphaLegacy,
        AlphaProperty,
        FallbackDefault,
    };

    /// <summary>键名是否属于非语义忽略面。</summary>
    public static bool IsIgnored(string key) => !string.IsNullOrWhiteSpace(key) && Ignored.Contains(key.Trim());

    /// <summary>把声明键归一为 canonical；未知键原样返回（由调用方拒绝）。</summary>
    public static string Canonicalize(string key)
    {
        var trimmed = (key ?? string.Empty).Trim();
        return Aliases.TryGetValue(trimmed, out var canonical) ? canonical : trimmed;
    }

    /// <summary>归一后是否为受控 canonical 键。</summary>
    public static bool IsKnown(string canonicalKey) => Canonical.Contains(canonicalKey);

    /// <summary>全部 canonical 键（门禁词表镜像的对照面）。</summary>
    public static IReadOnlyCollection<string> All => Canonical;
}
