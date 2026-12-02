#nullable enable

using System;
using System.Collections.Generic;
using Modules.CapabilityResolution;
using Share.SurfacePaint.Carrier;
using SurfaceMaterial.Framework;
using UiBackend;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <summary>部件规则的一条绑定（选择器键 = 共享组件 id）。</summary>
/// <param name="ComponentId">两载体共用组件 id。</param>
/// <param name="Selector">CSS 选择器（<c>[data-surface-part="…"]</c>）。</param>
/// <param name="SelfOwned">是否自有表面（Only Owned 可自建背板；Borrowed 只向宿主/整窗要 face）。</param>
public readonly record struct HtmlSurfacePartBinding(string ComponentId, string Selector, bool SelfOwned);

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
    /// <para>过滤执行：只保留写像素（Owned/Borrowed）且最低档不越过 L2 的绑定；
    /// 参与方式随结果返回，由投影器对 Borrowed 去掉自建背板。</para>
    /// </summary>
    /// <param name="slot">材质槽。</param>
    /// <param name="skipped">未产出部件的可见原因码出口（null ⇒ 只返回，不记账）。</param>
    public static IReadOnlyList<HtmlSurfacePartBinding> PartsForSlot(string slot, ICollection<string>? skipped = null)
    {
        if (string.IsNullOrEmpty(slot))
        {
            Skip(skipped, "part-slot-empty");
            return Array.Empty<HtmlSurfacePartBinding>();
        }

        var any = false;
        var byComponent = new Dictionary<string, (SurfaceParticipation Participation, SurfaceFallbackStep MinimumStep)>(
            StringComparer.Ordinal);
        foreach (var binding in SurfaceContractCatalog.Current.Bindings)
        {
            any = true;
            if (!string.Equals(binding.Slot, slot, StringComparison.Ordinal)) continue;
            if (!binding.WritesPixels) continue;

            if (binding.ComponentId.Length == 0)
            {
                Skip(skipped, "part-component-empty:" + binding.TargetSelector);
                continue;
            }

            // 最低档执行：L3 及以下（数值更大）不再是 HTML 可兑现的面，显式跳过。
            if ((int)binding.MinimumStep > (int)SurfaceFallbackStep.L2SolidFace)
            {
                Skip(skipped, "part-minimum-step:" + binding.ComponentId + ":" + binding.MinimumStep);
                continue;
            }

            if (byComponent.TryGetValue(binding.ComponentId, out var existing))
            {
                var owned = existing.Participation == SurfaceParticipation.Owned
                            || binding.Participation == SurfaceParticipation.Owned;
                var minimum = (int)existing.MinimumStep <= (int)binding.MinimumStep
                    ? existing.MinimumStep
                    : binding.MinimumStep;
                byComponent[binding.ComponentId] = (
                    owned ? SurfaceParticipation.Owned : SurfaceParticipation.Borrowed, minimum);
            }
            else
            {
                byComponent[binding.ComponentId] = (binding.Participation, binding.MinimumStep);
            }
        }

        if (!any)
        {
            Skip(skipped, "part-catalog-empty:" + slot);
            return Array.Empty<HtmlSurfacePartBinding>();
        }

        if (byComponent.Count == 0)
        {
            // 目录非空但该槽没有可用部件：不得压平成静默空集（E-05）。
            // 与「全目录为空」区分开：诊断据此区分结构槽无部件与声明缺陷过滤殆尽。
            Skip(skipped, "part-slot-unbound:" + slot);
            return Array.Empty<HtmlSurfacePartBinding>();
        }

        var parts = new List<HtmlSurfacePartBinding>(byComponent.Count);
        foreach (var pair in byComponent)
        {
            parts.Add(new HtmlSurfacePartBinding(
                pair.Key,
                CssSelector.Attr(PartAttribute, pair.Key),
                pair.Value.Participation == SurfaceParticipation.Owned));
        }

        parts.Sort(static (left, right) => string.CompareOrdinal(left.ComponentId, right.ComponentId));
        return parts;
    }

    private static void Skip(ICollection<string>? skipped, string reason) => skipped?.Add(reason);
}
