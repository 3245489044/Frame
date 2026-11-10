#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// 飞行层（引力驱动 UI 第三路）：把快照里**已经烘好的卡面位图**按坐标贴到窗口之上的自绘覆盖层。
/// <para><b>只做两件事</b>：飞行期贴图 + 落位时一次性写回布局。不做输入（<see cref="CardDragSession"/>）、不做物理积分。</para>
/// <para><b>像素来源唯一</b>：调用方传入的 <c>carriedFace</c>（帧快照 <c>SurfaceCardFace.Face</c>）。本层在
/// <see cref="BeginFlight"/> 时 <c>Clone</c> 一次并独占释放，**从不**向快照借图、从不重新渲染、从不对每帧取 Face。</para>
/// <para><b>零 Compose</b>：飞行期只移动覆盖层窗口（<c>SetWindowPos</c>），不调 <c>MarkDirty</c>、不 <c>Invalidate</c> 父窗体、
/// 不触碰 <c>SurfaceFrameComposer</c>；落位时才 <c>MarkDirty("surface-layout")</c> 一次，补一帧正确渲染。</para>
/// <para><b>为什么不是普通子控件</b>：WinForms 的透明子控件只透出**父控件背景**，不会透出同层兄弟卡片；
/// 飞行路径扫过别的卡时会露出窗体底色。故覆盖层是 owner 归属的 32bpp 逐像素 alpha 分层窗口
/// （<c>WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT</c>）。</para>
/// <para><b>双缓冲</b>：内容先合成到一张离屏 premultiplied 位图，再经 <c>UpdateLayeredWindow</c> 原子换页；
/// 飞行期内容不变，故每次推进只有窗口位移、零像素重绘。</para>
/// <para>线程：仅 UI 线程使用（与 <see cref="SurfaceRefreshHost"/> 同线程）。</para>
/// </summary>
internal sealed class CardFlightLayer
{
    /// <summary>进程内单例（UI 线程）。</summary>
    internal static readonly CardFlightLayer Instance = new();

    /// <summary>活动期时钟源名（飞行期同样抑制光照/指针标脏，避免整帧 Compose）。</summary>
    internal const string ClockSource = "card-flight";

    private readonly Dictionary<int, Flight> _flights = new();
    private readonly Dictionary<int, Control> _cards = new();

    private long _beginCount;
    private long _endCount;
    private long _degradeCount;
    private long _updateCount;

    private CardFlightLayer()
    {
    }

    /// <summary>在飞卡片数（诊断）。</summary>
    internal int ActiveCount => _flights.Count;

    /// <summary>累计飞行次数（诊断）。</summary>
    internal long BeginCount => _beginCount;

    /// <summary>累计落位次数（诊断）。</summary>
    internal long EndCount => _endCount;

    /// <summary>累计降级次数（诊断：无卡面 / 无宿主窗口 / 覆盖层创建失败）。</summary>
    internal long DegradeCount => _degradeCount;

    /// <summary>飞行期累计位移次数（诊断；这些位移**不产生任何 Compose**）。</summary>
    internal long UpdateCount => _updateCount;

    /// <summary>
    /// 卡键 → 控件绑定（落位写回布局、飞行期摘除旧位置外阴影都需要真实控件）。
    /// <para>可在挂载后绑定一次；未绑定时飞行仍可进行，但落位不写布局、旧位置阴影也无法摘除（记降级）。</para>
    /// </summary>
    internal void Bind(int cardId, Control card)
    {
        ArgumentNullException.ThrowIfNull(card);
        _cards[cardId] = card;
    }

    /// <summary>解除绑定（控件销毁前调用）。</summary>
    internal void Unbind(int cardId) => _cards.Remove(cardId);

    // ── 对外接口（另两路按此接线）────────────────────────────────────────────

    /// <summary>
    /// 开始飞行：克隆一次卡面、摘掉原控件（连同父画布"外阴影溢出"）、起覆盖层。
    /// </summary>
    /// <param name="cardId">卡键（调用方自有句柄；飞行层只当字典键，不解析语义）。</param>
    /// <param name="startBounds">起始矩形（**窗口客户区 DIP**，96 基准；与 <c>SurfaceCardFace.Bounds</c> 同口径）。</param>
    /// <param name="carriedFace">该卡的预烘卡面（帧快照 <c>SurfaceCardFace.Face</c>）；本层会 Clone，调用方仍拥有原图。</param>
    /// <returns>true = 已起飞行层；false = 降级透传（不改飞行层、不隐藏控件）。</returns>
    internal bool BeginFlight(int cardId, Rectangle startBounds, Bitmap? carriedFace)
        => BeginFlight(cardId, ResolveCard(cardId), startBounds, carriedFace);

