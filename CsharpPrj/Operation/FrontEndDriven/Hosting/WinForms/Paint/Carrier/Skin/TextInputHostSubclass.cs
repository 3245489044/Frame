#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Adapter;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// P2b 子类化宿主面（**唯一原生接管点**）：EDIT 客户区不再用不透明刷擦除，
/// 改为贴「控件下方真实像素」静态快照；文字/光标/选区/IME 仍由原生 EDIT 绘制。
/// <para>只接管 face 像素：不碰 WM_IME_*，不改文本/选区/滚动模型；快照缺失即回退原生擦除（P1）。</para>
/// <para>能力门在载体预设（<c>SupportsSubclassHost</c>），本类不按控件族分支；RichEdit 不进入安装。</para>
/// </summary>
internal sealed class TextInputHostSubclass : NativeWindow
{
    private const int WmEraseBkgnd = 0x0014;
    private const int WmSize = 0x0005;
    private const int WmMove = 0x0003;
    private const int WmDpiChanged = 0x02E0;
    private const int WmThemeChanged = 0x031A;

    private const int WmCtlColorEdit = 0x0133;
    private const int WmCtlColorStatic = 0x0138;
    private const int Transparent = 1;
    private const int HollowBrush = 5;

    private static readonly ConditionalWeakTable<Control, TextInputHostSubclass> Installed = new();
    private static readonly Dictionary<IntPtr, TextInputHostSubclass> ByChild = new();
    private static readonly Dictionary<IntPtr, ParentHook> ParentHooks = new();

    private readonly Control _control;
    private Bitmap? _backdrop;
    private Size _size;
    private int _dpi;
    private long _generation = long.MinValue;
    private bool _dirty = true;
    private bool _capturing;
    private bool _captureFailedLogged;
    private long _lastCaptureMs;

    private TextInputHostSubclass(Control control) => _control = control;

    /// <summary>安装（幂等）；控件未建句柄时等 HandleCreated。</summary>
    /// <param name="control">目标文本控件。</param>
    internal static void Install(Control control)
    {
        if (control.IsDisposed) return;
        if (Installed.TryGetValue(control, out _)) return;

        var state = new TextInputHostSubclass(control);
        Installed.Add(control, state);
        control.HandleCreated += state.OnHandleCreated;
        control.HandleDestroyed += state.OnHandleDestroyed;
        control.ParentChanged += state.OnParentChanged;

        if (control.IsHandleCreated) state.OnHandleCreated(control, EventArgs.Empty);
    }

    /// <summary>卸载并恢复原生过程（幂等）。</summary>
    /// <param name="control">目标文本控件。</param>
    internal static void Detach(Control control)
    {
        if (!Installed.TryGetValue(control, out var state)) return;
        Installed.Remove(control);
        control.HandleCreated -= state.OnHandleCreated;
        control.HandleDestroyed -= state.OnHandleDestroyed;
        control.ParentChanged -= state.OnParentChanged;
        state.DisposeState();
    }

    private void OnHandleCreated(object? sender, EventArgs e)
    {
        if (_control.IsDisposed) return;
        AssignHandle(_control.Handle);
        lock (ByChild) ByChild[_control.Handle] = this;
        HookParent();
        _dirty = true;
    }

    private void OnHandleDestroyed(object? sender, EventArgs e)
    {
        _backdrop?.Dispose();
        _backdrop = null;
        if (Handle != IntPtr.Zero) ReleaseHandle();
        lock (ByChild) ByChild.Remove(_control.Handle);
    }

    private void OnParentChanged(object? sender, EventArgs e) => HookParent();

    private void DisposeState()
    {
        _backdrop?.Dispose();
        _backdrop = null;
        if (Handle != IntPtr.Zero) ReleaseHandle();
        lock (ByChild) ByChild.Remove(_control.Handle);
        UnhookParent();
    }

