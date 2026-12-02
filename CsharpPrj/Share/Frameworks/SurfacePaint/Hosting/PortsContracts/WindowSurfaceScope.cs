#nullable enable

using System;
using Card.Surface.Contract.Scene;
using MathematicalAlgorithms.Surface;
using Share.SurfacePaint.Carrier;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 单窗口表面作用域：视口 / DPI / 几何代次的窗口级唯一视图。
/// <para>多窗口各持一份；进程级 <see cref="SurfaceViewportRegistry"/> 只作迁移期兜底，
/// 不再是运行期写入点（否则两个窗口会互相覆盖 bounds/DPI/quality）。</para>
/// </summary>
public interface IWindowSurfaceScope
{
    /// <summary>本窗口的命名空间键（含 DPI 与几何代次）。</summary>
    WindowSurfaceKey Key { get; }

    /// <summary>本窗口视口快照（不可成像 ⇒ 显式 Unavailable + 原因码）。</summary>
    SurfaceViewportState Viewport { get; }

    /// <summary>帧格式协商：有效请求只归一并放行；无效请求回落本窗口当前格式。</summary>
    SurfaceFrameFormat Negotiate(in SurfaceFrameFormat requested);

    /// <summary>客户区尺寸变化（DIP 声明口径；像素换算经 <see cref="UiScale"/> 唯一出口）。</summary>
    void OnResize(in SurfaceRectDip newClient);

    /// <summary>窗口所在屏幕 DPI 变化（≤0 按 <see cref="SurfaceFrameFormat.FallbackDpi"/> 归一）。</summary>
    void OnDpiChanged(int newDpi);
}

/// <summary>
/// <see cref="IWindowSurfaceScope"/> 的默认实现（载体无关）：尺寸以 DIP 持有，像素按当前 DPI 派生。
/// <para>写入口只有构造、<see cref="OnResize"/>、<see cref="OnDpiChanged"/>；读侧在锁内复制一致快照。
/// 几何变化只在值真的变化时递增代次，避免 resize 抖动把缓存整片作废。</para>
/// </summary>
public sealed class WindowSurfaceScope : IWindowSurfaceScope
{
    private const string InvalidViewportReason = "invalid-viewport";

    private readonly object _gate = new();
    private readonly string _windowId;
    private readonly string _quality;
    private SurfaceRectDip _clientDip;
    private int _dpi;
    private int _widthPx;
    private int _heightPx;
    private long _geometryRevision;

    /// <summary>按窗口初始事实构造。</summary>
    /// <param name="windowId">窗口唯一 id（空 ⇒ 创建失败，禁匿名窗口）。</param>
    /// <param name="dpi">初始 DPI（≤0 归一到 <see cref="SurfaceFrameFormat.FallbackDpi"/>）。</param>
    /// <param name="clientDip">客户区（DIP）。</param>
    /// <param name="quality">质量档（空 ⇒ <see cref="SurfacePresentationSettings.Default"/> 的口径）。</param>
    public WindowSurfaceScope(string windowId, int dpi, in SurfaceRectDip clientDip, string? quality)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowId);
        _windowId = windowId;
        _dpi = NormalizeDpi(dpi);
        _quality = NormalizeQuality(quality);
        ApplyClientLocked(clientDip);
    }

    /// <inheritdoc />
    public WindowSurfaceKey Key
    {
        get
        {
            lock (_gate)
            {
                return new WindowSurfaceKey(
                    _windowId, _dpi, _widthPx, _heightPx, _quality, _geometryRevision);
            }
        }
    }

    /// <inheritdoc />
    public SurfaceViewportState Viewport
    {
        get
        {
            lock (_gate)
            {
                return _widthPx > 0 && _heightPx > 0
                    ? new SurfaceViewportState(_widthPx, _heightPx, _dpi, _quality, true, string.Empty)
                    : SurfaceViewportState.Unavailable(InvalidViewportReason);
            }
        }
    }

    /// <inheritdoc />
    public SurfaceFrameFormat Negotiate(in SurfaceFrameFormat requested)
    {
        if (requested.IsValid) return requested.Normalized();

        lock (_gate)
        {
            return new SurfaceFrameFormat(_widthPx, _heightPx, _dpi);
        }
    }

    /// <inheritdoc />
    public void OnResize(in SurfaceRectDip newClient)
    {
        lock (_gate)
        {
            var previousWidth = _widthPx;
            var previousHeight = _heightPx;
            ApplyClientLocked(newClient);
            if (previousWidth != _widthPx || previousHeight != _heightPx) _geometryRevision++;
        }
    }

    /// <inheritdoc />
    public void OnDpiChanged(int newDpi)
    {
        var normalized = NormalizeDpi(newDpi);
        lock (_gate)
        {
            if (normalized == _dpi) return;

            _dpi = normalized;
            // 同一 DIP 客户区在新 DPI 下换算出新的像素尺寸：旧代贴图不得跨版本复用。
            ApplyClientLocked(_clientDip);
            _geometryRevision++;
        }
    }

    private void ApplyClientLocked(in SurfaceRectDip clientDip)
    {
        _clientDip = clientDip;
        if (!IsUsable(clientDip))
        {
            _widthPx = 0;
            _heightPx = 0;
            return;
        }

        var ui = UiScale.FromDpi(_dpi);
        _widthPx = Math.Max(0, ui.DipToPxRound(clientDip.W));
        _heightPx = Math.Max(0, ui.DipToPxRound(clientDip.H));
    }

    private static bool IsUsable(in SurfaceRectDip rect)
        => float.IsFinite(rect.W) && float.IsFinite(rect.H) && rect.W > 0f && rect.H > 0f;

    private static int NormalizeDpi(int dpi)
        => dpi > 0 ? dpi : SurfaceFrameFormat.FallbackDpi;

    private static string NormalizeQuality(string? quality)
        => string.IsNullOrWhiteSpace(quality)
            ? SurfacePresentationSettings.Default.NormalizedQuality
            : quality.Trim();
}
