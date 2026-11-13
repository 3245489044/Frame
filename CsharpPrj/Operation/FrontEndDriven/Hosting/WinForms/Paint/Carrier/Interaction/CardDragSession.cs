#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using MathematicalAlgorithms.Surface;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;

namespace FrontEndDriven.WinForms.Paint.Carrier.Interaction;

/// <summary>拖拽会话状态（Idle ↔ Dragging；取消与正常结束都回到 Idle）。</summary>
internal enum CardDragState
{
    /// <summary>无会话。</summary>
    Idle,

    /// <summary>已抓住一张卡（按下即进入；本层不做起手阈值，消费者可忽略微位移）。</summary>
    Dragging,
}

/// <summary>拖拽开始（<c>OnDragBegin(cardId, pointer)</c>）。</summary>
/// <param name="CardId">命中的卡键（帧快照 <c>SurfaceCardFace.Key</c>，与 <c>SurfaceAmbient.IdOf</c> 同源）。</param>
/// <param name="Pointer">按下时刻指针（窗口客户区 DIP）。</param>
/// <param name="StartBounds">起始矩形（窗口客户区 DIP）。</param>
internal readonly record struct CardDragBegin(string CardId, SurfacePointerState Pointer, RectangleF StartBounds);

/// <summary>拖拽推进（<c>OnDragMove(pointer)</c>；附加目标矩形与相对按下的位移）。</summary>
internal readonly record struct CardDragMove(SurfacePointerState Pointer, RectangleF Bounds, float DeltaX, float DeltaY);

/// <summary>拖拽结束（<c>OnDragEnd(pointerVelocity)</c>；速度单位 px/s）。</summary>
/// <param name="CardId">卡键。</param>
/// <param name="Pointer">抬起时刻指针。</param>
/// <param name="Velocity">最近窗口速度估计（px/s；96 DPI 下 1 DIP = 1 px）。</param>
/// <param name="Cancelled">是否因失焦/捕获被夺走/窗口销毁而强制结束。</param>
/// <param name="CancelReason">取消原因码（正常结束为 null）。</param>
internal readonly record struct CardDragEnd(
    string CardId,
    SurfacePointerState Pointer,
    PointF Velocity,
    bool Cancelled,
    string? CancelReason);

/// <summary>
/// 载体级拖拽会话（**只做输入与时间**：不渲染、不写布局、不请求整帧 Compose）。
/// <para>生命周期：<see cref="PointerPressed"/> → 多次 <see cref="PointerMoved"/> → <see cref="PointerReleased"/> | <see cref="Cancel"/>。</para>
/// <para>速度估计：最近 <see cref="SampleCapacity"/> 帧、且不超过 <see cref="VelocityWindowMs"/> 的样本，
/// 用「窗口首末位移 ÷ 实际时间」求平均速度（等价于逐帧速度按 dt 加权平均），**不用单帧差分**。</para>
/// </summary>
internal sealed class CardDragSession
{
    /// <summary>进程内单例（UI 线程使用）。</summary>
    internal static readonly CardDragSession Instance = new();

    /// <summary>活动期时钟的源名（与飞行层 <c>card-flight</c> 共享同一时钟）。</summary>
    internal const string ClockSource = "pointer-drag";

    /// <summary>速度样本环容量 N=8（60Hz 下约覆盖 133ms，实际受 <see cref="VelocityWindowMs"/> 截断）。</summary>
    internal const int SampleCapacity = 8;

    /// <summary>速度估计时间窗 100ms（太短受抖动影响，太长会把松手前的减速算进去）。</summary>
    internal const int VelocityWindowMs = 100;

    /// <summary>最小时间跨度 16ms（不足一帧 ⇒ 无法稳定估计，返回 0）。</summary>
    internal const int VelocityMinSpanMs = 16;

    /// <summary>速度上限 4000 px/s（防异常值把飞行甩飞）。</summary>
    internal const float MaxVelocityPxPerSecond = 4000f;

    private readonly Sample[] _samples = new Sample[SampleCapacity];

    private CardDragState _state;
    private string _cardId = string.Empty;
    private RectangleF _cardBounds;
    private RectangleF _targetBounds;
    private SurfacePointerState _startPointer;
    private SurfacePointerState _lastPointer;
    private int _sampleCount;
    private int _sampleNext;

