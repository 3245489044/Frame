#nullable enable

using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Carrier;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 「这块控件的像素由谁写」的**唯一裁决结果**。
/// <para>输入全部是结构事实：声明矩阵的像素归属（<see cref="SurfaceNodeMatrix.RenderOwner"/>）+ 声明面的
/// 像素面形态（<see cref="SurfaceNodeMatrix.SurfaceForm"/>）+ 本窗口整窗合成是否已接管
/// （<see cref="SurfaceRefreshHost.ComposedWindow"/>）。</para>
/// <para>为什么必须只留一处：同一条事实曾在绘制会话、叶子贴面、整窗合成、父画布阴影带四处各判一次；
/// 判据漂移的表现就是「同一像素两个写者」——背景板里出现按钮、卡片像素贴两次、阴影带画两遍。</para>
/// </summary>
/// <param name="Owner">像素归属（Composer / Property / Platform）。</param>
/// <param name="WholeWindowComposed">本窗口整窗合成是否已接管（present model = composed）。</param>
/// <param name="Writer">写者分派（由归属 × 声明面形态唯一决定）。</param>
/// <param name="SurfaceForm">声明面的像素面形态原值（空 = 未登记）。</param>
/// <param name="UndeclaredWriter">写者无声明依据（形态缺失/未登记槽）；结构事实，不参与放行判定。</param>
internal readonly record struct SurfacePixelPlan(
    SurfaceRenderOwner Owner,
    bool WholeWindowComposed,
    SurfaceWriterKind Writer,
    string SurfaceForm,
    bool UndeclaredWriter);

/// <summary>像素产出裁决的唯一入口（所有消费方只读本类，禁各自再判）。</summary>
internal static class SurfacePixelPlanRules
{
    /// <summary>取控件的像素产出计划。</summary>
    /// <param name="control">目标控件（null ⇒ Platform，未装配语义）。</param>
    /// <param name="form">窗口根（null ⇒ 现查）。</param>
    internal static SurfacePixelPlan Of(Control? control, Form? form = null)
    {
        if (control is null) return new SurfacePixelPlan(SurfaceRenderOwner.Platform, false, SurfaceWriterKind.Platform, string.Empty, false);
        var slot = SkinDecorator.SlotOf(control);
        var owner = SkinDecorator.RenderOwnerOf(control) ?? SurfaceNodeMatrix.RenderOwnerOfSlot(slot);
        return WriterOf(owner, SurfaceNodeMatrix.SurfaceFormOfSlot(slot), WindowCompositeOwns(form ?? control.FindForm()));
    }

    /// <summary>
    /// 写者分派（**唯一映射函数**）：归属 × 声明面形态 ⇒ 写者。
    /// <para>配对合法性由声明侧保证（<c>UiDeclarationVocabulary.ChannelPairs</c>）；本函数只做映射，
    /// 遇到形态缺失/不匹配时置 <see cref="SurfacePixelPlan.UndeclaredWriter"/>，不静默改结论。</para>
    /// </summary>
    /// <param name="owner">像素归属。</param>
    /// <param name="surfaceForm">声明面形态（可空）。</param>
    /// <param name="composed">整窗合成是否已接管。</param>
    internal static SurfacePixelPlan WriterOf(SurfaceRenderOwner owner, string? surfaceForm, bool composed)
    {
        var form = (surfaceForm ?? string.Empty).Trim().ToLowerInvariant();

        if (owner == SurfaceRenderOwner.Property) return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.Property, form, false);
        if (owner == SurfaceRenderOwner.Platform) return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.Platform, form, false);

        switch (form)
        {
            case SurfaceForms.Slice:
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.Composer, form, false);
            case SurfaceForms.Image:
                // 声明里存在这个词，但当前 0 个槽使用；一旦被使用即「第四写者」，必须可见化。
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.Composer, form, true);
            case SurfaceForms.Property:
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.Property, form, true);
            case SurfaceForms.None:
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.Platform, form, true);
            default:
                // 形态缺失（未登记槽/未装载声明）：按归属兜底，但必须记账（禁静默当已裁决）。
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.Composer, form, true);
        }
    }

    /// <summary>
    /// 整窗合成是否已接管本窗口像素（present model 事实；未挂载/未迁移 ⇒ false）。
    /// <para>窗口级消费者（父画布阴影带）用本方法，逐控件消费者用 <see cref="Of"/>。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static bool WindowCompositeOwns(Form? form)
        => form is not null && SurfaceRefreshHost.ComposedWindow(form);
}
