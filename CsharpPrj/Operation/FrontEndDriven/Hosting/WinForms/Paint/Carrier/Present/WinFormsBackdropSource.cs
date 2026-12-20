#nullable enable

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using Share.SurfacePaint.Hosting.Backdrop;
using SurfacePaint.Contracts;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 背板内容来源的 WinForms 实现：页场解析与 <c>WM_PRINT</c> 控件树落笔。
/// <para>本类只提供载体能力；缓存、分类、退休与失败态由层 2 <see cref="BackdropFrameProducer"/> 负责。</para>
/// </summary>
internal sealed class WinFormsBackdropSource : IBackdropContentSource
{
    private readonly Form _form;
    private readonly object _pageFieldGate = new();
    private Bitmap? _pageFieldCopy;
    private long _pageFieldGeneration = -1;
    private Size _pageFieldSize;

    internal WinFormsBackdropSource(Form form) => _form = form;

    public bool IsReady => !_form.IsDisposed && _form.IsHandleCreated;

    public Size ClientSizePx => _form.ClientSize;

    public int Dpi => _form.DeviceDpi;

    public bool TryGetScreenOrigin(out Point origin, out Exception? error)
    {
        try
        {
            origin = _form.PointToScreen(Point.Empty);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            origin = Point.Empty;
            error = ex;
            return false;
        }
    }

    public Color PageBaseColor => _form.BackColor;

    public Bitmap? ResolvePageField(Size size, out string state)
    {
        var lookup = SurfaceRefreshHost.LookupSnapshot(_form);
        var snapshot = lookup.Snapshot;
        if (snapshot is null)
        {
            ReleasePageFieldCopy();
            state = SurfaceReasonCode.PageFieldText(
                lookup.Kind == SurfaceRefreshHost.SurfaceSnapshotKind.NoHost
                    ? SurfacePageFieldState.NoHost
                    : SurfacePageFieldState.Absent);
            return null;
        }

        lock (_pageFieldGate)
        {
            if (_pageFieldCopy is not null
                && _pageFieldGeneration == snapshot.Generation
                && _pageFieldSize == size)
            {
                state = SurfaceReasonCode.PageFieldText(SurfacePageFieldState.Applied);
                return _pageFieldCopy;
            }

            var copy = snapshot.ClonePageField();
            if (copy is null)
            {
                ReleasePageFieldCopyCore();
                state = SurfaceReasonCode.PageFieldText(SurfacePageFieldState.Absent);
                return null;
            }

            if (copy.Width != size.Width || copy.Height != size.Height)
            {
                copy.Dispose();
                ReleasePageFieldCopyCore();
                state = SurfaceReasonCode.PageFieldText(SurfacePageFieldState.SizeMismatch);
                return null;
            }

            _pageFieldCopy?.Dispose();
            _pageFieldCopy = copy;
            _pageFieldGeneration = snapshot.Generation;
            _pageFieldSize = size;
            state = SurfaceReasonCode.PageFieldText(SurfacePageFieldState.Applied);
            return _pageFieldCopy;
        }
    }

    private void ReleasePageFieldCopy()
    {
        lock (_pageFieldGate)
        {
            ReleasePageFieldCopyCore();
        }
    }

    private void ReleasePageFieldCopyCore()
    {
        _pageFieldCopy?.Dispose();
        _pageFieldCopy = null;
        _pageFieldGeneration = -1;
        _pageFieldSize = default;
    }

    /// <summary>
    /// 控件树落笔（声明来源唯一实现）：按 z 序从底到顶逐控件 <c>WM_PRINT</c>。
    /// <para>玻璃面及其子树被排除——它们属于本层自身/前景，采进来会让同一像素有两个写者。</para>
    /// </summary>
    public void PaintLayers(Graphics canvas, Size canvasSize, SurfaceBackdropKind source, ref BackdropLayerResult result)
    {
        Point formOrigin;
        try
        {
            formOrigin = _form.PointToScreen(Point.Empty);
        }
        catch (Exception ex)
        {
            result.Failed++;
            result.FirstFailure = ex.GetType().Name;
            return;
        }

        if (source == SurfaceBackdropKind.WindowComposite)
        {
            for (var i = _form.Controls.Count - 1; i >= 0; i--)
            {
                PaintControl(_form.Controls[i], canvas, formOrigin, canvasSize, 0, excludeGlass: true, ref result);
            }

            return;
        }

        // 父面板合成：取面积最大的可见顶层容器作为父面（页面面板），其子树即「控件树」。
        Control? parent = null;
        long bestArea = -1;
        for (var i = 0; i < _form.Controls.Count; i++)
        {
            var child = _form.Controls[i];
            if (!child.Visible || child.Width <= 0 || child.Height <= 0)
            {
                continue;
            }

            var area = (long)child.Width * child.Height;
            if (area > bestArea)
            {
                bestArea = area;
                parent = child;
            }
        }

        if (parent is not null)
        {
            PaintControl(parent, canvas, formOrigin, canvasSize, 0,
                excludeGlass: SkinDecorator.IsGlassSurface(parent), ref result);
        }
    }

    private static void PaintControl(
        Control control, Graphics canvas, Point formOrigin, Size canvasSize, int depth,
        bool excludeGlass, ref BackdropLayerResult result)
    {
        if (depth > 64)
        {
            result.Failed++;
            result.FirstFailure ??= "DepthLimit";
            return;
        }

        if (control is null || control.IsDisposed || !control.Visible
            || control.Width <= 0 || control.Height <= 0)
        {
            return;
        }

        if (excludeGlass && SkinDecorator.IsGlassSurface(control))
        {
            result.Excluded++;
            return;
        }

        Rectangle rect;
        try
        {
            var screen = control.PointToScreen(Point.Empty);
            rect = new Rectangle(
                screen.X - formOrigin.X, screen.Y - formOrigin.Y, control.Width, control.Height);
        }
        catch (Exception ex)
        {
            result.Failed++;
            result.FirstFailure ??= ex.GetType().Name;
            return;
        }

        if (!rect.IntersectsWith(new Rectangle(0, 0, canvasSize.Width, canvasSize.Height)))
        {
            return;
        }

        try
        {
            _ = control.Handle;
            using var snip = new Bitmap(control.Width, control.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(snip))
            {
                var hdc = graphics.GetHdc();
                try
                {
                    SendMessage(control.Handle, WmPrint, hdc, (IntPtr)(PrfClient | PrfEraseBackground));
                }
                finally
                {
                    graphics.ReleaseHdc(hdc);
                }
            }

            canvas.DrawImageUnscaled(snip, rect.X, rect.Y);
            result.Painted++;
            result.CopyBytes += 8L * control.Width * control.Height;
        }
        catch (Exception ex)
        {
            result.Failed++;
            result.FirstFailure ??= ex.GetType().Name;
        }

        for (var i = control.Controls.Count - 1; i >= 0; i--)
        {
            PaintControl(control.Controls[i], canvas, formOrigin, canvasSize, depth + 1, true, ref result);
        }
    }

    private const int WmPrint = 0x0317;
    private const int PrfClient = 0x00000004;
    private const int PrfEraseBackground = 0x00000008;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
