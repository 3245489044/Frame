#nullable enable

using System;

namespace Strategy.SurfaceHosting.Present;

/// <summary>
/// 单窗单拍的**像素来源**（四态互斥）：同一窗口不得同时由「合成切片」与「逐控件自绘」供像素。
/// </summary>
public enum SurfacePixelSource
{
    /// <summary>贴整窗合成图的切片（容器/继承卡的缺失面由页场/父面承载）。</summary>
    CompositeSlice = 0,

    /// <summary>叶子控件缺面 ⇒ 只本控件自绘（不得上升为整窗模型回退）。</summary>
    LeafSelfDraw = 1,

    /// <summary>本拍无可用合成图但历史发布过 ⇒ 整窗保留上一张。</summary>
    HoldLastComposite = 2,

    /// <summary>从未发布过合成图 ⇒ 整窗 legacy 自绘。</summary>
    LegacyWindow = 3,
}

/// <summary>
/// 像素来源唯一裁决（**唯一决策点**）：只回答「本控件/本拍该由谁落笔」。
/// <para>容器与叶子必须分开：容器缺面时，合成图在该区域仍是窗口的权威像素（页场/父面），
/// 回退自绘会把整窗像素来源劈成两半（2026-12-03 复发 R3 的闪烁来源）。</para>
/// </summary>
public static class SurfacePixelSourceRules
{
    /// <summary>
    /// 逐控件裁决：缺面且无覆盖祖先时，容器仍贴切片，只有叶子回退自绘。
    /// </summary>
    /// <param name="faceUnusable">本卡面不可用（缺面 / 不可呈现）。</param>
    /// <param name="hasCoveringFace">存在覆盖本卡的祖先面。</param>
    /// <param name="isContainer">控件是容器（拥有子控件）。</param>
    public static SurfacePixelSource Decide(bool faceUnusable, bool hasCoveringFace, bool isContainer)
        => !faceUnusable || hasCoveringFace || isContainer
            ? SurfacePixelSource.CompositeSlice
            : SurfacePixelSource.LeafSelfDraw;

    /// <summary>整拍裁决：合成图不可用时，历史发布过就保留上一张，否则才整窗 legacy。</summary>
    public static SurfacePixelSource DecideWindow(bool hasUsableComposite, bool everPublished)
        => hasUsableComposite
            ? SurfacePixelSource.CompositeSlice
            : everPublished ? SurfacePixelSource.HoldLastComposite : SurfacePixelSource.LegacyWindow;

    /// <summary>受控词（日志/门禁用；未登记值抛）。</summary>
    public static string Of(SurfacePixelSource source) => source switch
    {
        SurfacePixelSource.CompositeSlice => "composite-slice",
        SurfacePixelSource.LeafSelfDraw => "leaf-self-draw",
        SurfacePixelSource.HoldLastComposite => "hold-last-composite",
        SurfacePixelSource.LegacyWindow => "legacy-window",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "未登记的像素来源"),
    };
}
