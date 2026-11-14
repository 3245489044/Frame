#nullable enable

using System;
using System.Drawing;
using System.Linq;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 边框宿主（批次 1.5）：为无法在自身材质上表达描边的控件/结构宿主补一圈 1px 内衬玻璃边。
/// <para>适用条件 = 族声明的 <see cref="SurfaceEdgeMode.FrameHost"/>。面本身仍由材质决定（如 host_surface=flat），
/// 边框不改变面，只把「宿主改平后丢掉的那条边」补回来（borderToPanel 归零即此因）。</para>
/// <para>描边来源不硬编码颜色：①宿主自身材质的 stroke 层 → ②全局玻璃材质的 stroke 层 →
/// ③档内任一「edge 角色 + stroke 图元」层（浅档全局卡面把 edge 换成了 innerShadow 润边，前两级会同时落空）。</para>
/// </summary>
public static class SurfaceFrameEdgePainter
{
    /// <summary>「无描边来源」的稳定原因码（调用方据此区分「材质缺口（面仍可用）」与「绘制失败」）。</summary>
    public const string MissingStrokeSourceReason = "stroke-source-missing";

    /// <summary>
    /// 取可用于边框宿主的描边（宿主材质优先，其次全局玻璃材质，最后档内声明的结构边；都没有 ⇒ null）。
    /// <para>null 表示「无描边来源」，调用方必须记账（禁静默变成一个没有边的宿主）。</para>
    /// </summary>
    /// <param name="material">宿主当前材质（可为 null）。</param>
    public static BorderStroke? EdgeStrokeFor(ResolvedMaterial? material)
    {
        var own = LastStrokeOf(material);
        if (own is not null) return own;

        var global = LastStrokeOf(SurfaceMaterialCatalog.Global);
        if (global is not null) return global;

        return DeclaredStructuralStroke();
    }

    /// <summary>
    /// 第三级回退：按发布顺序取第一个声明了「edge 角色 + stroke 图元」的已解析材质。
    /// <para>颜色/宽度仍来自该材质声明的层参数，本方法只选来源，不新造值。</para>
    /// </summary>
    private static BorderStroke? DeclaredStructuralStroke()
    {
        foreach (var bySlot in SurfaceMaterialCatalog.Snapshot.Values)
        {
            foreach (var candidate in bySlot.Values)
            {
                if (!candidate.Layers.Any(IsEdgeStroke)) continue;
                if (LastStrokeOf(candidate) is { } stroke) return stroke;
            }
        }

        return null;
    }

    private static bool IsEdgeStroke(ResolvedLayer layer)
        => string.Equals(layer.Role, "edge", StringComparison.Ordinal)
           && string.Equals(layer.Primitive, "stroke", StringComparison.Ordinal);

    /// <summary>
    /// 在控件客户区内绘制 1px 内衬边框。
    /// </summary>
    /// <param name="graphics">目标画布（控件 Paint 的 Graphics）。</param>
    /// <param name="bounds">客户区边界（描边外沿贴该矩形）。</param>
    /// <param name="edgeMode">族声明的边缘归属（只有 FrameHost 才接管）。</param>
    /// <param name="material">宿主当前材质。</param>
    /// <param name="dpi">设备 DPI（宽度按 DIP 换算）。</param>
    /// <param name="reason">未绘制原因（null = 已绘制）。</param>
    public static bool TryDraw(
        Graphics graphics,
        Rectangle bounds,
        SurfaceEdgeMode edgeMode,
        ResolvedMaterial? material,
        float dpi,
        out string? reason)
    {
        reason = null;
        if (edgeMode != SurfaceEdgeMode.FrameHost)
        {
            reason = "edge-mode=" + edgeMode;
            return false;
        }

        if (graphics is null || bounds.Width <= 0 || bounds.Height <= 0)
        {
            reason = "empty-bounds";
            return false;
        }

        var stroke = EdgeStrokeFor(material);
        if (stroke is null)
        {
            reason = MissingStrokeSourceReason;
            return false;
        }

        SurfaceBorderPainter.DrawStroke(graphics, bounds, stroke, dpi);
        return true;
    }

    private static BorderStroke? LastStrokeOf(ResolvedMaterial? material)
        => SurfaceMaterialFace.DeclaredStroke(material);
}
