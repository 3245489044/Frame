#nullable enable

using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// WinForms 载体状态层（**唯一状态呈现写点**）：合并器输出 → 平台属性面通道。
/// <para>指针层输入由平台原生承载（<see cref="FlatStyle.Flat"/> 的 FlatAppearance 悬停/按下色），
/// 本通道只负责把它接到状态词表与状态墨色表上——不再有第二套「±8% 魔法值」。</para>
/// <para>纪律：只写呈现属性（颜色），不改 Bounds/Dock/Padding/字体，不触发布局刷新与显示清单重建。
/// 过渡：属性面没有插值能力 ⇒ 状态切换瞬时（等价 0ms 档）；自绘叠加层落地时才需要接载体时钟。</para>
/// </summary>
public static class WinFormsStateChannel
{
    /// <summary>载体 id（与声明面 <c>caps</c> 键、<see cref="VisualCapabilities.ForCarrier"/> 一致）。</summary>
    public const string CarrierId = "winforms";

    private sealed class Context
    {
        public readonly VisualStateCell Cell = new();
    }

    private static readonly ConditionalWeakTable<Control, Context> Contexts = new();

    /// <summary>控件状态单元（写前比较；供诊断与验证读取）。</summary>
    /// <param name="control">目标控件。</param>
    public static VisualStateCell CellOf(Control control) => Contexts.GetOrCreateValue(control).Cell;

    /// <summary>清除控件状态单元（卸除时调用；下次挂载从 Idle 重新开始）。</summary>
    /// <param name="control">目标控件。</param>
    internal static void Reset(Control control) => Contexts.Remove(control);

    /// <summary>
    /// 绑定状态通道（材质刷新时调用，幂等）：把悬停/按下两档墨色写进平台属性通道。
    /// <para>颜色来自 <see cref="VisualStateInk"/>（与 CSS <c>--state-*</c> 同比例），控件底色仍是材质面。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="baseArgb">材质底色（不透明）。</param>
    /// <param name="contrastArgb">可读前景色（墨色来源）。</param>
    public static ResolvedVisualState Bind(Control control, int baseArgb, int contrastArgb)
    {
        var hover = SurfaceColorComposition.Over(
            VisualStateInk.InkArgb(contrastArgb, VisualStateInk.HoverInkRatio), baseArgb);
        var press = SurfaceColorComposition.Over(
            VisualStateInk.InkArgb(contrastArgb, VisualStateInk.PressInkRatio), baseArgb);

        var appearance = control switch
        {
            Button button => button.FlatAppearance,
            CheckBox checkBox => checkBox.FlatAppearance,
            RadioButton radio => radio.FlatAppearance,
            _ => null,
        };

        if (appearance is not null)
        {
            if (appearance.MouseOverBackColor.ToArgb() != hover)
                appearance.MouseOverBackColor = Color.FromArgb(hover);
            if (appearance.MouseDownBackColor.ToArgb() != press)
                appearance.MouseDownBackColor = Color.FromArgb(press);
        }

        return Project(control, CurrentPointerPhase(control));
    }

    /// <summary>
    /// 载体本地指针相位（悬停 = 光标在客户区；按下 = 捕获中且左键仍按下）。
    /// <para>唯一实现：主题刷新（<see cref="Bind"/>）与叶子事件跟踪（<c>SkinDecorator.State</c>）共用，
    /// 避免刷新时把状态单元强制写回 Idle（会丢失当前悬停/按下态）。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    internal static PointerPhase CurrentPointerPhase(Control control)
    {
        if (control.IsDisposed) return PointerPhase.Idle;

        var phase = PointerPhase.Idle;
        try
        {
            if (control.IsHandleCreated && control.Visible
                && control.ClientRectangle.Contains(control.PointToClient(Control.MousePosition)))
            {
                phase |= PointerPhase.Hover;
            }
        }
        catch (InvalidOperationException)
        {
            // 句柄在查询期间被销毁：按「不在上面」处理。
        }

        if (control.Capture && (Control.MouseButtons & MouseButtons.Left) != 0)
            phase |= PointerPhase.Pressed;

        return phase;
    }

    /// <summary>
    /// 唯一投影函数：指针层 + 语义层 → 合并结果，写前比较后才落细胞。
    /// <para>连续上报同一状态（如悬停移动）不产生任何属性写入。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="pointer">指针层（载体本地上报）。</param>
    public static ResolvedVisualState Project(Control control, PointerPhase pointer)
    {
        var semantic = control.Enabled ? SemanticState.None : SemanticState.Disabled;
        var resolved = VisualStateResolver.Resolve(
            pointer, semantic, VisualCapabilities.ForCarrier(CarrierId));
        CellOf(control).TryApply(resolved);
        return resolved;
    }
}
