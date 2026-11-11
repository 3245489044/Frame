#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using Modules.Gather;
using Share.Composition.AssemblyFramework;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Gather;
using Share.SurfacePaint.Hosting;
using Strategy.SurfaceHosting;
using SurfacePaint.Contracts;
using Strategy.Refresh.Core;
using Strategy.Refresh.Model;
using Strategy.Refresh.Ports;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// 窗口级 Surface 刷新宿主（**唯一接线点**）：把 Strategy.Refresh 的调度/退避/单飞
/// 接到窗口帧生产上。<see cref="SkinDecorator"/> 不再为每个控件建 Timer。
/// </summary>
internal sealed class SurfaceRefreshHost
{
    private static readonly ConditionalWeakTable<Form, SurfaceRefreshHost> Hosts = new();

    /// <summary>尚未挂进窗口/句柄未就绪的待挂控件（弱引用；空闲时重试一次即可解析）。</summary>
    private static readonly List<WeakReference<Control>> Pending = new();

    private static readonly ConditionalWeakTable<Control, int[]> Deferred = new();

    /// <summary>单个控件的宿主解析延迟重试上限：超限即终态放弃并上报（不再无限登记、也不再静默）。</summary>
    private const int MaxDeferredAttempts = 8;

    private static EventHandler? _idleHandler;
    private static long _ensureAttempts;
    private static long _ensureFailures;
    private static string _lastEnsureReason = "not-called";

    private readonly Form _form;
    private readonly string _windowId;
    private readonly string _slotKey;
    private readonly SurfaceFrameStore _store = new();
    private readonly SurfaceFrameRefreshRenderer _renderer;
    private readonly SurfaceFrameRefreshSink _sink;
    private readonly SurfaceLightRefreshSource _lightSource = new();
    private readonly SurfaceLayoutRefreshSource _layoutSource;
    private RefreshService? _service;
    private string? _deliveredFingerprint;
    private bool _pointerSeeded;
    private bool _attachLogged;

    /// <summary>
    /// 本窗口的卡片几何缓存（跨线程封送的唯一数据源）：把「每帧全表同步采集」收敛为「只算脏控件」。
    /// 只在 UI 线程（控件事件 / Attach / 采集封送体内）改写，刷新线程只读 CanSkip。
    /// </summary>
    private readonly SurfaceCardCache _cards = new();

    /// <summary>最近一次采集结果（仅当 <see cref="SurfaceCardCache.CanSkip"/> 为真时复用其卡片集合）。</summary>
    private SurfaceFrameInput? _lastCaptured;

    private static long _pushes;
    private static long _unchanged;
    private static long _pointerPublishes;
    private static long _pointerKicks;
    private static long _pointerSkips;
    private static long _captureMarshals;
    private static long _captureSkips;
    private static long _captureDirtyControls;

    /// <summary>窗口帧推送次数（诊断；框架 UnchangedDeliveries 恒 0，故自建）。</summary>
    internal static long PushCount => System.Threading.Interlocked.Read(ref _pushes);

    /// <summary>未变化帧的交付次数（诊断；自建计数）。</summary>
    internal static long UnchangedDeliveries => System.Threading.Interlocked.Read(ref _unchanged);

    /// <summary>指针成员发布次数（A2 诊断：静止时不再增长）。</summary>
    internal static long PointerPublishCount => System.Threading.Interlocked.Read(ref _pointerPublishes);

    /// <summary>事件驱动踢拍次数（A2 诊断：静止后不再增长）。</summary>
    internal static long PointerKickCount => System.Threading.Interlocked.Read(ref _pointerKicks);

    /// <summary>
    /// 采集封送次数（本线判据）：跨线程 <c>Invoke</c> 把采集拉回 UI 线程的次数。
    /// 增量缓存命中时该计数**不增长**（零封送），因此「悬停 1 秒」应稳定不涨。
    /// </summary>
    internal static long CaptureMarshalCount => System.Threading.Interlocked.Read(ref _captureMarshals);

    /// <summary>零封送复用次数（与 <see cref="CaptureMarshalCount"/> 对照，二者之和 = 采集请求数）。</summary>
    internal static long CaptureSkipCount => System.Threading.Interlocked.Read(ref _captureSkips);

    /// <summary>累计进入封送的脏控件数（判据「每次封送处理的控件数」，应远小于窗口内卡片总数）。</summary>
    internal static long CaptureDirtyControlCount => System.Threading.Interlocked.Read(ref _captureDirtyControls);

    /// <summary>
    /// 负向验证开关（默认关闭）：置 1 即退化为「每帧全量采集」，用于反证增量缓存确实生效。
    /// 只影响采集，不改语义；取值来自环境变量 <c>SURFACE_CAPTURE_FORCE_FULL</c>（一次性读取）。
    /// </summary>
    private static readonly bool ForceFullCapture =
        string.Equals(Environment.GetEnvironmentVariable("SURFACE_CAPTURE_FORCE_FULL"), "1", StringComparison.Ordinal);

