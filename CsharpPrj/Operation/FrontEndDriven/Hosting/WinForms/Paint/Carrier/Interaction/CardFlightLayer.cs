#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FrontEndDriven.ControlRender.Layout;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using MathematicalAlgorithms.Surface;
using Share.SurfacePaint.Geometry;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Interaction;

/// <summary>
/// 飞行层（引力驱动 UI 第三路）：把快照里**已经烘好的卡面位图**按坐标贴到窗口之上的自绘覆盖层。
/// <para><b>只做两件事</b>：飞行期贴图 + 落位时一次性写回布局。不做输入（<see cref="CardDragSession"/>）、不做物理积分。</para>
/// <para><b>像素来源唯一</b>：调用方传入的 <c>carriedFace</c>（帧快照 <c>SurfaceCardFace.Face</c>）。本层在
/// <see cref="BeginFlight"/> 时 <c>Clone</c> 一次并独占释放，**从不**向快照借图、从不重新渲染、从不对每帧取 Face。</para>
/// <para><b>零 Compose</b>：飞行期只移动覆盖层窗口（<c>SetWindowPos</c>），不调 <c>MarkDirty</c>、不 <c>Invalidate</c> 父窗体、
/// 不触碰 <c>SurfaceFrameComposer</c>；落位时才 <c>SurfaceRefreshHost.MarkDirty(card, "surface-layout")</c> 一次，补一帧正确渲染。</para>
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

    /// <summary>活动期时钟源前缀（飞行期同样抑制光照/指针标脏，避免整帧 Compose）。</summary>
    internal const string ClockSource = "card-flight";

    private readonly Dictionary<int, Flight> _flights = new();
    private readonly Dictionary<int, Control> _cards = new();

    private long _beginCount;
    private long _endCount;
    private long _degradeCount;
    private long _updateCount;
    private long _captureCount;
    private long _captureFallbackCount;
    private long _zOrderApplyCount;
    private double _zOrderMsTotal;
    private long _flightGeneration;
    private string? _lastCapturePath;

    /// <summary>
    /// 多飞行叠放是否按**声明顺序**（快照 <c>OrderedKeys</c> 排名）重排。
    /// <para>旧实现按控件深度重排且恒为 false：深度不是落笔序的真源（Composer 用角色深度、
    /// 控件树用父子深度，两者不是同一个数），关闭后回退为覆盖窗口创建顺序 ——
    /// 于是「谁压谁」由创建时刻决定，与声明无关（03 §4.2）。现在按快照排名排序，
    /// 与整窗合成/父带落笔读同一份声明。</para>
    /// <para>代价口径没变：只在本层集合变化（<see cref="_zOrderDirty"/> = 起飞/落位）时重排一次，
    /// <see cref="UpdateFlight"/> 的每拍路径仍不重排。</para>
    /// </summary>
    private const bool ZOrderByDeclaration = true;

    /// <summary>
    /// z 序是否按声明顺序重排（诊断/测试口径；false = 按窗口创建顺序）。
    /// <para>属性名保留 <c>ZOrderByDepth</c> 是既有测试口径（<c>CardFlightLayerTests</c> 按它选择断言），
    /// 但比较键已换成**声明排名**：深度只在排名无法区分时作次序项。</para>
    /// </summary>
    internal static bool ZOrderByDepthEnabled => ZOrderByDeclaration;

    private readonly List<IntPtr> _appliedZOrder = new();
    private bool _zOrderDirty = true;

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

    /// <summary>成功把整卡内容（含子控件）画进飞行面的次数（诊断）。</summary>
    internal long CaptureCount => _captureCount;

    /// <summary>整卡内容捕获失败、退回只带 Face 的次数（诊断）。</summary>
    internal long CaptureFallbackCount => _captureFallbackCount;

    /// <summary>最近一次成功的捕获路径（<c>wm-print</c> / <c>draw-to-bitmap</c>）。</summary>
    internal string? LastCapturePath => _lastCapturePath;

    /// <summary>z 序真正下过 <c>SetWindowPos</c> 的次数（诊断：飞行推进期应当不增长）。</summary>
    internal long ZOrderApplyCount => _zOrderApplyCount;

    /// <summary>最近一次 z 序重排的实际耗时（毫秒；未发生重排为 0）。</summary>
    internal double LastZOrderMs { get; private set; }

    /// <summary>z 序重排平均耗时（毫秒；无重排记录为 0）。用于 0.2ms/次门限判定。</summary>
    internal double AverageZOrderMs => _zOrderApplyCount > 0 ? _zOrderMsTotal / _zOrderApplyCount : 0;

    /// <summary>诊断/测试用：读取在飞卡片当前使用的飞行面（**借用，调用方不得释放**）。</summary>
    internal Bitmap? PeekFlightFace(int cardId)
        => _flights.TryGetValue(cardId, out var flight) ? flight.Face : null;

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
            // 同一卡重复起飞：先取消旧飞行（恢复旧控件可见、释放旧代次租约），再尝试新飞行。
            CancelFlight(cardId, "replaced");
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

        // 尺寸/坐标属于卡所在实体与物理父级；Form.DeviceDpi 在跨显示器/不同 DPI 父容器时可能不同。
        var dpi = BorderUnits.NormalizeDpi(card?.DeviceDpi ?? form.DeviceDpi);

        // A·把整卡（含子控件）画进飞行面。必须排在 `card.Visible = false` 之前：
        // 隐藏后 WM_PRINT 拿到的是空 HWND，会直接退化成"只带 Face"。
        var captureChildren = card is null ? 0 : CountVisibleChildren(card);
        var captureReason = card is null ? null : "no-children";
        if (card is not null && captureChildren > 0)
        {
            if (!card.IsHandleCreated)
            {
                captureReason = "handle-missing";
            }
            else
            {
                var captureClock = Stopwatch.StartNew();
                var captured = TryPaintCardContent(card, clone, startBounds, dpi, out var capturePath, out captureReason);
                captureClock.Stop();
                if (captured)
                {
                    _captureCount++;
                    _lastCapturePath = capturePath;
                    FrontEndDrivenLog.Log("card.flight.capture", new
                    {
                        card = cardId,
                        w = clone.Width,
                        h = clone.Height,
                        path = capturePath,
                        ms = Math.Round(captureClock.Elapsed.TotalMilliseconds, 3),
                        children = captureChildren,
                    });
                }
            }
        }

        if (captureReason is { Length: > 0 } && captureReason != "no-children")
        {
            _captureFallbackCount++;
            FrontEndDrivenLog.Log("card.flight.degrade.capture", new
            {
                card = cardId,
                reason = captureReason,
                children = captureChildren,
                face = clone.Width + "x" + clone.Height,
                bounds = new { startBounds.X, startBounds.Y, startBounds.Width, startBounds.Height },
            });
        }

        FlightOverlay? created = null;
        Flight? flight = null;
        var generation = ++_flightGeneration;
        var lease = LeaseKey(cardId, generation);
        var leaseAcquired = false;
        var registered = false;
        var originalVisible = card is not null && card.Visible;
        try
        {
            var location = FaceScreenLocation(form, startBounds, clone.Size, dpi);
            created = new FlightOverlay();
            created.Show(form);
            // 离屏 premultiplied 面只在装填时用一次（UpdateLayeredWindow 会拷贝像素），用完立刻释放。
            using (var content = BuildPremultiplied(clone))
            {
                ApplyContent(created.Handle, content, location);
            }

            flight = new Flight(cardId, generation, lease, card, form, clone, created, startBounds, dpi,
                CurrentGeneration(form), DeclarationRank(form, card), originalVisible);
            created = null;

            // 摘掉原控件：其自身 Paint 与父画布"外阴影溢出"通道都以 Visible 为参与条件
            // （SkinDecorator.PaintShadowBands: `if (!child.Visible || ...) continue;`），
            // 隐藏即可同时停掉"旧位置卡面"与"旧位置阴影"。
            // 旧阴影带**显式**失效（E-01）：VisibleChanged 只是事件通道，飞行层不再依赖它去补旧带。
            SkinDecorator.InvalidateShadowBandOf(card);
            if (card is not null && card.Visible) card.Visible = false;

            _flights[cardId] = flight;
            registered = true;
            _beginCount++;
            CarrierActivityClock.Acquire(lease);
            leaseAcquired = true;
            _zOrderDirty = true;
            ApplyZOrder();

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
            // 逆序回滚：只移除本代次注册，绝不误删失败期间可能已建立的新飞行。
            if (registered
                && _flights.TryGetValue(cardId, out var current)
                && ReferenceEquals(current, flight))
            {
                _flights.Remove(cardId);
            }

            if (leaseAcquired) CarrierActivityClock.Release(lease);
            flight?.Dispose();
            if (created is not null && !created.IsDisposed)
            {
                try { created.Close(); }
                catch (Exception closeEx) when (closeEx is ObjectDisposedException or InvalidOperationException) { }
            }

            // 隐藏之后任何一步失败都必须恢复原可见性；原本隐藏的控件不得被强制显示。
            if (originalVisible && card is { IsDisposed: false } && !card.Visible)
            {
                try { card.Visible = true; }
                catch (Exception restoreEx) when (restoreEx is ObjectDisposedException or InvalidOperationException) { }
            }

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

        // C·z 序：集合变化时才按声明排名重排（本方法每拍都跑，不能在这里重排）。
        if (ZOrderByDeclaration && _zOrderDirty) ApplyZOrder();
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
        _zOrderDirty = true;

        var form = flight.Owner;
        var card = flight.Card;
        // 飞行期是否有新快照（每次 Compose 都会推进 generation）：用于"零 Compose"取证。
        var generationNow = form.IsDisposed ? -1 : CurrentGeneration(form);

        // 1) 一次性写回布局：**先写几何（控件仍不可见，不产像素）**，覆盖层继续显示在终点。
        //    旧顺序是「先恢复 Visible 再撤覆盖层」：落位瞬间同一张卡在**同一位置**上屏两次
        //    （控件首帧 + 覆盖层最后一次），叠化差异被看成落位闪一下（03 §4.2）。
        var written = false;
        string? writebackFailure = null;
        var visibilityRestored = true;
        if (card is not null && !card.IsDisposed && !form.IsDisposed)
        {
            try
            {
                card.Bounds = ToParentBounds(form, card, finalBounds, flight.Dpi);
                written = true;
            }
            catch (Exception ex)
            {
                writebackFailure = $"{ex.GetType().Name}: {ex.Message}";
            }
        }

        // 2) 收覆盖层：此刻卡片几何已就位、但仍不可见 ⇒ 关窗后卡片以**唯一一次**上屏出现在终点位置。
        flight.Dispose();

        // 2b) 恢复可见性放在关窗之后、且**无条件下发**：几何写失败时也要让卡片回来，
        //     否则出现「覆盖层没了、卡也不可见」——用户看到卡片凭空消失。
        if (flight.RestoreVisible && card is not null && !card.IsDisposed && !form.IsDisposed)
        {
            try
            {
                if (!card.Visible) card.Visible = true;
            }
            catch (ObjectDisposedException)
            {
                // 控件已销毁：无需恢复。
            }
            catch (Exception restoreEx)
            {
                visibilityRestored = false;
                var detail = $"可见性恢复失败: {restoreEx.GetType().Name}: {restoreEx.Message}";
                writebackFailure = writebackFailure is null ? detail : writebackFailure + " | " + detail;
            }
        }

        if (writebackFailure is not null)
        {
            FrontEndDrivenLog.Log("card.flight.writeback.failed", new
            {
                card = cardId,
                error = writebackFailure,
                target = finalBounds.ToString(),
                restored = visibilityRestored,
            });
        }

        // 3) 一次性写回 ECS 布局真源：fixed 卡 = PixelLayout(DIP) + ComputedLayout(form 像素) + 一次 reflow。
        //    这是"不弹回"的关键；失败只记日志、不阻断物理落位（宁可这一帧没持久化，也不要弹回）。
        var ecsWritten = false;
        var ecsDetail = "skipped";
        if (written && card is not null)
        {
            try
            {
                ecsWritten = CardLayoutWriteback.TryWrite(card, card.Bounds, flight.Dpi, out ecsDetail);
            }
            catch (Exception ex)
            {
                ecsDetail = "threw:" + ex.GetType().Name + ": " + ex.Message;
            }

            if (!ecsWritten)
            {
                FrontEndDrivenLog.Log("card.flight.writeback.skipped", new { card = cardId, detail = ecsDetail });
            }
        }

        // 4) 补一帧：终点坐标进布局后必须有一次正确重渲（面按新位置重新采样背景/层级）。
        if (written)
        {
            SurfaceRefreshHost.MarkDirty(card, "surface-layout");
            card!.Invalidate();
        }

        CarrierActivityClock.Release(flight.Lease);

        FrontEndDrivenLog.Log("card.flight.end", new
        {
            card = cardId,
            updates = flight.UpdateCount,
            // 任一端代次未知（-1）都无法比较 ⇒ 输出 -1，不得把未知差写成 0。
            composeDelta = generationNow < 0 || flight.StartGeneration < 0
                ? -1
                : generationNow - flight.StartGeneration,
            writeback = !written ? "skipped" : ecsWritten ? "bounds+ecs:" + ecsDetail : "bounds",
            refreshed = written,
            bounds = new { finalBounds.X, finalBounds.Y, finalBounds.Width, finalBounds.Height },
        });
    }

    /// <summary>放弃飞行（取消/异常）：不写布局，恢复起飞前的可见性并释放本代次租约。</summary>
    internal void CancelFlight(int cardId) => CancelFlight(cardId, "cancel");

    private void CancelFlight(int cardId, string reason)
    {
        if (!_flights.TryGetValue(cardId, out var flight)) return;
        _flights.Remove(cardId);
        _zOrderDirty = true;
        var card = flight.Card;
        flight.Dispose();
        if (flight.RestoreVisible && card is { IsDisposed: false } && !card.Visible)
        {
            try { card.Visible = true; }
            catch (ObjectDisposedException) { /* 控件已销毁 */ }
            catch (InvalidOperationException) { /* 句柄/父级正在销毁 */ }
        }

        CarrierActivityClock.Release(flight.Lease);
        FrontEndDrivenLog.Log("card.flight.cancel", new { card = cardId, reason, updates = flight.UpdateCount });
    }

    /// <summary>每个飞行实例的唯一活动租约；旧代次只能释放自己的 source。</summary>
    private static string LeaseKey(int cardId, long generation)
        => ClockSource + ":" + cardId.ToString("D", System.Globalization.CultureInfo.InvariantCulture)
           + ":" + generation.ToString("D", System.Globalization.CultureInfo.InvariantCulture);

    // ── 内部实现 ───────────────────────────────────────────────────────────────

    private Control? ResolveCard(int cardId) => _cards.TryGetValue(cardId, out var card) ? card : null;

    /// <summary>
    /// 当前帧代次；无宿主/首帧未产出 ⇒ -1（未知），不得填 0 —— 0 是合法首帧代次。
    /// <para>消费方 <c>EndFlight</c> 已把负值当作「无法比较」输出 composeDelta=-1。</para>
    /// </summary>
    private static long CurrentGeneration(Form form)
        => SurfaceRefreshHost.LookupSnapshot(form).Snapshot?.Generation ?? -1;

    /// <summary>
    /// 卡在快照声明顺序（<c>OrderedKeys</c>）里的排名；无快照 / 卡不在表里 ⇒ -1（未知，不作判断）。
    /// <para>唯一比较键与整窗合成一致（声明序），本层不再自算第二套叠放序。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    /// <param name="card">卡控件（null ⇒ 未知）。</param>
    private static int DeclarationRank(Form form, Control? card)
    {
        if (card is null) return -1;
        var keys = SurfaceRefreshHost.LookupSnapshot(form).Snapshot?.OrderedKeys;
        if (keys is null) return -1;
        var key = SurfaceAmbient.IdOf(card);
        for (var i = 0; i < keys.Count; i++)
        {
            if (string.Equals(keys[i], key, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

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
        var widthPx = Math.Max(1, SurfaceLocMath.DipsToPixelsRound(dipBounds.Width, dpi));
        var heightPx = Math.Max(1, SurfaceLocMath.DipsToPixelsRound(dipBounds.Height, dpi));
        var pad = SurfaceFaceGeometry.PadOfFace(faceSize, new Size(widthPx, heightPx));
        var clientX = SurfaceLocMath.DipsToPixelsRound(dipBounds.X, dpi) - pad.X;
        var clientY = SurfaceLocMath.DipsToPixelsRound(dipBounds.Y, dpi) - pad.Y;
        return form.PointToScreen(new Point(clientX, clientY));
    }

    /// <summary>窗口客户区 DIP → 控件父级客户区像素（<see cref="Control.Bounds"/> 的口径）。</summary>
    private static Rectangle ToParentBounds(Form form, Control card, Rectangle dipBounds, int dpi)
    {
        var screen = form.PointToScreen(new Point(
            SurfaceLocMath.DipsToPixelsRound(dipBounds.X, dpi),
            SurfaceLocMath.DipsToPixelsRound(dipBounds.Y, dpi)));
        var origin = card.Parent is { } parent ? parent.PointToClient(screen) : screen;
        return new Rectangle(
            origin,
            new Size(
                Math.Max(1, SurfaceLocMath.DipsToPixelsRound(dipBounds.Width, dpi)),
                Math.Max(1, SurfaceLocMath.DipsToPixelsRound(dipBounds.Height, dpi))));
    }

    // ── A·整卡内容捕获 ─────────────────────────────────────────────────────────

    /// <summary>
    /// A·把卡片（含子控件）画进飞行面：主路径 <c>WM_PRINT</c>，备选 <c>DrawToBitmap</c>。
    /// <para>两个硬约束：① 目标尺寸与 <see cref="FaceScreenLocation"/> 同一 DPI 折算
    /// （px = round(DIP × dpi/96)），否则高 DPI 下子控件会与卡面错位；② 只有通过 <see cref="CheckCapture"/>
    /// 的捕获才合成，避免把整块底色/黑块盖到卡面上。</para>
    /// <para>卡片 <c>BackColor</c> 透明时，未被子控件覆盖的像素 alpha 仍为 0，玻璃/圆角/外阴影原样保留。</para>
    /// </summary>
    private static bool TryPaintCardContent(
        Control card, Bitmap face, Rectangle dipBounds, int dpi, out string path, out string? reason)
    {
        path = "none";
        reason = null;

        if (!Image.IsAlphaPixelFormat(face.PixelFormat))
        {
            reason = "face-no-alpha";
            return false;
        }

        var widthPx = Math.Max(1, SurfaceLocMath.DipsToPixelsRound(dipBounds.Width, dpi));
        var heightPx = Math.Max(1, SurfaceLocMath.DipsToPixelsRound(dipBounds.Height, dpi));
        var childRects = CollectVisibleChildRects(card, new Size(widthPx, heightPx));

        using var content = new Bitmap(widthPx, heightPx, PixelFormat.Format32bppPArgb);

        // 主路径：WM_PRINT(PRF_CLIENT | PRF_CHILDREN | PRF_ERASEBKGND)
        var primary = TryWmPrint(card, content);
        var primaryFailure = primary ? CheckCapture(content, childRects) : "wm-print-failed";
        if (primaryFailure is null)
        {
            path = "wm-print";
            Composite(face, content, childRects);
            return true;
        }

        reason = primaryFailure;

        // 备选：DrawToBitmap（先清空，避免与主路径半成品叠加）
        try
        {
            using (var graphics = Graphics.FromImage(content))
            {
                graphics.Clear(Color.Transparent);
            }

            card.DrawToBitmap(content, new Rectangle(0, 0, widthPx, heightPx));
            var fallbackFailure = CheckCapture(content, childRects);
            if (fallbackFailure is null)
            {
                path = "draw-to-bitmap";
                reason = null;
                Composite(face, content, childRects);
                return true;
            }

            reason = fallbackFailure;
        }
        catch (Exception ex)
        {
            reason = "capture-threw:" + ex.GetType().Name;
        }

        return false;
    }

    private static bool TryWmPrint(Control card, Bitmap target)
    {
        try
        {
            using var graphics = Graphics.FromImage(target);
            graphics.Clear(Color.Transparent);
            var hdc = graphics.GetHdc();
            try
            {
                SendMessage(card.Handle, WmPrint, hdc, (IntPtr)(PrfClient | PrfChildren | PrfEraseBkgnd));
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 捕获可用性闸门（写死，不凭感觉）：
    /// ① 有可见子控件时，子控件区域内必须存在 <c>alpha &gt; 0</c> 的像素（全 0 = 子控件根本没画出来）；
    /// ② 整张捕获不得是单一颜色（只画了背景的典型产物）；
    /// ③ 不得是"全黑且全不透明"（不支持 <c>WM_PRINT</c> 的控件常给出这种结果）。
    /// </summary>
    private static string? CheckCapture(Bitmap content, List<Rectangle> childRects)
    {
        var data = content.LockBits(
            new Rectangle(0, 0, content.Width, content.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppPArgb);
        try
        {
            var stride = data.Stride;
            var ptr = data.Scan0;

            int Read(int x, int y) => Marshal.ReadInt32(ptr, y * stride + x * 4);

            // ① 子控件区域：2px 步长采样，必须至少命中一个不透明像素
            if (childRects.Count > 0)
            {
                var hits = 0;
                foreach (var rect in childRects)
                {
                    for (var y = rect.Top; y < rect.Bottom && hits == 0; y += 2)
                    {
                        for (var x = rect.Left; x < rect.Right; x += 2)
                        {
                            if (((Read(x, y) >> 24) & 0xFF) > 0)
                            {
                                hits++;
                                break;
                            }
                        }
                    }

                    if (hits > 0) break;
                }

                if (hits == 0) return "capture-empty";
            }

            // ② 单一颜色 / ③ 全黑
            var stepX = Math.Max(1, content.Width / 24);
            var stepY = Math.Max(1, content.Height / 24);
            var first = Read(0, 0);
            var uniform = true;
            var anyOpaqueNonBlack = false;
            for (var y = 0; y < content.Height; y += stepY)
            {
                for (var x = 0; x < content.Width; x += stepX)
                {
                    var argb = Read(x, y);
                    if (argb != first) uniform = false;
                    if (((argb >> 24) & 0xFF) > 0 && (argb & 0x00FFFFFF) != 0) anyOpaqueNonBlack = true;
                }
            }

            if (uniform) return "capture-uniform";
            if (!anyOpaqueNonBlack) return "capture-black";
            return null;
        }
        finally
        {
            content.UnlockBits(data);
        }
    }

    /// <summary>可见子控件（递归）在**捕获面像素**中的矩形；子控件坐标本身即物理像素，故 1:1 无需缩放。</summary>
    private static List<Rectangle> CollectVisibleChildRects(Control card, Size target)
    {
        var rects = new List<Rectangle>();

        void Walk(Control parent, Point offset)
        {
            foreach (Control child in parent.Controls)
            {
                if (!child.Visible) continue;
                var location = new Point(offset.X + child.Left, offset.Y + child.Top);
                var rect = Rectangle.Intersect(
                    new Rectangle(location, child.Size),
                    new Rectangle(Point.Empty, target));
                if (rect.Width > 0 && rect.Height > 0) rects.Add(rect);
                Walk(child, location);
            }
        }

        Walk(card, Point.Empty);
        return rects;
    }

    private static int CountVisibleChildren(Control card)
    {
        var count = 0;
        foreach (Control child in card.Controls)
        {
            if (!child.Visible) continue;
            count++;
            count += CountVisibleChildren(child);
        }

        return count;
    }

    /// <summary>
    /// 把捕获内容按 pad 偏移合成到卡面，**只落在子控件矩形内**：
    /// WM_PRINT 会把卡片背景（透明卡则是宿主底色）一起画出来，整块贴上去会糊掉玻璃/圆角；
    /// 卡面本身已经是静态渲染的底色，故这里只补"卡面缺的那部分" = 子控件像素。
    /// </summary>
    private static void Composite(Bitmap face, Bitmap content, List<Rectangle> childRects)
    {
        var pad = SurfaceFaceGeometry.PadOfFace(face.Size, content.Size);
        using var graphics = Graphics.FromImage(face);
        graphics.CompositingMode = CompositingMode.SourceOver;
        graphics.CompositingQuality = CompositingQuality.HighSpeed;
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;

        if (childRects.Count > 0)
        {
            using var region = new Region();
            region.MakeEmpty();
            foreach (var rect in childRects)
            {
                region.Union(new Rectangle(rect.X + pad.X, rect.Y + pad.Y, rect.Width, rect.Height));
            }

            graphics.SetClip(region, CombineMode.Replace);
        }

        graphics.DrawImageUnscaled(content, pad.X, pad.Y);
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
            int cardId, long generation, string lease, Control? card, Form owner, Bitmap face,
            FlightOverlay? overlay, Rectangle bounds, int dpi, long startGeneration, int rank, bool restoreVisible)
        {
            CardId = cardId;
            Generation = generation;
            Lease = lease;
            Card = card;
            Owner = owner;
            Face = face;
            Overlay = overlay;
            Bounds = bounds;
            Dpi = dpi;
            StartGeneration = startGeneration;
            Rank = rank;
            RestoreVisible = restoreVisible;
        }

        internal int CardId { get; }

        internal long Generation { get; }

        internal string Lease { get; }

        internal bool RestoreVisible { get; }

        internal Control? Card { get; }

        internal Form Owner { get; }

        /// <summary>卡面副本（本层独占，Dispose 时释放）。</summary>
        internal Bitmap Face { get; }

        internal FlightOverlay? Overlay { get; private set; }

        internal Rectangle Bounds { get; set; }

        internal int Dpi { get; }

        internal long StartGeneration { get; }

        /// <summary>
        /// 起飞时该卡在快照声明顺序里的排名（<c>OrderedKeys</c> 下标）；-1 = 未知（无快照 / 卡不在声明表里）。
        /// <para>排名在起飞时**冻结**：飞行期快照可能推进，但一次飞行的叠放关系必须稳定
        /// （否则中途重排会让用户看到覆盖层互相跳）。</para>
        /// </summary>
        internal int Rank { get; }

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
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    // A·WM_PRINT：一次覆整卡 + 子控件
    private const int WmPrint = 0x0317;
    private const int PrfEraseBkgnd = 0x0002;
    private const int PrfClient = 0x0004;
    private const int PrfChildren = 0x0010;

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

    /// <summary>
    /// C·多飞行窗口按**快照声明排名**排 z（排名大 = 后落笔 = 在上）。
    /// <para>顺序与上次相同则直接返回：飞行期排名在起飞时冻结，故每 tick 只多一次引用比较，
    /// 零 <c>SetWindowPos</c>；只有起飞/落位改变集合时才真正重排。</para>
    /// </summary>
    private void ApplyZOrder()
    {
        _zOrderDirty = false;
        if (!ZOrderByDeclaration || _flights.Count < 2)
        {
            _appliedZOrder.Clear();
            return;
        }

        var ordered = new List<Flight>(_flights.Count);
        foreach (var flight in _flights.Values)
        {
            if (flight.Overlay is not null) ordered.Add(flight);
        }

        if (ordered.Count < 2)
        {
            _appliedZOrder.Clear();
            return;
        }

        // 声明序后落笔者在上：排名大 → 先置于最上，后续逐个"放在上一个之下"。
        // 排名未知（-1，无快照/卡不在声明表）排在已知之后（更靠下），同级再用控件深度作次序项，
        // 深度**只在排名无法区分时**参与 —— 不再单独承担叠放语义。
        ordered.Sort(static (a, b) =>
        {
            var cmp = b.Rank.CompareTo(a.Rank);
            return cmp != 0 ? cmp : Depth(b.Card).CompareTo(Depth(a.Card));
        });

        var unchanged = ordered.Count == _appliedZOrder.Count;
        if (unchanged)
        {
            for (var i = 0; i < ordered.Count; i++)
            {
                if (_appliedZOrder[i] != ordered[i].Overlay!.Handle)
                {
                    unchanged = false;
                    break;
                }
            }
        }

        if (unchanged) return;

        _appliedZOrder.Clear();
        _zOrderApplyCount++;
        var stopwatch = Stopwatch.StartNew();
        var insertAfter = IntPtr.Zero;   // HWND_TOP，第一个（最深）置于最上
        foreach (var flight in ordered)
        {
            var hwnd = flight.Overlay!.Handle;
            SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
            _appliedZOrder.Add(hwnd);
            insertAfter = hwnd;
        }

        stopwatch.Stop();
        LastZOrderMs = stopwatch.Elapsed.TotalMilliseconds;
        _zOrderMsTotal += LastZOrderMs;
    }

    private static int Depth(Control? card)
        => card is null ? int.MaxValue : LayoutQuery.PhysicalDepth(card);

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

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