    /// <summary>
    /// 开始飞行（同时绑定控件）：<paramref name="card"/> = 该卡对应的真实控件，
    /// 落位写回布局、飞行期摘除旧位置外阴影都需要它。
    /// </summary>
    internal bool BeginFlight(int cardId, Control? card, Rectangle startBounds, Bitmap? carriedFace)
    {
        var form = card?.FindForm();
        if (form is null || form.IsDisposed)
        {
            Degrade(cardId, "owner-missing", startBounds, carriedFace);
            return false;
        }

        if (carriedFace is null || carriedFace.Width <= 0 || carriedFace.Height <= 0)
        {
            // 没有可用卡面 ⇒ 不改飞行层、直接透传（调用方继续走普通渲染路径）。
            Degrade(cardId, "face-unavailable", startBounds, carriedFace);
            return false;
        }

        if (_flights.TryGetValue(cardId, out var stale))
        {
            // 同一卡重复起飞：先收掉旧层，避免残留两个覆盖窗口。
            _flights.Remove(cardId);
            stale.Dispose();
            CarrierActivityClock.Release(ClockSource);
        }

        if (card is not null) _cards[cardId] = card;

        Bitmap clone;
        try
        {
            clone = (Bitmap)carriedFace.Clone();
        }
        catch (Exception ex)
        {
            Degrade(cardId, "face-clone-failed:" + ex.GetType().Name, startBounds, carriedFace);
            return false;
        }

        FlightOverlay? created = null;
        Flight? flight = null;
        try
        {
            var dpi = BorderUnits.NormalizeDpi(form.DeviceDpi);
            var location = FaceScreenLocation(form, startBounds, clone.Size, dpi);
            created = new FlightOverlay();
            created.Show(form);
            // 离屏 premultiplied 面只在装填时用一次（UpdateLayeredWindow 会拷贝像素），用完立刻释放。
            using (var content = BuildPremultiplied(clone))
            {
                ApplyContent(created.Handle, content, location);
            }

            flight = new Flight(cardId, card, form, clone, created, startBounds, dpi,
                CurrentGeneration(form));
            created = null;

            // 摘掉原控件：其自身 Paint 与父画布"外阴影溢出"通道都以 Visible 为参与条件
            // （SkinDecorator.PaintShadowBands: `if (!child.Visible || ...) continue;`），
            // 隐藏即可同时停掉"旧位置卡面"与"旧位置阴影"，无需改动 SkinDecorator。
            // VisibleChanged 会触发 SkinDecorator.InvalidateShadowBand → 父画布重绘旧阴影带。
            if (card is not null && card.Visible) card.Visible = false;

            _flights[cardId] = flight;
            _beginCount++;
            CarrierActivityClock.Acquire(ClockSource);

            FrontEndDrivenLog.Log("card.flight.begin", new
            {
                card = cardId,
                face = new { w = clone.Width, h = clone.Height },
                bounds = new { startBounds.X, startBounds.Y, startBounds.Width, startBounds.Height },
                dpi,
                generation = flight.StartGeneration,
                bound = card is not null,
            });
            return true;
        }
        catch (Exception ex)
        {
            flight?.Dispose();
            if (created is not null && !created.IsDisposed) created.Close();
            clone.Dispose();
            Degrade(cardId, "overlay-failed:" + ex.GetType().Name + ":" + ex.Message, startBounds, carriedFace);
            return false;
        }
    }

    /// <summary>
    /// 推进飞行：只移动覆盖层窗口（**零像素重绘、零 Compose**）。
    /// </summary>
    /// <param name="cardId">卡键。</param>
    /// <param name="bounds">当前矩形（窗口客户区 DIP）。</param>
    internal void UpdateFlight(int cardId, Rectangle bounds)
    {
        if (!_flights.TryGetValue(cardId, out var flight) || flight.Overlay is null) return;

        var form = flight.Owner;
        if (form.IsDisposed)
        {
            // 窗口已销毁：静默收尾，避免下一条 tick 继续写已失效 HWND。
            EndFlight(cardId, bounds);
            return;
        }

        var location = FaceScreenLocation(form, bounds, flight.Face.Size, flight.Dpi);
        if (MoveOverlay(flight.Overlay.Handle, location))
        {
            flight.Bounds = bounds;
            flight.UpdateCount++;
            _updateCount++;
        }
    }