    private SurfaceRefreshHost(Form form)
    {
        _form = form;
        _windowId = SurfaceAmbient.IdOf(form);
        _slotKey = "surface:" + _windowId;
        _sink = new SurfaceFrameRefreshSink(Deliver);
        _renderer = new SurfaceFrameRefreshRenderer(
            _slotKey,
            CaptureInput,
            new SurfaceFrameComposer(
                WinFormsSurfacePorts.Engine ?? WinFormsSurfaceEnginePort.Instance,
                WinFormsSurfacePorts.Log),
            SkinDecoratorPorts.Instance,
            SkinDecoratorPorts.Instance,
            WinFormsPointerSource.Instance);
        _layoutSource = new SurfaceLayoutRefreshSource(form);
        // 窗口几何/DPI 变化 ⇒ 全部 DIP 边界失效（缓存只能全量重算）；由 UI 线程直接告知，
        // 刷新线程不需要为了「视口是否变化」再读一次窗体属性（跨线程读 UI 属性属违规）。
        _form.SizeChanged += OnWindowGeometryChanged;
        _form.LocationChanged += OnWindowGeometryChanged;
        _form.DpiChanged += OnWindowGeometryChanged;
        _form.DpiChangedAfterParent += OnWindowGeometryChanged;
        _form.FormClosed += (_, _) => Detach();
    }

    private void OnWindowGeometryChanged(object? sender, EventArgs e) => _cards.MarkFull();

    /// <summary>确保帧宿主启动的尝试次数（诊断；含延迟挂起）。</summary>
    internal static long EnsureAttemptCount => System.Threading.Interlocked.Read(ref _ensureAttempts);

    /// <summary>帧宿主启动失败次数（诊断；静默跳过已消除）。</summary>
    internal static long EnsureFailureCount => System.Threading.Interlocked.Read(ref _ensureFailures);

    /// <summary>最近一次宿主启动判定（ready / deferred:&lt;原因&gt; / &lt;失败原因&gt;）。</summary>
    internal static string LastEnsureReason => System.Threading.Volatile.Read(ref _lastEnsureReason);

    /// <summary>仍待窗口就绪的控件数（诊断）。</summary>
    internal static int PendingEnsureCount
    {
        get { lock (Pending) return Pending.Count; }
    }

    /// <summary>
    /// 通用帧宿主入口：控件尚未挂进窗口/句柄未就绪 ⇒ 登记延迟重试并记录原因，
    /// 不再静默空转后被永久掐断。
    /// </summary>
    internal static void EnsureFor(Control? control)
    {
        if (control is null || control.IsDisposed) return;
        System.Threading.Interlocked.Increment(ref _ensureAttempts);
        if (TryEnsureFor(control, out var reason))
        {
            ResolveDeferred(control);
            return;
        }
        Defer(control, reason);
    }

    private static bool TryEnsureFor(Control control, out string reason)
    {
        if (control.IsDisposed)
        {
            reason = "disposed";
            return false;
        }
        var form = control.FindForm();
        if (form is null)
        {
            reason = "form-missing";
            return false;
        }
        // 句柄未建也允许启动（宿主不依赖绘制句柄）；仅当已建句柄且确实跨线程时才延迟。
        if (control.IsHandleCreated && control.InvokeRequired)
        {
            reason = "off-ui-thread";
            return false;
        }
        // Ensure 返回 null 表示宿主确实没起来（原因已由 RecordEnsureFailure 记录）：
        // 旧实现忽略返回值仍返回 true ⇒ 上层把「未解析」当成「已解析」，控件永久失帧且无后续重试。
        // 底色的唯一真源落到窗口根：此后所有未声明控件继承页底色，实际像素与合成基准同源。
        SurfaceHostCompositor.EnsurePageBackground(form);
        var host = Ensure(form);
        if (host is null)
        {
            reason = LastEnsureReason is { Length: > 0 } last && last != "ready"
                ? "ensure-null:" + last
                : "ensure-null";
            return false;
        }
        MarkDirty(control, "theme");
        reason = string.Empty;
        return true;
    }