    private long _beginCount;
    private long _endCount;
    private long _cancelCount;

    private CardDragSession()
    {
    }

    /// <summary>会话状态。</summary>
    internal CardDragState State => _state;

    /// <summary>当前抓取的卡键（Idle ⇒ 空串）。</summary>
    internal string CardId => _cardId;

    /// <summary>目标矩形（窗口客户区 DIP；Idle ⇒ 空）。</summary>
    internal RectangleF TargetBounds => _targetBounds;

    /// <summary>开始次数（诊断）。</summary>
    internal long BeginCount => _beginCount;

    /// <summary>正常结束次数（诊断）。</summary>
    internal long EndCount => _endCount;

    /// <summary>取消次数（诊断）。</summary>
    internal long CancelCount => _cancelCount;

    /// <summary>拖拽开始（按下并命中时立即触发）。</summary>
    internal event Action<CardDragBegin>? DragBegin;

    /// <summary>拖拽推进（每次指针移动；不含节流）。</summary>
    internal event Action<CardDragMove>? DragMove;

    /// <summary>拖拽结束（正常抬起或强制取消）。</summary>
    internal event Action<CardDragEnd>? DragEnd;

    /// <summary>
    /// 按下：命中测试 → 建会话 → 起活动期时钟 → 触发 <see cref="DragBegin"/>。
    /// </summary>
    /// <returns>需要 SetCapture 的控件；null = 未命中（不建会话、不夺捕获）。</returns>
    internal Control? PointerPressed(Form form, SurfacePointerState pointer, Point clientPixel)
    {
        if (_state != CardDragState.Idle) Cancel("duplicate-press");
        if (form is null || form.IsDisposed) return null;

        if (!TryHit(form, pointer, clientPixel, out var hit)) return null;

        _state = CardDragState.Dragging;
        _cardId = hit.CardId;
        _cardBounds = hit.Bounds;
        _targetBounds = hit.Bounds;
        _startPointer = pointer;
        _lastPointer = pointer;
        ResetSamples();
        Record(pointer);

        _beginCount++;
        CarrierActivityClock.Acquire(ClockSource);

        FrontEndDrivenLog.Log("ui.drag.begin", new
        {
            card = _cardId,
            hit = hit.Source,
            x = pointer.X,
            y = pointer.Y,
            width = hit.Bounds.Width,
            height = hit.Bounds.Height,
            capture = hit.Capture is null ? "form" : hit.Capture.GetType().Name,
        });

        DragBegin?.Invoke(new CardDragBegin(_cardId, pointer, _cardBounds));
        return hit.Capture ?? form;
    }

    /// <summary>移动：更新目标矩形并触发 <see cref="DragMove"/>（不触发任何重绘/布局）。</summary>
    internal void PointerMoved(SurfacePointerState pointer)
    {
        if (_state != CardDragState.Dragging) return;

        _lastPointer = pointer;
        Record(pointer);
        var dx = pointer.X - _startPointer.X;
        var dy = pointer.Y - _startPointer.Y;
        _targetBounds = new RectangleF(_cardBounds.X + dx, _cardBounds.Y + dy, _cardBounds.Width, _cardBounds.Height);
        DragMove?.Invoke(new CardDragMove(pointer, _targetBounds, dx, dy));
    }

    /// <summary>抬起：用最近窗口速度估计收尾，释放活动期时钟，触发 <see cref="DragEnd"/>。</summary>
    /// <returns>true = 之前存在活动会话（调用方应 ReleaseCapture）。</returns>
    internal bool PointerReleased(SurfacePointerState pointer)
    {
        if (_state != CardDragState.Dragging) return false;

        Record(pointer);
        var velocity = EstimateVelocity(pointer);
        var cardId = _cardId;
        var samples = _sampleCount;

        _state = CardDragState.Idle;
        _endCount++;
        CarrierActivityClock.Release(ClockSource);

        FrontEndDrivenLog.Log("ui.drag.end", new
        {
            card = cardId,
            x = pointer.X,
            y = pointer.Y,
            vx = velocity.X,
            vy = velocity.Y,
            samples,
            cancelled = false,
        });

        DragEnd?.Invoke(new CardDragEnd(cardId, pointer, velocity, false, null));
        return true;
    }

