#nullable enable

using System;
using System.Collections.Generic;
using Card.Contract.Plan;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace Share.SurfacePaint;

/// <summary>
/// 材质面/描边取值（**唯一适配点**）：把已解析材质投影成 Card 选择器输入，或直接取 Card 的选中结果。
/// <para>「选哪一层填充」已在 Card <see cref="UiMaterialFillPolicy"/>；本类不再自带遍历与取舍规则。</para>
/// </summary>
public static class SurfaceMaterialFace
{
    /// <summary>
    /// 层的填充候选（唯一适配：<see cref="ResolvedMaterial"/> → Card 选择器输入）。
    /// </summary>
    /// <param name="material">已解析材质（null ⇒ 空）。</param>
    public static IReadOnlyList<UiFillLayer> FillLayersOf(ResolvedMaterial? material)
    {
        if (material is null) return Array.Empty<UiFillLayer>();

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers).Specs;
        var layers = new List<UiFillLayer>(specs.Count);
        foreach (var spec in specs)
        {
            layers.Add(new UiFillLayer(
                (uint)spec.ColorArgb,
                spec.Kind is LayerPrimitive.Fill or LayerPrimitive.Gradient && spec.HasColor));
        }

        return layers;
    }

    /// <summary>材质声明的描边（唯一选择规则 = <see cref="BorderSpec.PrimaryStroke"/>；无 ⇒ null）。</summary>
    /// <param name="material">已解析材质（null ⇒ null）。</param>
    public static BorderStroke? DeclaredStroke(ResolvedMaterial? material)
        => material is null ? null : BorderSpecProjection.FromCached(material).PrimaryStroke;
}