    /// <summary>
    /// 结束飞行并落位：收覆盖层 → 恢复控件 → **一次性**写回布局 → 补一帧正确渲染。
    /// </summary>
    /// <param name="cardId">卡键。</param>
    /// <param name="finalBounds">最终矩形（窗口客户区 DIP）。</param>
    internal void EndFlight(int cardId, Rectangle finalBounds)
    {
        if (!_flights.TryGetValue(cardId, out var flight))
        {
            FrontEndDrivenLog.Log("card.flight.end.unknown", new { card = cardId });
            return;
        }

        _flights.Remove(cardId);
        _endCount++;

        var form = flight.Owner;
        var card = flight.Card;
        // 飞行期是否有新快照（每次 Compose 都会推进 generation）：用于"零 Compose"取证。
        var generationNow = form.IsDisposed ? -1 : CurrentGeneration(form);

        // 1) 收覆盖层（先撤像素，再让控件出现，避免"两层同时在"的一帧）。
        flight.Dispose();

        // 2) 一次性写回布局：只写 left/top/width/height 这类布局属性，飞行期从不逐帧写。
        var written = false;
        if (card is not null && !card.IsDisposed && !form.IsDisposed)
        {
            try
            {
                card.Bounds = ToParentBounds(form, card, finalBounds, flight.Dpi);
                if (!card.Visible) card.Visible = true;   // 恢复：自身 Paint 与父画布外阴影溢出同时回到参与集合
                written = true;
            }
            catch (Exception ex)
            {
                FrontEndDrivenLog.Log("card.flight.writeback.failed", new { card = cardId, error = ex.GetType().Name });
            }
        }

        // 3) 补一帧：终点坐标进布局后必须有一次正确重渲（面按新位置重新采样背景/层级）。
        if (written)
        {
            SurfaceRefreshHost.MarkDirty(card, "surface-layout");
            card!.Invalidate();
        }

        CarrierActivityClock.Release(ClockSource);

        FrontEndDrivenLog.Log("card.flight.end", new
        {
            card = cardId,
            updates = flight.UpdateCount,
            composeDelta = generationNow < 0 ? -1 : generationNow - flight.StartGeneration,
            writeback = written ? "bounds" : "skipped",
            refreshed = written,
            bounds = new { finalBounds.X, finalBounds.Y, finalBounds.Width, finalBounds.Height },
        });
    }

    /// <summary>放弃飞行（取消/异常）：不写布局，把控件放回原位。</summary>
    internal void CancelFlight(int cardId)
    {
        if (!_flights.TryGetValue(cardId, out var flight)) return;
        _flights.Remove(cardId);
        var card = flight.Card;
        flight.Dispose();
        if (card is { IsDisposed: false } && !card.Visible)
        {
            try { card.Visible = true; } catch (ObjectDisposedException) { /* 控件已销毁 */ }
        }

        CarrierActivityClock.Release(ClockSource);
        FrontEndDrivenLog.Log("card.flight.cancel", new { card = cardId, updates = flight.UpdateCount });
    }

    // ── 内部实现 ───────────────────────────────────────────────────────────────

    private Control? ResolveCard(int cardId) => _cards.TryGetValue(cardId, out var card) ? card : null;

    private static long CurrentGeneration(Form form)
        => SurfaceRefreshHost.SnapshotOf(form)?.Generation ?? 0;

    private void Degrade(int cardId, string reason, Rectangle bounds, Bitmap? face)
    {
        _degradeCount++;
        FrontEndDrivenLog.Log("card.flight.degraded", new
        {
            card = cardId,
            reason,
            face = face is null ? "null" : face.Width + "x" + face.Height,
            bounds = new { bounds.X, bounds.Y, bounds.Width, bounds.Height },
        });
    }

    /// <summary>
    /// 卡面左上角在**屏幕物理像素**中的位置：与 <c>SkinDecorator.PaintShadowBands</c> /
    /// <c>SurfacePaintSession.Paint</c> 同一 pad 反推口径（面比控件大出的部分是阴影 pad）。
    /// </summary>
    private static Point FaceScreenLocation(Form form, Rectangle dipBounds, Size faceSize, int dpi)
    {
        var scale = dpi / 96f;
        var widthPx = Math.Max(1, (int)Math.Round(dipBounds.Width * scale));
        var heightPx = Math.Max(1, (int)Math.Round(dipBounds.Height * scale));
        var padX = Math.Max(0, (faceSize.Width - widthPx) / 2);
        var padY = Math.Max(0, (faceSize.Height - heightPx) / 2);
        var clientX = (int)Math.Round(dipBounds.X * scale) - padX;
        var clientY = (int)Math.Round(dipBounds.Y * scale) - padY;
        return form.PointToScreen(new Point(clientX, clientY));
    }

