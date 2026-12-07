#nullable enable

using System;
using System.Reflection;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;

namespace FrontEndDriven.WinForms.Paint.Ports;

/// <summary>
/// 双缓冲启用（owner-draw 前置）：<see cref="Control.SetStyle"/> 与 <c>DoubleBuffered</c> 均为受保护成员，
/// 经受控反射启用；失败 ⇒ 返回 false + 结构原因（禁静默）。
/// <para>SetStyle 反射单源 = <see cref="ControlStyleAccess"/>（与属性面透明背景共用，不再各缓存一份 MethodInfo）。</para>
/// </summary>
public static class SkinDoubleBuffer
{
    private static readonly PropertyInfo? DoubleBufferedProperty = typeof(Control).GetProperty(
        "DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> Enabled = new();
    private static readonly object EnabledMarker = new();

    /// <summary>已被置为「不绘制」的控件 → 进入前样式快照（<see cref="TryRestorePainting"/> 精确归还）。</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, PaintFreeSnapshot> PaintFree = new();

    private sealed class PaintFreeSnapshot
    {
        internal bool Opaque;
        internal bool UserPaint;
    }

    /// <summary>尝试启用双缓冲（幂等；已启用 ⇒ 直接成功，不再重复反射）；失败 ⇒ <c>false</c> 并给出原因码。</summary>
    /// <param name="control">目标控件（null ⇒ 失败原因 <c>control-null</c>）。</param>
    /// <param name="reason">失败原因码（成功 ⇒ null）。</param>
    public static bool TryEnable(Control? control, out string? reason)
    {
        reason = null;
        if (control is null)
        {
            reason = "control-null";
            return false;
        }

        if (Enabled.TryGetValue(control, out _)) return true;

        if (!ControlStyleAccess.Available || DoubleBufferedProperty is null)
        {
            reason = "reflection-unavailable";
            return false;
        }

        try
        {
            if (!ControlStyleAccess.TrySetStyle(
                    control, ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true))
            {
                reason = "reflection-failed";
                return false;
            }

            DoubleBufferedProperty.SetValue(control, true);
            Enabled.Add(control, EnabledMarker);
            return true;
        }
        catch (Exception ex)
        {
            reason = "reflection-failed:" + ex.GetType().Name;
            return false;
        }
    }

    /// <summary>
    /// 置为「不绘制命中区」（整窗合成路径）：<see cref="ControlStyles.Opaque"/> 不擦底 +
    /// <see cref="ControlStyles.UserPaint"/> 不自绘 ⇒ 控件矩形的像素全部透出父级（合成层）。
    /// <para>只对 owner-draw 通道控件调用；原生控件（Button/Label 等）自绘是实现的一部分，置位会抹掉其内容。</para>
    /// </summary>
    /// <param name="control">目标控件（null ⇒ 失败原因 <c>control-null</c>）。</param>
    /// <param name="reason">失败原因码（成功 ⇒ null）。</param>
    public static bool TryMakeNonPainting(Control? control, out string? reason)
    {
        reason = null;
        if (control is null)
        {
            reason = "control-null";
            return false;
        }

        if (PaintFree.TryGetValue(control, out _)) return true;
        if (!ControlStyleAccess.Available
            || !ControlStyleAccess.TryGetStyle(control, ControlStyles.Opaque, out var opaque)
            || !ControlStyleAccess.TryGetStyle(control, ControlStyles.UserPaint, out var userPaint))
        {
            reason = "reflection-unavailable";
            return false;
        }

        if (!ControlStyleAccess.TrySetStyle(control, ControlStyles.Opaque | ControlStyles.UserPaint, true))
        {
            reason = "reflection-failed";
            return false;
        }

        PaintFree.Add(control, new PaintFreeSnapshot { Opaque = opaque, UserPaint = userPaint });
        return true;
    }

    /// <summary>归还平台默认绘制（幂等；未置过 ⇒ 直接成功）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="reason">失败原因码（成功 ⇒ null）。</param>
    public static bool TryRestorePainting(Control? control, out string? reason)
    {
        reason = null;
        if (control is null || !PaintFree.TryGetValue(control, out var snapshot)) return true;
        if (!ControlStyleAccess.Available)
        {
            reason = "reflection-unavailable";
            return false;
        }

        if (!ControlStyleAccess.TrySetStyle(control, ControlStyles.Opaque, snapshot.Opaque)
            || !ControlStyleAccess.TrySetStyle(control, ControlStyles.UserPaint, snapshot.UserPaint))
        {
            reason = "reflection-failed";
            return false;
        }

        PaintFree.Remove(control);
        control.Invalidate();
        return true;
    }
}