    /// <inheritdoc />
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmEraseBkgnd)
        {
            try
            {
                if (TryPaintBackdrop(m.WParam))
                {
                    m.Result = (IntPtr)1;
                    return;
                }
            }
            catch (Exception error)
            {
                LogOnce("TextInputHostSubclass_erase_failed", error.GetType().Name);
            }
        }
        else if (m.Msg is WmSize or WmMove or WmDpiChanged or WmThemeChanged)
        {
            _dirty = true;
        }

        base.WndProc(ref m);
    }

    private bool TryPaintBackdrop(IntPtr hdc)
    {
        if (hdc == IntPtr.Zero || !EnsureBackdrop()) return false;
        using var graphics = Graphics.FromHdc(hdc);
        graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;

        // 采样位图已按客户区原点对齐（实测裁切会带入自身边框像素，出现白边）。
        graphics.DrawImageUnscaled(_backdrop!, 0, 0);
        return true;
    }

    private bool EnsureBackdrop()
    {
        if (_capturing || _control.IsDisposed) return _backdrop is not null;

        var size = _control.ClientSize;
        if (size.Width <= 0 || size.Height <= 0) return false;

        var dpi = _control.DeviceDpi;
        var generation = SurfaceRefreshHost.LookupSnapshot(_control.FindForm()).Snapshot?.Generation ?? -1L;
        var now = Environment.TickCount64;
        if (!_dirty && _backdrop is not null && _size == size && _dpi == dpi)
        {
            // 静态面：同几何下 60ms 内不重复抓取，避免动画/悬停把文本控件拖进每帧采样。
            if (_generation == generation || now - _lastCaptureMs < 60) return true;
        }

        _capturing = true;
        try
        {
            if (!WinFormsSurfaceBackdropSampler.TryCapture(_control, out var bitmap, out var reason) || bitmap is null)
            {
                LogOnce("TextInputHostSubclass_backdrop_unavailable", reason);
                return _backdrop is not null && _size == size;
            }

            _backdrop?.Dispose();
            _backdrop = bitmap;
            _size = size;
            _dpi = dpi;
            _generation = generation;
            _lastCaptureMs = now;
            _dirty = false;
            return true;
        }
        catch (Exception error)
        {
            LogOnce("TextInputHostSubclass_capture_failed", error.GetType().Name);
            return _backdrop is not null && _size == size;
        }
        finally
        {
            _capturing = false;
        }
    }

    private void LogOnce(string messageId, string reason)
    {
        if (_captureFailedLogged) return;
        _captureFailedLogged = true;
        FrontEndDrivenLog.Log(messageId, new { reason });
    }

    private void HookParent()
    {
        var parent = _control.Parent;
        if (parent is null || parent.IsDisposed || !parent.IsHandleCreated) return;

        lock (ParentHooks)
        {
            if (!ParentHooks.TryGetValue(parent.Handle, out var hook))
            {
                hook = new ParentHook(parent);
                hook.AssignHandle(parent.Handle);
                ParentHooks[parent.Handle] = hook;
            }

            hook.Add(this);
        }
    }

    private void UnhookParent()
    {
        var parent = _control.Parent;
        if (parent is null) return;

        lock (ParentHooks)
        {
            if (!ParentHooks.TryGetValue(parent.Handle, out var hook)) return;
            if (hook.Remove(this)) ParentHooks.Remove(parent.Handle);
        }
    }

    /// <summary>父窗钩子：只把目标 EDIT 的 WM_CTLCOLOREDIT 改为透明背景 + 空心刷，其他消息原样转发。</summary>
    private sealed class ParentHook : NativeWindow
    {
        private readonly Control _parent;
        private readonly HashSet<TextInputHostSubclass> _children = new();

        internal ParentHook(Control parent) => _parent = parent;

        internal void Add(TextInputHostSubclass child) { lock (_children) _children.Add(child); }

        internal bool Remove(TextInputHostSubclass child)
        {
            lock (_children)
            {
                _children.Remove(child);
                return _children.Count == 0;
            }
        }

        protected override void WndProc(ref Message m)
        {
            try
            {
                if ((m.Msg == WmCtlColorEdit || m.Msg == WmCtlColorStatic)
                    && m.LParam != IntPtr.Zero
                    && TryGet((IntPtr)m.LParam, out var child))
                {
                    var hdc = m.WParam;
                    SetBkMode(hdc, Transparent);
                    SetTextColor(hdc, ColorTranslator.ToWin32(child._control.ForeColor));
                    m.Result = GetStockObject(HollowBrush);
                    return;
                }
            }
            catch
            {
                // 原生回调异常会终止进程；失败即回退父窗原过程。
            }

            base.WndProc(ref m);
        }

        private static bool TryGet(IntPtr handle, out TextInputHostSubclass child)
        {
            lock (ByChild)
            {
                if (ByChild.TryGetValue(handle, out var found))
                {
                    child = found;
                    return true;
                }

                child = null!;
                return false;
            }
        }

        protected override void OnHandleChange()
        {
            base.OnHandleChange();
            if (Handle == IntPtr.Zero) return;
            lock (ParentHooks)
            {
                if (!ParentHooks.ContainsKey(Handle)) ParentHooks[Handle] = this;
            }
        }
    }

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern int SetTextColor(IntPtr hdc, int color);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);
}