    private static void Defer(Control control, string reason)
    {
        if (!Deferred.TryGetValue(control, out var attempts))
        {
            attempts = new int[1];
            Deferred.Add(control, attempts);
            control.ParentChanged += OnDeferredControlChanged;
            control.HandleCreated += OnDeferredControlChanged;
            control.Disposed += OnDeferredControlDisposed;
            lock (Pending) Pending.Add(new WeakReference<Control>(control));
            FrontEndDrivenLog.Log("surface.frame.host_deferred", new
            {
                window = SurfaceAmbient.IdOf(control),
                type = control.GetType().Name,
                name = control.Name,
                reason,
            });
        }

        // 重试次数上限：宿主长期不可解析时终态放弃并上报，而不是每帧空闲都登记一次（无界重试 = 另一种静默）。
        if (++attempts[0] > MaxDeferredAttempts)
        {
            var target = $"{control.GetType().Name}:{control.Name}";
            ResolveDeferred(control);
            Volatile.Write(ref _lastEnsureReason, "exhausted:" + reason);
            FrontEndDrivenLog.Log("SurfaceRefresh_defer_exhausted", new
            {
                target,
                attempts = attempts[0],
                reason,
            });
            return;
        }

        Volatile.Write(ref _lastEnsureReason, "deferred:" + reason);

        if (control.IsHandleCreated && !control.InvokeRequired)
        {
            // 已在句柄所属的 UI 线程：空闲时重试，覆盖「祖先稍后挂进窗口」这类叶子控件无事件的情形。
            EnsureIdleHook();
            return;
        }

        // 已在句柄所属线程之外：投递一次到 UI 线程重试（UI 线程尚无消息循环时会抛，交由控件事件兜底）。
        if (control.IsHandleCreated)
        {
            try
            {
                control.BeginInvoke((Action)(() => EnsureFor(control)));
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    private static void OnDeferredControlChanged(object? sender, EventArgs e)
    {
        if (sender is Control control) EnsureFor(control);
    }

    private static void OnDeferredControlDisposed(object? sender, EventArgs e)
    {
        if (sender is Control control) ResolveDeferred(control);
    }

    private static void ResolveDeferred(Control control)
    {
        if (!Deferred.Remove(control)) return;
        control.ParentChanged -= OnDeferredControlChanged;
        control.HandleCreated -= OnDeferredControlChanged;
        control.Disposed -= OnDeferredControlDisposed;
        lock (Pending)
        {
            for (var i = Pending.Count - 1; i >= 0; i--)
            {
                if (!Pending[i].TryGetTarget(out var target) || ReferenceEquals(target, control))
                    Pending.RemoveAt(i);
            }
        }
        if (PendingEnsureCount == 0) UnhookIdle();
    }

    private static void EnsureIdleHook()
    {
        if (_idleHandler is not null) return;
        _idleHandler = OnIdle;
        Application.Idle += _idleHandler;
    }

    private static void UnhookIdle()
    {
        if (_idleHandler is null) return;
        Application.Idle -= _idleHandler;
        _idleHandler = null;
    }

    private static void OnIdle(object? sender, EventArgs e)
    {
        Control[] snapshot;
        lock (Pending)
        {
            if (Pending.Count == 0)
            {
                UnhookIdle();
                return;
            }
            var live = new List<Control>(Pending.Count);
            for (var i = Pending.Count - 1; i >= 0; i--)
            {
                if (Pending[i].TryGetTarget(out var target)) live.Add(target);
                else Pending.RemoveAt(i);
            }
            snapshot = live.ToArray();
        }

        var remaining = false;
        foreach (var control in snapshot)
        {
            if (control.IsDisposed || TryEnsureFor(control, out _)) ResolveDeferred(control);
            else remaining = true;
        }
        if (!remaining) UnhookIdle();
    }

    private static void RecordEnsureFailure(string reason, Form? form, Exception? exception)
    {
        System.Threading.Interlocked.Increment(ref _ensureFailures);
        Volatile.Write(ref _lastEnsureReason, reason);
        FrontEndDrivenLog.Log("surface.frame.host_unavailable", new
        {
            window = form is null ? string.Empty : SurfaceAmbient.IdOf(form),
            type = form?.GetType().Name ?? string.Empty,
            reason,
            exception = exception is null ? string.Empty : exception.GetType().Name + ":" + exception.Message,
        });
    }

    /// <summary>确保窗口宿主存在并起表（幂等；UI 线程调用）。失败不静默：记录原因后返回 null。</summary>
    internal static SurfaceRefreshHost? Ensure(Form? form)
    {
        if (form is null || form.IsDisposed)
        {
            RecordEnsureFailure(form is null ? "form-null" : "form-disposed", form, null);
            return null;
        }

        SurfaceLightPump.EnsureStarted(form);
        WinFormsPointerSource.Ensure(form);

        if (!Hosts.TryGetValue(form, out var host))
        {
            try
            {
                host = new SurfaceRefreshHost(form);
                Hosts.Add(form, host);
            }
            catch (Exception ex)
            {
                RecordEnsureFailure("factory-failed", form, ex);
                return null;
            }
        }

        try
        {
            host.Attach();
        }
        catch (Exception ex)
        {
            RecordEnsureFailure("attach-failed", form, ex);
            return null;
        }

        if (!host._attachLogged)
        {
            host._attachLogged = true;
            Volatile.Write(ref _lastEnsureReason, "ready");
            FrontEndDrivenLog.Log("surface.frame.host_ready", new
            {
                window = host._windowId,
                tickMs = 1000,
                uiThread = System.Environment.CurrentManagedThreadId,
                messageLoop = Application.MessageLoop,
            });
        }
        return host;
    }

    /// <summary>
    /// 探针线程级帧覆盖：探针在 <see cref="Control.DrawToBitmap"/> 期间用它自己的同步帧，
    /// 避免探针反向依赖消息泵/声明装配（只读，不写 store、不推进真实代次）。
    /// </summary>
    [ThreadStatic] private static SurfaceFrameSnapshot? t_probeSnapshot;

    /// <summary>探针覆盖是否仍处于打开状态（作用域释放后必须为 false）。</summary>
    internal static bool ProbeFrameActive => t_probeSnapshot is not null;

    /// <summary>
    /// 在当前线程打开探针帧覆盖（Dispose 恢复上一层）。
    /// <para>唯一入口只在 <see cref="SkinPixelProbe"/> 内部；不是可长期驻留的开关。</para>
    /// </summary>
    internal static IDisposable BeginProbeFrame(SurfaceFrameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var previous = t_probeSnapshot;
        t_probeSnapshot = snapshot;
        return new ProbeSnapshotScope(previous);
    }

    /// <summary>快照查找三态（E-3）：禁止用 <c>?? Empty</c> 把「无宿主」与「未产出」压平。</summary>
    internal enum SurfaceSnapshotKind
    {
        /// <summary>没有窗口宿主（未 Ensure/已释放）。</summary>
        NoHost,

        /// <summary>宿主存在但尚未产出帧。</summary>
        NotProduced,

        /// <summary>有可用快照。</summary>
        Available,

        /// <summary>探针覆盖（线程级，仅探针生命周期内）。</summary>
        Probe,
    }

    /// <summary>快照查找结果（三态 + 值）。</summary>
    internal readonly record struct SurfaceSnapshotLookup(SurfaceSnapshotKind Kind, SurfaceFrameSnapshot? Snapshot);

    /// <summary>取窗口最新快照（三态；调用方据此分报不同 reason）。</summary>
    internal static SurfaceSnapshotLookup LookupSnapshot(Form? form)
    {
        if (t_probeSnapshot is { } probe)
        {
            return new SurfaceSnapshotLookup(SurfaceSnapshotKind.Probe, probe);
        }

        if (form is null || !Hosts.TryGetValue(form, out var host))
        {
            return new SurfaceSnapshotLookup(SurfaceSnapshotKind.NoHost, null);
        }

        var snapshot = host._store.Read(host._windowId);
        return snapshot is null
            ? new SurfaceSnapshotLookup(SurfaceSnapshotKind.NotProduced, null)
            : new SurfaceSnapshotLookup(SurfaceSnapshotKind.Available, snapshot);
    }

    /// <summary>取窗口最新快照（兼容入口；未生产 ⇒ <see cref="SurfaceFrameSnapshot.Empty"/>）。</summary>
    internal static SurfaceFrameSnapshot SnapshotOf(Form? form)
        => LookupSnapshot(form).Snapshot ?? SurfaceFrameSnapshot.Empty;

    private sealed class ProbeSnapshotScope : IDisposable
    {
        private readonly SurfaceFrameSnapshot? _previous;
        private bool _disposed;

        internal ProbeSnapshotScope(SurfaceFrameSnapshot? previous) => _previous = previous;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            t_probeSnapshot = _previous;
        }
    }

    /// <summary>标记窗口脏（供载体事件/主题切换调用）。</summary>
    internal static void MarkDirty(Control? control, string scope)
    {
        var form = control?.FindForm();
        if (form is null) return;
        if (!Hosts.TryGetValue(form, out var host)) return;
        // 采集缓存同步收脏：只有该控件的几何/材质槽需要重算，而不是整窗全表。
        if (control is not null) host._cards.MarkDirty(control);
        host._service?.MarkDirty(scope);
    }

    /// <summary>绘制完成后释放更早代（幂等；借用位图仍归帧泵所有）。</summary>
    internal static void ReleaseConsumed(Control? control, SurfaceFrameSnapshot? snapshot)
    {
        if (snapshot is null) return;
        var form = control?.FindForm();
        if (form is null || !Hosts.TryGetValue(form, out var host)) return;
        host._store.Release(snapshot.WindowId, snapshot.Generation);
    }

    private void Attach()
    {
        if (_service is not null) return;

        // 背景事实由真实 producer（SkinDecorator → SurfaceWindowBackdropSource）在采集后写入；
        // 这里不再登记占位（Content=null）以免冒充可用背景。
        // TickMs 是「脏集合并发节拍」，不是周期重绘源：无脏集/无在飞源时 tick 不产帧（空闲零重绘）。
        // 0/负值会被 RefreshScheduler 拒绝（见 RefreshContract），故保留 1000ms 作为合并上限。
        var service = new RefreshService(
            PushOnceAsync,
            _sink,
            options: new RefreshSchedulerOptions { TickMs = 1000 },
            diagnostics: (name, data) => FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log(
                "surface.refresh", new { name, data }));
        service.RegisterRenderer(_renderer);
        service.RegisterSource(new RefreshDescriptor("surface-light", "surface-light"), _lightSource);
        service.RegisterSource(new RefreshDescriptor("surface-layout", "surface-layout"), _layoutSource);
        service.EnableIdlePolling(30_000, "layout");
        service.Attach();
        _service = service;
        // 指针是事件驱动成员：输入源（应用消息过滤器）变化后发布到 registry，
        // 由 PointerRevision 去重，再 MarkDirty("pointer") + 踢一拍（复用 RefreshScheduler 的单飞，不新增第二个 Timer）。
        WinFormsPointerSource.Instance.Changed += OnPointerChanged;
    }

    private long _lastPointerDirtyMs;
    private int _lastPointerHitCards = -1;
    private double _lastDeliverMs;

    /// <summary>指针事件源：16ms 合并后发布指针成员并踢一拍（无定时轮询）。</summary>
    private void OnPointerChanged()
    {
        var now = System.Environment.TickCount64;
        if (now - _lastPointerDirtyMs < 16) return;
        _lastPointerDirtyMs = now;
        PublishPointer();
    }

    /// <summary>
    /// 发布指针成员（屏幕 DIP）+ 踢一拍。静止时 registry 以 &lt;0.5 DIP 去重，
    /// 因此不会产生新的 MarkDirty / 踢拍 / 重绘（A2 空闲零重绘）。
    /// </summary>
    private void PublishPointer()
    {
        if (_service is null || _form.IsDisposed || !_form.IsHandleCreated) return;
        PublishPointer(WinFormsPointerSource.Instance.Read());
    }

    /// <summary>把一份指针状态发布为光源成员，并踢一拍（事件驱动，无第二定时器）。</summary>
    private void PublishPointer(SurfacePointerState pointer)
    {
        var service = _service;
        if (service is null || _form.IsDisposed || !_form.IsHandleCreated) return;

        var dpi = _form.DeviceDpi > 0 ? _form.DeviceDpi : 96;
        var origin = _form.PointToScreen(Point.Empty);
        var originX = origin.X * 96.0 / dpi;
        var originY = origin.Y * 96.0 / dpi;
        var widthDip = _form.ClientSize.Width * 96.0 / dpi;
        var heightDip = _form.ClientSize.Height * 96.0 / dpi;

        var emitter = SurfaceLightPointer.BuildPointerEmitter(pointer, originX, originY, widthDip, heightDip);
        var previousEmitter = SurfaceLightRegistry.Pointer;
        var before = SurfaceLightRegistry.PointerRevision;
        SurfaceLightRegistry.PublishPointer(emitter);
        if (SurfaceLightRegistry.PointerRevision == before) return; // 静止：不标脏、不踢拍。

        System.Threading.Interlocked.Increment(ref _pointerPublishes);

        // 指针光确实逐卡改像素（SurfacePaintEngine.PaintSpotHighlight 用 emitter.LocalX/LocalY 落笔）。
        // 但窗口内移动时 PointerWeight 恒定，只有「光斑覆盖到的卡」像素会变 ⇒ 按命中集缩小标脏范围：
        //   命中 0 张 ⇒ 只更新光态/覆盖层，不 Kick 整帧；
        //   进入/离开窗口 ⇒ PointerWeight 0↔峰值，全部卡镜面一起变，必须整帧（不能跳）。
        var crossing = (previousEmitter is null) != (emitter is null);
        if (!crossing)
        {
            var hits = CountPointerHitCards(emitter!.Value);
            System.Threading.Volatile.Write(ref _lastPointerHitCards, hits);
            if (hits == 0)
            {
                System.Threading.Interlocked.Increment(ref _pointerSkips);
                return;
            }
        }
        else
        {
            System.Threading.Volatile.Write(ref _lastPointerHitCards, -1);
        }

        service.MarkDirty("pointer");
        Kick(service);
    }

    /// <summary>
    /// 指针光斑在本帧几何下的命中卡数（0 = 不影响任何卡面像素；-1 = 无几何证据，按整帧处理）。
    /// <para>光斑半径落笔时还会乘材质半径系数（0.25..1.2，见 <c>SurfaceLayerMath.SpotRadiusFactor</c>），
    /// 这里取上限 1.2 做保守判定，宁可多算一帧也不漏掉真实变化。</para>
    /// </summary>
    private int CountPointerHitCards(SurfaceLightEmitter emitter)
    {
        var snapshot = _store.Read(_windowId);
        if (snapshot is null || snapshot.Cards.Count == 0) return -1;

        var radius = emitter.RadiusDips * 1.2;
        var radiusSquared = (double)radius * radius;
        var originX = snapshot.Viewport.HostOriginXDip;
        var originY = snapshot.Viewport.HostOriginYDip;
        var hits = 0;
        foreach (var card in snapshot.Cards.Values)
        {
            if (card.Inherited) continue; // 继承卡复用父面，父面命中即可。

            var left = originX + card.Bounds.Left;
            var top = originY + card.Bounds.Top;
            var right = originX + card.Bounds.Right;
            var bottom = originY + card.Bounds.Bottom;
            var nearestX = Math.Clamp(emitter.ScreenX, left, right);
            var nearestY = Math.Clamp(emitter.ScreenY, top, bottom);
            var dx = emitter.ScreenX - nearestX;
            var dy = emitter.ScreenY - nearestY;
            if (dx * dx + dy * dy <= radiusSquared) hits++;
        }

        return hits;
    }

    private int _kickQueued;
    private long _kickRequested;
    private long _kickServed;

    /// <summary>事件驱动踢拍：单飞 + 尾随合并（TickAsync 本身不防重入，这里负责）。</summary>
    private void Kick(RefreshService service)
    {
        System.Threading.Interlocked.Increment(ref _kickRequested);
        if (System.Threading.Interlocked.CompareExchange(ref _kickQueued, 1, 0) != 0) return;
        _ = KickAsync(service);
    }

    private async Task KickAsync(RefreshService service)
    {
        try
        {
            while (true)
            {
                var target = System.Threading.Interlocked.Read(ref _kickRequested);
                if (target == System.Threading.Interlocked.Read(ref _kickServed)) return;
                await service.TickAsync().ConfigureAwait(false);
                System.Threading.Interlocked.Exchange(ref _kickServed, target);
                System.Threading.Interlocked.Increment(ref _pointerKicks);
                if (System.Threading.Interlocked.Read(ref _kickRequested) == target) return;
            }
        }
        catch (ObjectDisposedException)
        {
            // 窗口关闭/服务释放：静默停止。
        }
        catch (Exception ex)
        {
            FrontEndDriven.Diagnostics.FrontEndDrivenLog.Log(
                "surface.refresh", new { name = "pointer-kick", error = ex.GetType().Name });
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _kickQueued, 0);
            // 退出瞬间若又有新请求，补一次（避免最后一次指针位置等到 1s 表拍）。
            if (System.Threading.Interlocked.Read(ref _kickRequested) != System.Threading.Interlocked.Read(ref _kickServed) &&
                System.Threading.Interlocked.CompareExchange(ref _kickQueued, 1, 0) == 0)
            {
                _ = KickAsync(service);
            }
        }
    }

    private async Task<bool> PushOnceAsync(IReadOnlyCollection<string>? scopes, CancellationToken ct)
    {
        if (_service is null) return false;
        var timing = SurfaceFrameTiming.Enabled;
        var cycleStarted = timing ? SurfaceFrameTiming.Timestamp() : 0L;
        _lastDeliverMs = 0;
        var request = new RefreshRequest(_slotKey, scopes?.ToArray());
        var result = await _service.ExecuteAsync(request, RefreshTrigger.Change, ct).ConfigureAwait(false);
        System.Threading.Interlocked.Increment(ref _pushes);
        if (result.Outcome == RefreshOutcome.Unchanged)
        {
            System.Threading.Interlocked.Increment(ref _unchanged);
        }

        if (timing) EmitCycleTiming(result, scopes, cycleStarted);
        return result.Outcome != RefreshOutcome.Failed;
    }

    /// <summary>
    /// 每帧一条分段耗时。msgId 已登记在 <c>fde_log_messages.json</c>（Debug）：逐帧诊断与
    /// <c>surface.backdrop.layer</c> 同级，避免 Info 通道被 12–60 行/秒占满。
    /// 注意：<c>frame.</c> 前缀是刻意避开 <c>surface.*</c> 命名空间——它不是漏注册的 surface 键。
    /// </summary>
    private void EmitCycleTiming(RefreshCycleResult result, IReadOnlyCollection<string>? scopes, long cycleStarted)
    {
        var renderer = _renderer;
        FrontEndDrivenLog.Log("frame.pipeline.timing", new
        {
            window = _windowId,
            frame = renderer.LastGeneration,
            trigger = DescribeTrigger(scopes, result.Outcome),
            gatherMs = Math.Round(renderer.LastGatherMs, 2),
            composeMs = Math.Round(renderer.LastComposeMs, 2),
            emitMs = Math.Round(renderer.LastEmitMs, 2),
            deliverMs = Math.Round(_lastDeliverMs, 2),
            cycleMs = Math.Round(SurfaceFrameTiming.ElapsedMs(cycleStarted), 2),
            cards = renderer.LastCards,
            pointerPublishes = PointerPublishCount,
        });
    }

    /// <summary>
    /// 脏源（scopes：pointer/light/layout/full）+ 本拍车道（Change/Heartbeat/Fallback/Manual）
    /// + 指针命中集（#skip / #hits=n / #full）+ 失败标记；压进一个占位符，避免为指针诊断再加字段。
    /// </summary>
    private string DescribeTrigger(IReadOnlyCollection<string>? scopes, RefreshOutcome outcome)
    {
        string source;
        if (scopes is { Count: 1 })
        {
            using var enumerator = scopes.GetEnumerator();
            source = enumerator.MoveNext() ? enumerator.Current : "full";
        }
        else if (scopes is { Count: > 1 })
        {
            source = string.Join("+", scopes);
        }
        else
        {
            source = "full";
        }

        if (string.Equals(source, "pointer", StringComparison.Ordinal))
        {
            var hits = System.Threading.Volatile.Read(ref _lastPointerHitCards);
            source = hits < 0 ? source + "#full" : hits == 0 ? source + "#skip" : source + "#hits=" + hits;
        }

        var lane = RefreshCycleContext.Trigger?.ToString();
        if (lane is not null) source = source + "@" + lane;
        return outcome == RefreshOutcome.Failed ? source + "/failed" : source;
    }

    private void Detach()
    {
        _lightSource.Stop();
        _layoutSource.Stop();
        _form.SizeChanged -= OnWindowGeometryChanged;
        _form.LocationChanged -= OnWindowGeometryChanged;
        _form.DpiChanged -= OnWindowGeometryChanged;
        _form.DpiChangedAfterParent -= OnWindowGeometryChanged;
        WinFormsPointerSource.Instance.Changed -= OnPointerChanged;
        SurfaceLightRegistry.PublishPointer(null);
        _service?.Detach();
        _store.Clear();
        _service = null;
    }

    private SurfaceFrameInput? CaptureInput()
    {
        if (_form.IsDisposed || _form.Disposing) return null;

        if (ForceFullCapture) _cards.MarkFull();

        // 零封送快路径：无脏控件 + 无全量失效 + 上次采集有结果 ⇒ 复用上一帧卡片。
        // 指针是逐帧独立真值（Pointer 事件本就在 UI 线程），只换 Pointer，不重算任何几何。
        // 这不改变「一帧」的语义：指纹只随卡片/背景/视口变化，指针变化仍会推动光斑重绘。
        if (_cards.CanSkip && _lastCaptured is { } reusable)
        {
            System.Threading.Interlocked.Increment(ref _captureSkips);
            return reusable with { Pointer = WinFormsPointerSource.Instance.Read() };
        }

        var dirty = _cards.DirtyCount;
        var full = _cards.IsFull;
        SurfaceFrameInput? captured = null;
        void Capture() => captured = SkinDecorator.CaptureWindow(_form, _cards);

        var waitStarted = Environment.TickCount64;
        if (_form.InvokeRequired)
        {
            _form.Invoke((Action)Capture);
        }
        else
        {
            Capture();
        }
        var waitMs = Environment.TickCount64 - waitStarted;

        _lastCaptured = captured;
        System.Threading.Interlocked.Increment(ref _captureMarshals);
        System.Threading.Interlocked.Add(ref _captureDirtyControls, dirty);

        FrontEndDrivenLog.Log("surface.capture.marshal", new
        {
            window = _windowId,
            kind = full ? "full" : "delta",
            dirty,
            cards = captured?.Cards.Count ?? 0,
            waitMs,
        });

        return captured;
    }

    private void Deliver(SurfaceFrameSnapshot snapshot)
    {
        var timing = SurfaceFrameTiming.Enabled;
        var deliverStarted = timing ? SurfaceFrameTiming.Timestamp() : 0L;
        try
        {
            // 快照里的指针是帧级真值的兜底：首帧（事件尚未到达）用它把成员补进 registry，避免死字段。
            if (!_pointerSeeded && snapshot.Pointer.Inside && SurfaceLightRegistry.Pointer is null)
            {
                _pointerSeeded = true;
                var pointer = snapshot.Pointer;
                if (_form.InvokeRequired)
                {
                    _form.BeginInvoke(new Action(() => PublishPointer(pointer)));
                }
                else
                {
                    PublishPointer(pointer);
                }
            }

            _store.Publish(snapshot);
            if (_form.IsDisposed || !_form.IsHandleCreated) return;

            // 结构与上一帧完全相同 ⇒ 不失效（空闲零重绘；渲染器已去重，这里是最后一道门）。
            if (string.Equals(snapshot.Fingerprint, _deliveredFingerprint, StringComparison.Ordinal)) return;
            _deliveredFingerprint = snapshot.Fingerprint;

            var keys = snapshot.Cards.Keys.ToArray();
            _form.BeginInvoke(new Action(() =>
            {
                if (_form.IsDisposed) return;
                // 只重绘窗体自身 + 帧内卡片，不失效整窗子树。
                _form.Invalidate(invalidateChildren: false);
                SkinDecorator.InvalidateCards(_form, keys);
            }));
        }
        finally
        {
            if (timing) _lastDeliverMs = SurfaceFrameTiming.ElapsedMs(deliverStarted);
        }
    }

    /// <summary>
    /// 声明端口活引用：端口在装配期由宿主静态注入，常晚于本宿主构造。
    /// 构造期按值取 <see cref="SkinDecorator.FrameGatherSource"/> 会把当时的 null 冻结，
    /// 因此每次读取都转发到静态属性，由渲染器在首次 RenderAsync 时解析。
    /// </summary>
    private sealed class SkinDecoratorPorts : ISurfaceFrameGatherSource, ISurfaceFrameModuleSource, ISurfaceFrameSourceState
    {
        internal static readonly SkinDecoratorPorts Instance = new();

        public GatherViewSpec? View => SkinDecorator.FrameGatherSource?.View;

        public IGatherModule? Create(GatherViewSpec view, SurfaceFrameContext context)
            => SkinDecorator.FrameModuleSource?.Create(view, context);

        /// <summary>组合根是否已注入声明端口（false ⇒ 首帧期 port-unbound，不是声明缺失）。</summary>
        public bool SourcesInjected
            => SkinDecorator.FrameGatherSource is not null && SkinDecorator.FrameModuleSource is not null;
    }
}

/// <summary>
/// 窗口卡片采集缓存：把「每帧对全表做 PointToScreen/ClientSize 换算」收敛为「只算脏控件」。
/// <para>脏源：控件的几何/可见性/父链事件、<c>SkinDecorator.Attach</c> 的材质槽变化（经 MarkDirty）；
/// 窗口尺寸/位置/DPI 变化 ⇒ 全量失效。</para>
/// <para>线程：改写只在 UI 线程（控件事件、Attach、Invoke 体内的采集）；刷新线程只读 <see cref="CanSkip"/>。</para>
/// </summary>
internal sealed class SurfaceCardCache
{
    private readonly object _gate = new();
    private readonly Dictionary<Control, SurfaceCardGeometry> _cards = new();
    private readonly HashSet<Control> _dirty = new();
    private bool _full = true;
    private bool _hasResult;

