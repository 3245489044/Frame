#nullable enable

using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using Share.Conversation.Rendering.Surface;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 「这块控件的像素由谁写」的**唯一裁决结果**。
/// <para>输入全部是结构事实：声明矩阵的像素归属（<see cref="SurfaceNodeMatrix.RenderOwner"/>，attach 期落到
/// <see cref="SkinDecorator.RenderOwnerOf"/>）+ 本窗口整窗合成是否已接管（<see cref="SurfaceRefreshHost.ComposedWindow"/>）。</para>
/// <para>为什么必须只留一处：同一条事实曾在绘制会话、叶子贴面、整窗合成、父画布阴影带四处各判一次；
/// 判据漂移的表现就是「同一像素两个写者」——背景板里出现按钮、卡片像素贴两次、阴影带画两遍。</para>
/// </summary>
/// <param name="Owner">像素归属（Composer / Property / Platform）。</param>
/// <param name="WholeWindowComposed">本窗口整窗合成是否已接管（present model = composed）。</param>
internal readonly record struct SurfacePixelPlan(SurfaceRenderOwner Owner, bool WholeWindowComposed)
{
    /// <summary>像素由合成器（卡面/整窗合成）产出。</summary>
    internal bool CompositeOwns => Owner == SurfaceRenderOwner.Composer;

    /// <summary>像素由控件自己写（属性面 A=255 / 平台原生）：不得被背板或切片再写一次。</summary>
    internal bool SelfPaints => Owner != SurfaceRenderOwner.Composer;
}

/// <summary>像素产出裁决的唯一入口（所有消费方只读本类，禁各自再判）。</summary>
internal static class SurfacePixelPlanRules
{
    /// <summary>取控件的像素产出计划。</summary>
    /// <param name="control">目标控件（null ⇒ Platform，未装配语义）。</param>
    /// <param name="form">窗口根（null ⇒ 现查）。</param>
    internal static SurfacePixelPlan Of(Control? control, Form? form = null)
    {
        if (control is null) return new SurfacePixelPlan(SurfaceRenderOwner.Platform, false);
        var owner = SkinDecorator.RenderOwnerOf(control)
                    ?? SurfaceNodeMatrix.Resolve(SkinDecorator.SlotOf(control)).RenderOwner;
        return new SurfacePixelPlan(owner, WindowCompositeOwns(form ?? control.FindForm()));
    }

    /// <summary>
    /// 整窗合成是否已接管本窗口像素（present model 事实；未挂载/未迁移 ⇒ false）。
    /// <para>窗口级消费者（父画布阴影带）用本方法，逐控件消费者用 <see cref="Of"/>。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static bool WindowCompositeOwns(Form? form)
        => form is not null && SurfaceRefreshHost.ComposedWindow(form);
}
