#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using Share.Conversation.Rendering.Surface;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 皮肤装饰器·状态分部：自绘外壳（Button/CheckBox）的**本地**悬停/按下跟踪。
/// <para>为什么需要：合帧模式下按钮的像素来自整窗合成切片，平台 <c>FlatAppearance</c> 的悬停/按下色
/// 被 <c>BackgroundImage</c> 盖掉；而整窗 hover 墨要等一帧新快照 + 一次新合成。把状态跟踪放在控件本地，
/// 叶子切片就能在**同一次 Paint** 里落墨，不依赖帧管线是否按时产帧。</para>
/// <para>状态词表与解析仍走 <see cref="WinFormsStateChannel"/>（唯一裁决点），本分部只负责收事件和触发失效。</para>
/// </summary>
public static partial class SkinDecorator
{
    /// <summary>已订阅本地状态事件的控件（只订阅一次；Detach 成对解绑）。</summary>
    private static readonly ConditionalWeakTable<Control, object> LeafStateBound = new();

    /// <summary>接通自绘外壳的本地状态通道（幂等）。</summary>
    /// <param name="control">目标控件。</param>
    internal static void EnsureLeafStateChannel(Control control)
    {
        if (control.IsDisposed || LeafStateBound.TryGetValue(control, out _)) return;
        LeafStateBound.Add(control, new object());
        control.MouseEnter += OnLeafPointerState;
        control.MouseLeave += OnLeafPointerState;
        control.MouseDown += OnLeafMouseDown;
        control.MouseUp += OnLeafMouseUp;
        control.MouseCaptureChanged += OnLeafPointerState;
        control.EnabledChanged += OnLeafPointerState;
        control.Disposed += OnLeafDisposed;
    }

    /// <summary>摘除本地状态通道（幂等；随 <see cref="Detach"/> 调用）。</summary>
    /// <param name="control">目标控件。</param>
    internal static void ReleaseLeafStateChannel(Control? control)
    {
        if (control is null) return;
        if (LeafStateBound.TryGetValue(control, out _))
        {
            LeafStateBound.Remove(control);
            if (!control.IsDisposed)
            {
                control.MouseEnter -= OnLeafPointerState;
                control.MouseLeave -= OnLeafPointerState;
                control.MouseDown -= OnLeafMouseDown;
                control.MouseUp -= OnLeafMouseUp;
                control.MouseCaptureChanged -= OnLeafPointerState;
                control.EnabledChanged -= OnLeafPointerState;
                control.Disposed -= OnLeafDisposed;
            }
        }

        WinFormsStateChannel.Reset(control);
    }

    /// <summary>
    /// 该卡键是否由叶子自己落状态墨（自绘外壳切片）。
    /// <para>整窗合成读它来跳过这些卡的 hover/press 墨：同一状态只允许一个落墨者。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="cardKey">卡键（<see cref="SurfaceAmbient.IdOf"/>）。</param>
    internal static bool LeafOwnsStateInk(Form? form, string? cardKey)
    {
        if (form is null || string.IsNullOrEmpty(cardKey)) return false;

        foreach (var pair in States)
        {
            var control = pair.Key;
            if (control.IsDisposed || !pair.Value.CustomShell) continue;
            if (!ReferenceEquals(control.FindForm(), form)) continue;
            if (string.Equals(SurfaceAmbient.IdOf(control), cardKey, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private static void OnLeafPointerState(object? sender, EventArgs e)
        => UpdateLeafState(sender as Control, CurrentPhase(sender as Control));

    private static void OnLeafMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        UpdateLeafState(sender as Control, PointerPhase.Hover | PointerPhase.Pressed);
    }

    private static void OnLeafMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        UpdateLeafState(sender as Control, CurrentPhase(sender as Control));
    }

    private static void OnLeafDisposed(object? sender, EventArgs e) => ReleaseLeafStateChannel(sender as Control);

    /// <summary>载体本地指针相位（悬停 = 光标在客户区；按下 = 捕获中且左键仍按下）。</summary>
    private static PointerPhase CurrentPhase(Control? control)
    {
        if (control is null || control.IsDisposed) return PointerPhase.Idle;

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

    /// <summary>唯一投影入口：状态真的变了才失效（未变的移动不产生重绘）。</summary>
    private static void UpdateLeafState(Control? control, PointerPhase phase)
    {
        if (control is null || control.IsDisposed) return;

        var before = WinFormsStateChannel.CellOf(control).Current.Effective;
        var after = WinFormsStateChannel.Project(control, phase);
        if (after.Effective != before) control.Invalidate();
    }
}
