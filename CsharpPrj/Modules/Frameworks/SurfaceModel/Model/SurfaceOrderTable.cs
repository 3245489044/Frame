#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.Conversation.Rendering.Surface;

/// <summary>面编排声明（Band 为整数序，机制不认任何缓存带枚举）。</summary>
/// <param name="SurfaceId">面标识（开集受控词，由声明面给出）。</param>
/// <param name="Band">编排序第一维（升序）。</param>
/// <param name="Order">同带内声明序。</param>
/// <param name="Enabled">是否启用（false ⇒ 保持裁剪，禁在末位被补回）。</param>
public sealed record SurfaceOrderSpec(string SurfaceId, int Band, int Order = 0, bool Enabled = true);

/// <summary>
/// 面编排序内核（**唯一实现**）：声明序（Order 升序 → Band 升序）+ 启用位 + 未登记项按结构序补尾。
/// <para>域侧只把自身枚举投影成 id 词面（见 <c>RenderSurfaceCatalog</c>），排序判据不在域侧复制。</para>
/// </summary>
public static class SurfaceOrderTable
{
    /// <summary>
    /// 生效面序：声明为空 ⇒ 结构序；显式禁用 ⇒ 裁剪且不被补回；完全未登记 ⇒ 按结构序补在末尾（零丢失）。
    /// </summary>
    /// <param name="declared">声明项（可空）。</param>
    /// <param name="structuralOrder">结构缺省序（含全部已登记的域枚举词）。</param>
    public static IReadOnlyList<string> OrderOf(
        IReadOnlyList<SurfaceOrderSpec>? declared, IReadOnlyList<string> structuralOrder)
    {
        ArgumentNullException.ThrowIfNull(structuralOrder);
        if (declared is null || declared.Count == 0) return structuralOrder;

        var ordered = new List<string>(structuralOrder.Count);
        var declaredIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var spec in declared.OrderBy(item => item.Order).ThenBy(item => item.Band))
        {
            if (string.IsNullOrWhiteSpace(spec.SurfaceId)) continue;
            declaredIds.Add(spec.SurfaceId);
            if (!spec.Enabled) continue;
            if (!ordered.Contains(spec.SurfaceId, StringComparer.OrdinalIgnoreCase))
            {
                ordered.Add(spec.SurfaceId);
            }
        }

        // 只有「完全未登记」的面才补尾；显式 enabled=false 保持裁剪。
        foreach (var id in structuralOrder)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (declaredIds.Contains(id)) continue;
            if (ordered.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
            ordered.Add(id);
        }

        return ordered;
    }
}