    internal void MarkDirty(Control control)
    {
        lock (_gate) _dirty.Add(control);
    }

    internal void MarkFull()
    {
        lock (_gate) _full = true;
    }

    /// <summary>零封送判据：无脏控件 + 无全量失效 + 上次采集产出了卡片。</summary>
    internal bool CanSkip
    {
        get { lock (_gate) return !_full && _hasResult && _dirty.Count == 0; }
    }

    internal bool IsFull
    {
        get { lock (_gate) return _full; }
    }

    internal int DirtyCount
    {
        get { lock (_gate) return _dirty.Count; }
    }

    /// <summary>取该控件的缓存几何；全量模式或该控件已脏 ⇒ null（调用方重新换算）。</summary>
    internal SurfaceCardGeometry? Reuse(Control control)
    {
        lock (_gate)
        {
            if (_full || _dirty.Contains(control)) return null;
            return _cards.TryGetValue(control, out var card) ? card : null;
        }
    }

    internal void Store(Control control, SurfaceCardGeometry card)
    {
        lock (_gate) _cards[control] = card;
    }

    /// <summary>丢弃该控件的缓存（视口不可用/不再成卡）：防止下一拍用旧几何「复活」已消失的卡片。</summary>
    internal void Forget(Control control)
    {
        lock (_gate)
        {
            _cards.Remove(control);
            _dirty.Remove(control);
        }
    }

