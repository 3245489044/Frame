#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Materials;

/// <summary>
/// 族槽材质索引（**唯一实现**）：族声明 → 「材质槽 → 材质」。
/// <para>为什么需要：槽名是族声明的字段（<see cref="SurfaceControlFamilySpec.MaterialSlot"/>），
/// 若装配器只挑几个槽名硬编码（<c>control_face</c> / <c>host_surface</c>），
/// 声明里新增或调整的槽就永远取不到，且没有任何一处会报错。</para>
/// <para>规则：遍历族表，对每个互异槽名解析一次；解析不到 ⇒ 不入表（未命中要可见化，由调用方按缺口分类记账）。</para>
/// </summary>
public static class SurfaceFamilyMaterialIndex
{
    /// <summary>按族表声明的槽名构建索引。</summary>
    /// <param name="families">族声明（注册表全量）。</param>
    /// <param name="resolveSlot">槽名 → 已解析材质（可空；通道由调用方固定）。</param>
    public static IReadOnlyDictionary<string, ResolvedMaterial> Build(
        IEnumerable<SurfaceControlFamilySpec> families,
        Func<string, ResolvedMaterial?> resolveSlot)
    {
        ArgumentNullException.ThrowIfNull(families);
        ArgumentNullException.ThrowIfNull(resolveSlot);
        var bySlot = new Dictionary<string, ResolvedMaterial>(StringComparer.Ordinal);
        foreach (var family in families)
        {
            var slot = family.MaterialSlot;
            if (string.IsNullOrWhiteSpace(slot) || bySlot.ContainsKey(slot)) continue;
            if (resolveSlot(slot) is { } material) bySlot[slot] = material;
        }

        return bySlot;
    }
}
