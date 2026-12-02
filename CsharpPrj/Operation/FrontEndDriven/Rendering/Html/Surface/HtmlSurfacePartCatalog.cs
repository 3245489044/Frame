#nullable enable

using System;
using System.Collections.Generic;
using SurfaceMaterial.Framework;
using UiBackend;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <summary>
/// HTML 控件部件投影（CSS 选择器侧）：把 L1 <see cref="SurfaceBinding"/> 的槽绑定收敛成
/// <c>[data-surface-part="…"]</c> 选择器，键 = <see cref="SurfaceBinding.ComponentId"/>。
/// <para>
/// 唯一读取面 = <see cref="SurfaceContractCatalog.Current"/>（同一份声明目录，不另建控件类型表）。
/// 未发布目录 ⇒ 空集（显式无规则，不按类型名猜材质）。
/// </para>
/// </summary>
public static class HtmlSurfacePartCatalog
{
    /// <summary>HTML 部件属性名（与 §2 契约一致）。</summary>
    public const string PartAttribute = "data-surface-part";

    /// <summary>某材质槽对应的全部部件选择器（按组件 id 稳定排序）。</summary>
    /// <param name="slot">材质槽。</param>
    public static IReadOnlyList<string> SelectorsForSlot(string slot)
    {
        if (string.IsNullOrEmpty(slot)) return Array.Empty<string>();

        var selectors = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in SurfaceContractCatalog.Current.Bindings)
        {
            if (!binding.WritesPixels) continue;
            if (!string.Equals(binding.Slot, slot, StringComparison.Ordinal)) continue;
            if (binding.ComponentId.Length == 0) continue;

            var selector = CssSelector.Attr(PartAttribute, binding.ComponentId);
            if (seen.Add(selector)) selectors.Add(selector);
        }

        selectors.Sort(StringComparer.Ordinal);
        return selectors;
    }
}
