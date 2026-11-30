#nullable enable

using System;
using System.Drawing;
using MathematicalAlgorithms.Surface;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 设计画布适配结果：画布像素尺寸 + 宿主内居中偏移 + 统一缩放比例。
/// </summary>
public readonly record struct DesignCanvasFit(Size CanvasPx, Point OffsetPx, float Scale);

/// <summary>
/// 设计画布等比适配（**唯一实现**）：固定设计尺寸（DIP）→ 宿主客户区（px）的居中留边画布。
/// <para>规则：<c>s = min(hostW / (designW × scale), hostH / (designH × scale))</c>，
/// 画布 = <c>round(designDip × scale × s)</c>，偏移 = <c>(host − canvas) / 2</c>；两轴共用同一个 <c>s</c>，
/// 因此不会出现逐轴拉伸（各向异性）。</para>
/// <para>DPI 换算唯一出口 = <see cref="UiScale"/>；本类不写 <c>/96</c>。</para>
/// <para>消费方：<c>HostBasisSystem</c>（ECS 基准尺寸）与 <c>LayoutProjector.CalibrateScopeRootBasis</c>
/// （root 物理控件居中画布）；两者必须调用本类，禁各自算一份比例。</para>
/// </summary>
public static class DesignCanvasLayout
{
    /// <summary>
    /// 计算居中等比画布。
    /// </summary>
    /// <param name="hostClientPx">宿主客户区尺寸（px）。</param>
    /// <param name="designWidthDip">设计画布宽（DIP）。</param>
    /// <param name="designHeightDip">设计画布高（DIP）。</param>
    /// <param name="dpi">宿主设备 DPI（≤0 按 96）。</param>
    /// <param name="fit">适配结果（失败时为 default）。</param>
    /// <returns>输入有效且画布至少 1×1 时为 true。</returns>
    public static bool TryFit(
        Size hostClientPx, int designWidthDip, int designHeightDip, int dpi, out DesignCanvasFit fit)
    {
        fit = default;
        if (hostClientPx.Width <= 0 || hostClientPx.Height <= 0)
            return false;
        if (designWidthDip <= 0 || designHeightDip <= 0)
            return false;

        var ui = UiScale.FromDpi(dpi);
        var designPxW = ui.DipToPx(designWidthDip);
        var designPxH = ui.DipToPx(designHeightDip);
        if (designPxW <= 0f || designPxH <= 0f)
            return false;

        // 两轴共用同一 s：这是「无各向异性」的构造性保证。
        var scale = Math.Min(hostClientPx.Width / designPxW, hostClientPx.Height / designPxH);
        if (scale <= 0f || float.IsNaN(scale) || float.IsInfinity(scale))
            return false;

        var canvasW = Math.Max(1, (int)Math.Round(designPxW * scale));
        var canvasH = Math.Max(1, (int)Math.Round(designPxH * scale));
        var offsetX = (hostClientPx.Width - canvasW) / 2;
        var offsetY = (hostClientPx.Height - canvasH) / 2;
        fit = new DesignCanvasFit(new Size(canvasW, canvasH), new Point(offsetX, offsetY), scale);
        return true;
    }
}
