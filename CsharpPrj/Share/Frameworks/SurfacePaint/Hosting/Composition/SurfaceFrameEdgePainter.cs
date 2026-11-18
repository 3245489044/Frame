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
/// <para>描边来源**只认宿主自身材质**的 stroke 层（E4/E5）：不借用全局玻璃/档内其他材质的颜色与宽度。</para>
/// </summary>
public static class SurfaceFrameEdgePainter
{
    /// <summary>「无描边来源」的稳定原因码（调用方据此区分「材质缺口（面仍可用）」与「绘制失败」）。</summary>
    public const string MissingStrokeSourceReason = "stroke-source-missing";

    /// <summary>
    /// 取可用于边框宿主的描边（**只认宿主自身材质**；无 ⇒ null）。
    /// <para>历史三级回退（全局玻璃 → 档内首条 edge stroke）会借用无关材质的颜色/宽度，
    /// 且让「同一控件在引擎帧/CPU 帧边框不同」；现由材质自身声明 <c>edge</c> 层承载（E4/E5）。</para>
    /// <para>null 表示「无描边来源」，调用方必须记账（禁静默变成一个没有边的宿主）。</para>
    /// </summary>
    /// <param name="material">宿主当前材质（可为 null）。</param>
    public static BorderStroke? EdgeStrokeFor(ResolvedMaterial? material)
        => SurfaceMaterialFace.DeclaredStroke(material);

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
        // 适用性口径与阶段表单源（SurfaceEdgeChannelRules）：本处只复核调用方契约，不另立「哪一族算宿主」的规则。
        if (!SurfaceEdgeChannelRules.UsesFrameEdge(edgeMode))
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
}