    /// <summary>窗口客户区 DIP → 控件父级客户区像素（<see cref="Control.Bounds"/> 的口径）。</summary>
    private static Rectangle ToParentBounds(Form form, Control card, Rectangle dipBounds, int dpi)
    {
        var scale = dpi / 96f;
        var screen = form.PointToScreen(new Point(
            (int)Math.Round(dipBounds.X * scale),
            (int)Math.Round(dipBounds.Y * scale)));
        var origin = card.Parent is { } parent ? parent.PointToClient(screen) : screen;
        return new Rectangle(
            origin,
            new Size(
                Math.Max(1, (int)Math.Round(dipBounds.Width * scale)),
                Math.Max(1, (int)Math.Round(dipBounds.Height * scale))));
    }

    /// <summary>把直通 alpha 的卡面折进一张 premultiplied 离屏面（绘制到透明底 = 等价预乘）。</summary>
    private static Bitmap BuildPremultiplied(Bitmap face)
    {
        var buffer = new Bitmap(face.Width, face.Height, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(buffer);
        graphics.Clear(Color.Transparent);
        graphics.CompositingMode = CompositingMode.SourceOver;
        graphics.CompositingQuality = CompositingQuality.HighSpeed;
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.DrawImageUnscaled(face, 0, 0);
        return buffer;
    }

    /// <summary>一次飞行的全部状态（位图所有权：<see cref="Face"/> 归本层，Dispose 释放）。</summary>
    private sealed class Flight : IDisposable
    {
        internal Flight(
            int cardId, Control? card, Form owner, Bitmap face,
            FlightOverlay? overlay, Rectangle bounds, int dpi, long startGeneration)
        {
            CardId = cardId;
            Card = card;
            Owner = owner;
            Face = face;
            Overlay = overlay;
            Bounds = bounds;
            Dpi = dpi;
            StartGeneration = startGeneration;
        }

        internal int CardId { get; }

        internal Control? Card { get; }

        internal Form Owner { get; }

        /// <summary>卡面副本（本层独占，Dispose 时释放）。</summary>
        internal Bitmap Face { get; }

        internal FlightOverlay? Overlay { get; private set; }

        internal Rectangle Bounds { get; set; }

        internal int Dpi { get; }

        internal long StartGeneration { get; }

        internal long UpdateCount { get; set; }

        public void Dispose()
        {
            var overlay = Overlay;
            Overlay = null;
            if (overlay is not null && !overlay.IsDisposed)
            {
                try { overlay.Close(); }
                catch (ObjectDisposedException) { /* 已随宿主销毁 */ }
                catch (InvalidOperationException) { /* 句柄已失效 */ }
            }

            Face.Dispose();
        }
    }

    // ── 分层窗口 ───────────────────────────────────────────────────────────────

    /// <summary>
    /// 飞行覆盖窗口：无边框、不激活、不进任务栏、点击穿透；owner = 宿主窗体，故始终位于宿主之上，
    /// 且随宿主最小化/切走（不是"最顶层"窗口）。
    /// </summary>
    private sealed class FlightOverlay : Form
    {
        internal FlightOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.Black;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate;
                return cp;
            }
        }
    }

    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;

    private const int UlwAlpha = 0x00000002;
    private const int AcSrcOver = 0x00;
    private const int AcSrcAlpha = 0x01;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    /// <summary>装填分层窗口内容（每次飞行一次）：离屏 premultiplied 面 + 目的位置/尺寸。</summary>
    private static void ApplyContent(IntPtr hwnd, Bitmap content, Point screenLocation)
    {
        var screenDc = GetDC(IntPtr.Zero);
        var memoryDc = CreateCompatibleDC(screenDc);
        var bitmap = content.GetHbitmap(Color.FromArgb(0));
        var previous = SelectObject(memoryDc, bitmap);
        try
        {
            var size = new NativeSize(content.Width, content.Height);
            var source = new NativePoint(0, 0);
            var destination = new NativePoint(screenLocation.X, screenLocation.Y);
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha,
            };
            UpdateLayeredWindow(hwnd, screenDc, ref destination, ref size, memoryDc, ref source, 0, ref blend, UlwAlpha);
        }
        finally
        {
            SelectObject(memoryDc, previous);
            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>移动分层窗口（内容不变 ⇒ 不重传像素）。分层窗口保留原内容，位移即"贴图到新坐标"。</summary>
    private static bool MoveOverlay(IntPtr hwnd, Point screenLocation)
        => SetWindowPos(hwnd, IntPtr.Zero, screenLocation.X, screenLocation.Y, 0, 0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public NativeSize(int width, int height)
        {
            Width = width;
            Height = height;
        }

        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, ref NativePoint destination, ref NativeSize size,
        IntPtr hdcSrc, ref NativePoint source, int colorKey, ref BlendFunction blend, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