    /// <summary>强制结束（失焦/捕获被夺走/窗口销毁）：速度归零并标记取消，保证不留下卡住的会话。</summary>
    /// <returns>true = 之前存在活动会话。</returns>
    internal bool Cancel(string reason)
    {
        if (_state != CardDragState.Dragging) return false;

        var cardId = _cardId;
        var pointer = _lastPointer;
        _state = CardDragState.Idle;
        _cancelCount++;
        CarrierActivityClock.Release(ClockSource);

        FrontEndDrivenLog.Log("ui.drag.cancel", new { card = cardId, reason });

        DragEnd?.Invoke(new CardDragEnd(cardId, pointer, PointF.Empty, true, reason));
        return true;
    }

    // ── 命中测试 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 命中路径（优先复用现有能力，不新增几何真源）：
    /// <list type="number">
    /// <item>帧快照 <c>SurfaceRefreshHost.LookupSnapshot(form).Snapshot?.Cards</c>：取包含指针的面积最小卡片（= 最内层已挂载控件），
    ///   Key 即卡键（与 <c>SkinDecorator.InvalidateCards</c> 的映射同源）；</item>
    /// <item>无宿主或快照未产出（四态查找非 Available）⇒ 控件树回退：<c>GetChildAtPoint</c> 取最深层控件，再上溯到最近的有名控件作为卡
    ///   （回退来源在 <see cref="HitResult"/> 里显式标注，不把「未知」当成「空卡表」）。</item>
    /// </list>
    /// <para>命中矩形 = **卡（内容）矩形**：装饰（阴影外扩）只影响像素，不参与交互；若把
    /// <see cref="SurfaceCardFace.FaceBoundsDip"/> 当命中区，点在外扩环带上会命中该卡并穿透父容器。
    /// 需要容错时另立 <c>hit_slop</c> 声明，不得复用视觉外扩值。</para>
    /// <para>只允许落在真实子控件上：命中不到控件（窗体背景/分隔条缝隙）⇒ 不建会话，避免抓整窗。</para>
    /// </summary>
    private static bool TryHit(
        Form form, SurfacePointerState pointer, Point clientPixel, out HitResult hit)
    {
        hit = default;
        var deepest = DeepestAt(form, clientPixel);
        if (deepest is null || IsExcluded(deepest)) return false;

        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        SurfaceCardFace? best = null;
        var px = pointer.X;
        var py = pointer.Y;
        if (lookup.Snapshot is { } snapshot)
        {
            foreach (var card in snapshot.Cards.Values)
            {
                if (card.Inherited) continue;
                if (!Contains(card.Bounds, px, py)) continue;
                if (best is null || Area(card.Bounds) < Area(best.Bounds)) best = card;
            }
        }

        if (best is not null)
        {
            hit = new HitResult(best.Key, best.Bounds, deepest, "frame-snapshot");
            return true;
        }

        var container = NearestNamed(deepest, form);
        hit = new HitResult(SurfaceAmbient.IdOf(container), ControlBoundsDip(form, container), deepest, "control-tree");
        return true;
    }

    /// <summary>取指针下最深层子控件（<c>GetChildAtPoint</c> 只返回直接子级，这里逐层下钻）。</summary>
    private static Control? DeepestAt(Control parent, Point pointInParent)
    {
        const GetChildAtPointSkip skip = GetChildAtPointSkip.Invisible | GetChildAtPointSkip.Disabled;
        Control? deepest = null;
        var current = parent;
        var point = pointInParent;
        for (var depth = 0; depth < 64; depth++)
        {
            Control? child;
            try
            {
                child = current.GetChildAtPoint(point, skip);
            }
            catch (InvalidOperationException)
            {
                break;
            }

            if (child is null || ReferenceEquals(child, current) || child.IsDisposed) break;
            deepest = child;
            point = child.PointToClient(current.PointToScreen(point));
            current = child;
        }

        return deepest;
    }