    /// <summary>
    /// 结束一次采集：清脏、清全量标记，并剔除本次未存活/未属于本窗口的缓存条目。
    /// <paramref name="live"/> 为 null（全量直采、无缓存）时不做剔除。
    /// </summary>
    internal void Complete(HashSet<Control>? live, bool hasResult)
    {
        lock (_gate)
        {
            if (!hasResult)
            {
                // 采集无卡片（宿主未就位/整窗不可见）：保留脏标记与全量标记，下一拍重试，禁止假绿复用空帧。
                _cards.Clear();
                _full = true;
                _hasResult = false;
                return;
            }

            if (live is not null)
            {
                List<Control>? stale = null;
                foreach (var key in _cards.Keys)
                {
                    if (!live.Contains(key)) (stale ??= new List<Control>()).Add(key);
                }

                if (stale is not null)
                {
                    foreach (var key in stale) _cards.Remove(key);
                }
            }

            _dirty.Clear();
            _full = false;
            _hasResult = true;
        }
    }
}

/// <summary>
/// 窗口帧健康读数门面（启动报告/诊断用，只读）：宿主只经此读事实，不穿透内部宿主实例。
/// </summary>
public static class SurfaceFrameDiagnostics
{
    /// <summary>端口接线 + 合成健康快照（供 MainForm 启动报告落一条可检索事实）。</summary>
    public static object Snapshot() => new
    {
        sourcesInjected = SkinDecorator.FrameGatherSource is not null && SkinDecorator.FrameModuleSource is not null,
        composedFrames = SurfaceFrameHealth.ComposedFrames,
        sessionView = SurfaceFrameHealth.SessionView,
        lastBlockedReason = SurfaceFrameHealth.LastBlockedReason,
    };
}
