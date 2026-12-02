#nullable enable

using System;
using System.Reflection;
using System.Windows.Forms;

namespace FrontEndDriven.WinForms.Paint.Carrier.Foundation;

/// <summary>
/// <see cref="Control.SetStyle"/> / <see cref="Control.GetStyle"/> 的唯一反射入口。
/// <para>两者均为 protected；载体侧（投影器的透明背景、双缓冲的绘制样式）共用本入口，
/// 避免各文件各自缓存一份 MethodInfo（能力声明仍由 <c>SurfaceControlFamilySpec</c> 单一提供）。</para>
/// </summary>
internal static class ControlStyleAccess
{
    private static readonly MethodInfo? SetStyleMethod = typeof(Control).GetMethod(
        "SetStyle",
        BindingFlags.Instance | BindingFlags.NonPublic,
        binder: null,
        types: new[] { typeof(ControlStyles), typeof(bool) },
        modifiers: null);

    private static readonly MethodInfo? GetStyleMethod = typeof(Control).GetMethod(
        "GetStyle",
        BindingFlags.Instance | BindingFlags.NonPublic,
        binder: null,
        types: new[] { typeof(ControlStyles) },
        modifiers: null);

    /// <summary>反射是否可用（不可用 ⇒ 调用方显式降级，禁静默当成已启用）。</summary>
    internal static bool Available => SetStyleMethod is not null;

    /// <summary>设置控件样式位；反射不可用或调用失败 ⇒ false（不抛）。</summary>
    internal static bool TrySetStyle(Control control, ControlStyles styles, bool value)
    {
        if (control is null || SetStyleMethod is null) return false;
        try
        {
            SetStyleMethod.Invoke(control, new object[] { styles, value });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>读取控件样式位；反射不可用或调用失败 ⇒ false（不抛）。</summary>
    internal static bool TryGetStyle(Control control, ControlStyles styles, out bool value)
    {
        value = false;
        if (control is null || GetStyleMethod is null) return false;
        try
        {
            value = (bool)GetStyleMethod.Invoke(control, new object[] { styles })!;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