    /// <summary>
    /// 保守排除清单：这些控件自己拥有按下/拖动语义，载体会话不得夺其捕获。
    /// <para>只判最深层控件本身（不判祖先）：卡片通常位于 <see cref="SplitterPanel"/> 内，按祖先排除会误杀全部拖拽。</para>
    /// </summary>
    private static bool IsExcluded(Control control)
    {
        if (control is SplitContainer or SplitterPanel or Splitter or ScrollBar or TextBoxBase
            or ComboBox or ListControl or TrackBar or UpDownBase or WebBrowser)
        {
            return true;
        }

        var typeName = control.GetType().Name;
        return typeName.Contains("WebView", StringComparison.OrdinalIgnoreCase)
               || typeName.Contains("RenderControl", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>从最深层控件上溯到最近的有名控件（卡键约定：控件声明名，见 <c>SkinDecorator.CaptureWindow</c>）。</summary>
    private static Control NearestNamed(Control control, Form form)
    {
        for (var c = control; c is not null && !ReferenceEquals(c, form); c = c.Parent)
        {
            if (!string.IsNullOrWhiteSpace(c.Name)) return c;
        }

        return control;
    }

    /// <summary>控件客户区 → 窗口客户区 DIP 矩形（与 <c>SkinDecorator.CaptureWindow</c> 同一换算口径）。</summary>
    private static RectangleF ControlBoundsDip(Form form, Control control)
    {
        var scale = SurfaceLocMath.DipsPerPixel(control.DeviceDpi);
        var origin = form.PointToClient(control.PointToScreen(Point.Empty));
        return new RectangleF(
            origin.X * scale,
            origin.Y * scale,
            Math.Max(1f, control.ClientSize.Width * scale),
            Math.Max(1f, control.ClientSize.Height * scale));
    }

    private static double Area(RectangleF bounds) => (double)bounds.Width * bounds.Height;

    /// <summary>
    /// 整型卡矩形 vs 浮点指针坐标的包含判定：按边界直接比较，**不把指针取整**（取整会让命中边界
    /// 随四舍五入前后移动半像素）；右/下边界取开区间，与 <see cref="RectangleF.Contains(float, float)"/> 同语义。
    /// </summary>
    private static bool Contains(Rectangle bounds, float x, float y)
        => x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom;

    // ── 速度估计 ────────────────────────────────────────────────────────────────

    private readonly struct Sample
    {
        internal Sample(long stampMs, float x, float y)
        {
            StampMs = stampMs;
            X = x;
            Y = y;
        }

        internal long StampMs { get; }

        internal float X { get; }

        internal float Y { get; }
    }

    private void ResetSamples()
    {
        _sampleCount = 0;
        _sampleNext = 0;
    }

    private void Record(SurfacePointerState pointer)
    {
        _samples[_sampleNext] = new Sample(pointer.StampMs, pointer.X, pointer.Y);
        _sampleNext = (_sampleNext + 1) % SampleCapacity;
        if (_sampleCount < SampleCapacity) _sampleCount++;
    }

    /// <summary>
    /// 速度估计：取最近 ≤<see cref="SampleCapacity"/> 个样本中、时间差不超 <see cref="VelocityWindowMs"/> 的最老样本，
    /// 以 (末 - 首) / 实际时间差求平均速度（= 逐帧速度按 dt 加权平均）；跨度不足 <see cref="VelocityMinSpanMs"/> ⇒ 0。
    /// </summary>
    private PointF EstimateVelocity(SurfacePointerState last)
    {
        if (_sampleCount < 2) return PointF.Empty;

        var oldest = (_sampleNext - 1 + SampleCapacity) % SampleCapacity;
        for (var i = 1; i < _sampleCount; i++)
        {
            var index = (_sampleNext - 1 - i + SampleCapacity * 2) % SampleCapacity;
            if (last.StampMs - _samples[index].StampMs > VelocityWindowMs) break;
            oldest = index;
        }

        var from = _samples[oldest];
        var spanMs = last.StampMs - from.StampMs;
        if (spanMs < VelocityMinSpanMs) return PointF.Empty;

        var vx = (last.X - from.X) * 1000f / spanMs;
        var vy = (last.Y - from.Y) * 1000f / spanMs;
        var speed = MathF.Sqrt(vx * vx + vy * vy);
        if (speed > MaxVelocityPxPerSecond)
        {
            var scale = MaxVelocityPxPerSecond / speed;
            vx *= scale;
            vy *= scale;
        }

        return new PointF(vx, vy);
    }

    private readonly record struct HitResult(string CardId, RectangleF Bounds, Control? Capture, string Source);
}
