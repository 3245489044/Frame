#nullable enable

using System;
using System.Collections.Generic;
using FrontEndDriven.InputSurface;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Carrier;
using SurfaceMaterial.Framework;
using UiBackend;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <summary>部件规则的一条绑定（选择器键 = 共享组件 id）。</summary>
/// <param name="ComponentId">两载体共用组件 id。</param>
/// <param name="Selector">CSS 选择器（<c>[data-surface-part="…"]</c>）。</param>
/// <param name="SelfOwned">是否自有表面（Only Owned 可自建背板；Borrowed 只向宿主/整窗要 face）。</param>
/// <param name="MinimumStep">该组件族声明的最低档（同组件多绑定时取最严格值）。</param>
/// <param name="FallbackPolicy">该组件族的回落策略（是否要求玻璃面）。</param>
public readonly record struct HtmlSurfacePartBinding(
    string ComponentId,
    string Selector,
    bool SelfOwned,
    SurfaceFallbackStep MinimumStep,
    SurfaceFallbackPolicy FallbackPolicy);

/// <summary>
/// HTML 控件部件投影（CSS 选择器侧）：把 L1 <see cref="SurfaceBinding"/> 的槽绑定收敛成
/// <c>[data-surface-part="…"]</c> 选择器，键 = <see cref="SurfaceBinding.ComponentId"/>。
/// <para>
/// 唯一读取面 = <see cref="SurfaceContractCatalog.Current"/>（同一份声明目录，不另建控件类型表）。
/// 未发布目录 / 组件键为空 / 低于最低档都必须留下原因码（禁静默空集）。
/// </para>
/// </summary>
public static class HtmlSurfacePartCatalog
{
    /// <summary>HTML 部件属性名（与 §2 契约一致）。</summary>
    public const string PartAttribute = "data-surface-part";

    /// <summary>
    /// HTML 兑现入口（shadow）：控件类型 → profile → 逐部件有效出口。
    /// <para>只解析，不产 CSS/DOM；M2 后续批次按本计划生成 <c>data-part</c> 与部件规则。</para>
    /// </summary>
    /// <param name="controlType">HTML 语义类型（元素构造处的词表）。</param>
    /// <param name="multiline">是否多行（仅 textbox 有意义）。</param>
    /// <param name="editable">控件声明的可编辑性（null ⇒ 取数据映射缺省）。</param>
    /// <param name="hostFace">页面/宿主 face 事实。</param>
    public static InputSurfacePlan PlanForControl(
        string? controlType, bool multiline, bool? editable, InputHostFace hostFace)
        => InputSurfacePolicy.PlanForControl(
            controlType, multiline, editable, InputSurfaceCarrierKind.Html, hostFace);

    /// <summary>HTML 兑现入口（按 profile）：未知 profile 显式 Unsupported，不默认成任一控件行为。</summary>
    /// <param name="profileId">语义 profile id。</param>
    /// <param name="editable">控制绑定声明的可编辑性。</param>
    /// <param name="hostFace">页面/宿主 face 事实。</param>
    public static InputSurfacePlan PlanForProfile(
        string? profileId, bool editable, InputHostFace hostFace)
        => InputSurfacePolicy.PlanForProfile(
            profileId, InputSurfaceCarrierKind.Html, hostFace, editable);

    /// <summary>
    /// 元素可承载的部件名（<c>data-part</c> 的空格分隔词表）：按共享计划取「适用」部件。
    /// <para>关闭标记开关 / 未登记类型 ⇒ null（不产键，逐字回到旧标记）。</para>
    /// </summary>
    /// <param name="controlType">HTML 语义类型（元素构造处的词表）。</param>
    /// <param name="multiline">是否多行（仅 textbox 有意义）。</param>
    /// <param name="editable">控件声明的可编辑性（null ⇒ 取数据映射缺省）。</param>
    public static IReadOnlyList<string>? ElementParts(
        string? controlType, bool multiline, bool? editable)
    {
        if (!InputSurfaceSwitches.PartMarkupEnabled) return null;

        // 标记只表达「哪些部件适用」，与宿主面无关；出口/step 不进入 DOM。
        var plan = PlanForControl(controlType, multiline, editable, InputHostFace.None);
        if (!plan.IsSupported) return null;

        var parts = new List<string>(plan.Parts.Count);
        foreach (var part in plan.Parts)
        {
            if (part.Applicable) parts.Add(part.Part);
        }

        return parts;
    }

    /// <summary>某材质槽对应的全部部件选择器（仅组件 id；诊断/兼容入口）。</summary>
    /// <param name="slot">材质槽。</param>
    public static IReadOnlyList<string> SelectorsForSlot(string slot)
    {
        var parts = PartsForSlot(slot);
        var selectors = new List<string>(parts.Count);
        foreach (var part in parts) selectors.Add(part.Selector);
        return selectors;
    }

