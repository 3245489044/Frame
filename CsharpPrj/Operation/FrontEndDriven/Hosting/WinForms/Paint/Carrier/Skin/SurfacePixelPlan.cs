#nullable enable

using System.Threading;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using Share.Conversation.Rendering.Surface;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 像素写者（**唯一分派结果**）：与声明面的 <c>surface</c> 列一一对应，载体不得自选。
/// <para>为什么只有三种：声明词表里 <c>image</c> 当前 0 个槽使用（<c>SurfaceSlots.g.cs</c>），
/// 一律保留第四种写者就是「代码里存在、声明里不存在的通路」（<c>ANTI-DUAL-PATH</c>）。</para>
/// </summary>
internal enum SurfaceWriterKind
{
    /// <summary>整窗合成切片：贴同代合成图里属于自己的那块（原生文字仍由控件绘制）。</summary>
    ComposerSlice = 0,

    /// <summary>属性面：<c>BackColor</c> 直写（声明即接受 A=255）。</summary>
    Property = 1,

    /// <summary>平台面：本栈不落笔。</summary>
    Platform = 2,
}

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
/// <param name="UndeclaredWriter">写者无声明依据（形态缺失/未登记槽）——必须可见化，不得静默放行。</param>
internal readonly record struct SurfacePixelPlan(
    SurfaceRenderOwner Owner,
    bool WholeWindowComposed,
    SurfaceWriterKind Writer,
    string SurfaceForm,
    bool UndeclaredWriter)
{
    /// <summary>像素由合成器（卡面/整窗合成）产出。</summary>
    internal bool CompositeOwns => Owner == SurfaceRenderOwner.Composer;

    /// <summary>像素由控件自己写（属性面 A=255 / 平台原生）：不得被背板或切片再写一次。</summary>
    internal bool SelfPaints => Owner != SurfaceRenderOwner.Composer;
}

/// <summary>像素产出裁决的唯一入口（所有消费方只读本类，禁各自再判）。</summary>
internal static class SurfacePixelPlanRules
{
    private static long _composerSlice;
    private static long _property;
    private static long _platform;
    private static long _undeclared;

    /// <summary>装配计数（attach 期每条一次）：写者分派的运行期判据载体（B0/B6 复算）。</summary>
    /// <param name="writer">分派出的写者。</param>
    /// <param name="undeclared">该写者是否缺声明依据。</param>
    internal static void NoteWriter(SurfaceWriterKind writer, bool undeclared)
    {
        switch (writer)
        {
            case SurfaceWriterKind.ComposerSlice: Interlocked.Increment(ref _composerSlice); break;
            case SurfaceWriterKind.Property: Interlocked.Increment(ref _property); break;
            default: Interlocked.Increment(ref _platform); break;
        }

        if (undeclared) Interlocked.Increment(ref _undeclared);
    }

    /// <summary>写者计数快照（进程级累计；不下沉为第二本账）。</summary>
    internal static (long ComposerSlice, long Property, long Platform, long Undeclared) Snapshot()
        => (Interlocked.Read(ref _composerSlice), Interlocked.Read(ref _property),
            Interlocked.Read(ref _platform), Interlocked.Read(ref _undeclared));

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
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.ComposerSlice, form, false);
            case SurfaceForms.Image:
                // 声明里存在这个词，但当前 0 个槽使用；一旦被使用即「第四写者」，必须可见化。
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.ComposerSlice, form, true);
            case SurfaceForms.Property:
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.Property, form, true);
            case SurfaceForms.None:
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.Platform, form, true);
            default:
                // 形态缺失（未登记槽/未装载声明）：按归属兜底，但必须记账（禁静默当已裁决）。
                return new SurfacePixelPlan(owner, composed, SurfaceWriterKind.ComposerSlice, form, true);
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