    /// <summary>
    /// 某材质槽对应的部件绑定（按组件 id 稳定排序）。
    /// <para>过滤不写像素（Inherited/Platform）、空组件键，以及最低档已越过 L2 的非 HTML 面；
    /// 其余绑定携带最低档与策略，由投影器用 <see cref="FallbackLadder.Judge"/> 对材质实际档位再裁决。</para>
    /// </summary>
    /// <param name="slot">材质槽。</param>
    /// <param name="skipped">未产出部件的可见原因码出口（null ⇒ 只返回，不记账）。</param>
    public static IReadOnlyList<HtmlSurfacePartBinding> PartsForSlot(string slot, ICollection<string>? skipped = null)
    {
        if (string.IsNullOrEmpty(slot))
        {
            Skip(skipped, HtmlPartReasons.SlotEmpty);
            return Array.Empty<HtmlSurfacePartBinding>();
        }

        var any = false;
        var byComponent = new Dictionary<string, PartBindingFacts>(StringComparer.Ordinal);
        foreach (var binding in SurfaceContractCatalog.Current.Bindings)
        {
            any = true;
            if (!string.Equals(binding.Slot, slot, StringComparison.Ordinal)) continue;
            if (!binding.WritesPixels) continue;

            if (binding.ComponentId.Length == 0)
            {
                Skip(skipped, HtmlPartReasons.ComponentEmpty + ":" + binding.TargetSelector);
                continue;
            }

            // 既有载体边界：L3–L5 是父面/强调色/原生面，不由本槽直接发布材质 CSS。
            if (!FallbackLadder.MeetsMinimum(binding.MinimumStep, SurfaceFallbackStep.L2SolidFace))
            {
                Skip(skipped, HtmlPartReasons.MinimumStep + ":" + binding.ComponentId + ":" + binding.MinimumStep);
                continue;
            }

            if (byComponent.TryGetValue(binding.ComponentId, out var existing))
            {
                byComponent[binding.ComponentId] = new PartBindingFacts(
                    SurfaceParticipationRules.Merge(existing.Participation, binding.Participation),
                    StrictestMinimum(existing.MinimumStep, binding.MinimumStep),
                    StrictestPolicy(existing.FallbackPolicy, binding.FallbackPolicy));
            }
            else
            {
                byComponent[binding.ComponentId] = new PartBindingFacts(
                    binding.Participation, binding.MinimumStep, binding.FallbackPolicy);
            }
        }

        if (!any)
        {
            Skip(skipped, HtmlPartReasons.CatalogEmpty + ":" + slot);
            return Array.Empty<HtmlSurfacePartBinding>();
        }

        if (byComponent.Count == 0)
        {
            // 目录非空但该槽没有可用部件：不得压平成静默空集（E-05）。
            // 与「全目录为空」区分开：诊断据此区分结构槽无部件与声明缺陷过滤殆尽。
            Skip(skipped, HtmlPartReasons.SlotUnbound + ":" + slot);
            return Array.Empty<HtmlSurfacePartBinding>();
        }

        var parts = new List<HtmlSurfacePartBinding>(byComponent.Count);
        foreach (var pair in byComponent)
        {
            parts.Add(new HtmlSurfacePartBinding(
                pair.Key,
                CssSelector.Attr(PartAttribute, pair.Key),
                pair.Value.Participation == SurfaceParticipation.Owned,
                pair.Value.MinimumStep,
                pair.Value.FallbackPolicy));
        }

        parts.Sort(static (left, right) => string.CompareOrdinal(left.ComponentId, right.ComponentId));
        return parts;
    }

    private static void Skip(ICollection<string>? skipped, string reason) => skipped?.Add(reason);

    /// <summary>
    /// 同组件多 binding 的最低档取数值最小者：<c>step &lt;= minimum</c> 才满足，
    /// 因此 L2 比 L5 更严格；不能用较宽松的 L5 覆盖同组件的 L2 约束。
    /// </summary>
    private static SurfaceFallbackStep StrictestMinimum(
        SurfaceFallbackStep left, SurfaceFallbackStep right)
        => (int)left <= (int)right ? left : right;

    /// <summary>同组件任一 binding 要求玻璃面即保留该策略；其余策略不参与额外排序。</summary>
    private static SurfaceFallbackPolicy StrictestPolicy(
        SurfaceFallbackPolicy left, SurfaceFallbackPolicy right)
        => left == SurfaceFallbackPolicy.RequireGlassFace || right == SurfaceFallbackPolicy.RequireGlassFace
            ? SurfaceFallbackPolicy.RequireGlassFace
            : left;

    private readonly record struct PartBindingFacts(
        SurfaceParticipation Participation,
        SurfaceFallbackStep MinimumStep,
        SurfaceFallbackPolicy FallbackPolicy);

    /// <summary>HTML 部件目录私有原因码（含 part 前缀；语义登记于此）。</summary>
    private static class HtmlPartReasons
    {
        internal const string SlotEmpty = "part-slot-empty";
        internal const string ComponentEmpty = "part-component-empty";
        internal const string MinimumStep = "part-minimum-step";
        internal const string CatalogEmpty = "part-catalog-empty";
        internal const string SlotUnbound = "part-slot-unbound";
    }
}
