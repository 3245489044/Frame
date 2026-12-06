#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using Modules.Threading.Orchestration;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.FramePlan;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using UiBackend;
using Strategy.SurfaceHosting.Caching;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 帧交付内核（层 3）：代际门、指纹去重、单帧单代记账、增量失效几何与落笔盒统计。
/// <para>载体能力（UI 投递 / 失效 / 上屏请求 / 指针种入）经 <see cref="ISurfaceFrameDeliveryPort"/> 注入；
/// 本类不引用任何 <c>Form/Control/Timer</c>，也不改变原来的线程边界。</para>
/// </summary>
public sealed class SurfaceFrameDelivery
{
    /// <summary>载体交付端口（唯一实现留在 WinForms 适配层；实现只转发，不加业务判定）。</summary>
    public interface ISurfaceFrameDeliveryPort
    {
        /// <summary>当前是否必须经 UI 投递（InvokeRequired）。</summary>
        bool RequiresUiPost { get; }

        /// <summary>窗体是否仍可交付（未释放且句柄存在）。</summary>
        bool CanDeliver { get; }

        /// <summary>投递到 UI 线程；返回是否被接受。</summary>
        bool Post(Action action, string reason);

        /// <summary>生效呈现模型是否为 composed（像素所有权）。</summary>
        bool ComposedModel { get; }

        /// <summary>本帧卡片级变更投影（增量失效的唯一来源）。</summary>
        ChangeProjection Projection { get; }

        void InvalidateAll();

        void InvalidateRegion(Rectangle region);

        void InvalidateCards(string[] keys);

        void RequestPresent();

        void SeedPointer(SurfacePointerState pointer);

        /// <summary>交付后推进帧（仍有缺面/未结算回读时由唯一协议决定是否再推一拍）。</summary>
        void AdvanceFrame(SurfaceFrameSnapshot snapshot);
    }

    private readonly string _windowId;
    private readonly SurfaceFrameStore _store;
    private readonly ISurfaceFrameDeliveryPort _port;
    private readonly GenerationGate _generationGate = new();

    private string? _deliveredFingerprint;

    /// <summary>已投递上屏请求但尚未确认成功上屏：同指纹也要再请求一次，避免被去重永久吞掉。</summary>
    private volatile bool _presentPending;

    private bool _pointerSeeded;

    /// <summary>最近一次交付的卡**实际落笔**矩形（窗体客户区像素）：消失卡按它擦除。</summary>
    private readonly Dictionary<string, Rectangle> _deliveredPaintedPx = new(StringComparer.Ordinal);

    /// <summary>本拍已交付、正在被绘制的快照（单帧单代：一个 Paint 周期内所有消费方只读这一代）。</summary>
    private volatile SurfaceFrameSnapshot? _paintSnapshot;

    /// <summary>本 Paint 周期内各消费方实际绑定的代次（判据 C 载体；周期边界 = 换钉）。</summary>
    private readonly HashSet<long> _paintedGenerations = new();

    /// <summary>本 Paint 周期内逐控件实际落笔顺序（键；仅逐控件路径记录）。</summary>
    private readonly List<string> _paintedOrder = new();

    /// <summary>最近一次交付里「落笔矩形两两相交」的卡对数（null = 本拍未作判断）。</summary>
    private int? _lastPaintedOverlapPairs;

    private static long _mixedGenerationFrames;
    private static long _orderMismatchFrames;
    private static long _deliverySuperseded;
    private static long _deliveryFingerprintSame;
    private static long _deltaDeliveries;
    private static long _fullDeliveries;
    private static long _invalidatedCardControls;
    private static long _invalidatedAreaPx;

    public static long DeliverySupersededCount => Interlocked.Read(ref _deliverySuperseded);
    public static long DeliveryFingerprintSameCount => Interlocked.Read(ref _deliveryFingerprintSame);
    public static long DeltaDeliveryCount => Interlocked.Read(ref _deltaDeliveries);
    public static long FullDeliveryCount => Interlocked.Read(ref _fullDeliveries);
    public static long MixedGenerationFrameCount => Interlocked.Read(ref _mixedGenerationFrames);
    public static long OrderMismatchFrameCount => Interlocked.Read(ref _orderMismatchFrames);
    public static long InvalidatedCardControlCount => Interlocked.Read(ref _invalidatedCardControls);
    public static long InvalidatedAreaPx => Interlocked.Read(ref _invalidatedAreaPx);

    public SurfaceFrameDelivery(string windowId, SurfaceFrameStore store, ISurfaceFrameDeliveryPort port)
    {
        _windowId = windowId;
        _store = store;
        _port = port;
    }

    /// <summary>当前唯一可读代（单帧单代的读侧入口）。</summary>
    public SurfaceFrameSnapshot? PaintSnapshot => _paintSnapshot;

    /// <summary>本 Paint 周期内绑定的代次数（&gt;1 即同屏混代）。</summary>
    public int PaintedGenerationCount
    {
        get
        {
            lock (_paintedGenerations)
            {
                return _paintedGenerations.Count;
            }
        }
    }

    /// <summary>最近一次交付的落笔盒相交对数（null = 未作判断）。</summary>
    public int? LastPaintedOverlapPairs => _lastPaintedOverlapPairs;

    /// <summary>最近一次交付耗时（毫秒；null = 本拍未交付或计时关闭）。</summary>
    public double? LastDeliverMs { get; private set; }

    /// <summary>每拍复位本拍事实（与采集拍同步调用）。</summary>
    public void ResetBeat() => LastDeliverMs = null;

    /// <summary>记录本 Paint 周期内消费方绑定的代次（周期边界 = 换钉）。</summary>
    public void NotePaintedGeneration(long generation)
    {
        lock (_paintedGenerations) _paintedGenerations.Add(generation);
    }

    /// <summary>记录本 Paint 周期内实际落笔的控件键（仅逐控件路径）。</summary>
    public void NotePainted(string key)
    {
        lock (_paintedGenerations) _paintedOrder.Add(key);
    }

    /// <summary>呈现模型迁移时清空判重键（同一指纹迁移后仍会重新走 composed 上屏）。</summary>
    public void InvalidateFingerprint()
    {
        _deliveredFingerprint = null;
        _presentPending = false;
    }

    /// <summary>成功上屏确认：清掉 pending，下一次同指纹可正常去重。</summary>
    public void NotePresentSucceeded() => _presentPending = false;

    /// <summary>窗口收口：摘钉、清缓存、重置代际记账。</summary>
    public void Reset()
    {
        _paintSnapshot = null;
        _store.Clear();
        _generationGate.Reset(_windowId);
        // 重挂后首帧必须重新走一次上屏：旧指纹/旧 pending 不得跨装配周期存活。
        _deliveredFingerprint = null;
        _presentPending = false;
        lock (_paintedGenerations)
        {
            _paintedGenerations.Clear();
            _paintedOrder.Clear();
        }

        _deliveredPaintedPx.Clear();
        _lastPaintedOverlapPairs = null;
    }

    /// <summary>
    /// 交付一帧（交付线程）：代际门 → 换钉 → 推进 → 指纹去重 → 增量失效几何。
    /// <para>本拍耗时写入 <see cref="LastDeliverMs"/>（早退分支同样计时，与原实现一致）。</para>
    /// </summary>
    public void Deliver(SurfaceFrameSnapshot snapshot)
    {
        LastDeliverMs = null;
        if (!_generationGate.TryAccept(_windowId, snapshot.Generation))
        {
            Interlocked.Increment(ref _deliverySuperseded);
            snapshot.ReleaseFrames();
            return;
        }

        var timing = SurfaceFrameTiming.Enabled;
        var deliverStarted = timing ? SurfaceFrameTiming.Timestamp() : 0L;
        try
        {
            if (!_pointerSeeded && snapshot.Pointer.Inside && SurfaceLightRegistry.Pointer is null)
            {
                _pointerSeeded = true;
                var pointer = snapshot.Pointer;
                if (_port.RequiresUiPost)
                {
                    _port.Post(() => _port.SeedPointer(pointer), "pointer-seed");
                }
                else
                {
                    _port.SeedPointer(pointer);
                }
            }

            var admission = _store.Publish(snapshot);
            if (admission.Kind is SurfaceFrameCommitStage.Stale or SurfaceFrameCommitStage.Conflict)
            {
                // 未进入 latest/previous，不能交给 Store 的换代释放；当前快照仍是唯一所有者。
                Interlocked.Increment(ref _deliverySuperseded);
                snapshot.ReleaseFrames();
                return;
            }

            if (!_port.CanDeliver) return;

            ClosePaintCycle(snapshot);

            // 帧推进放在交付判重之前：被判重折叠的失败帧也能触发推进。
            _port.AdvanceFrame(snapshot);

            // 指纹去重只有一个判定点：composed 决定「是否请求上屏」，legacy 决定「是否做失效几何」。
            var sameFingerprint = string.Equals(snapshot.Fingerprint, _deliveredFingerprint, StringComparison.Ordinal);

            if (_port.ComposedModel)
            {
                if (sameFingerprint && !_presentPending)
                {
                    Interlocked.Increment(ref _deliveryFingerprintSame);
                    return;
                }

                var posted = _port.Post(_port.RequestPresent, "present-request");
                if (!posted) return;
                _deliveredFingerprint = snapshot.Fingerprint;
                _presentPending = true;
                return;
            }

            if (sameFingerprint)
            {
                Interlocked.Increment(ref _deliveryFingerprintSame);
                return;
            }

            var scale = snapshot.Viewport.Scale;
            var painted = PaintedPixels(snapshot, scale);
            var delta = _port.Projection;
            var union = Rectangle.Empty;
            if (!delta.All)
            {
                foreach (var key in delta.Changed)
                {
                    if (painted.TryGetValue(key, out var rect)) union = Union(union, rect);
                }

                foreach (var key in delta.Removed)
                {
                    if (_deliveredPaintedPx.TryGetValue(key, out var previous)) union = Union(union, previous);
                }
            }

            var overlapPairs = OverlapPairs(painted.Values);
            _lastPaintedOverlapPairs = overlapPairs >= 0 ? overlapPairs : null;

            _deliveredPaintedPx.Clear();
            foreach (var pair in painted) _deliveredPaintedPx[pair.Key] = pair.Value;

            var full = delta.All || union.Width <= 0 || union.Height <= 0;
            var keys = full ? snapshot.Cards.Keys.ToArray() : delta.Changed.ToArray();
            var invalidatePosted = _port.Post(() =>
            {
                if (full)
                {
                    Interlocked.Increment(ref _fullDeliveries);
                    _port.InvalidateAll();
                }
                else
                {
                    Interlocked.Increment(ref _deltaDeliveries);
                    Interlocked.Add(ref _invalidatedAreaPx, (long)union.Width * union.Height);
                    _port.InvalidateRegion(union);
                }

                if (keys.Length == 0) return;
                Interlocked.Add(ref _invalidatedCardControls, keys.Length);
                _port.InvalidateCards(keys);
            }, "deliver-invalidate");
            if (!invalidatePosted) return;
            _deliveredFingerprint = snapshot.Fingerprint;
        }
        finally
        {
            if (timing)
            {
                LastDeliverMs = SurfaceFrameTiming.ElapsedMs(deliverStarted);
                SurfaceFrameStageAccount.RecordUi(_windowId, LastDeliverMs.Value);
            }
        }
    }

    private static Rectangle Union(Rectangle a, Rectangle b)
        => a.Width <= 0 || a.Height <= 0 ? b : Rectangle.Union(a, b);

    /// <summary>换钉：把快照定为本拍唯一可读代，并收口上一个 Paint 周期。</summary>
    private void ClosePaintCycle(SurfaceFrameSnapshot snapshot)
    {
        lock (_paintedGenerations)
        {
            if (_paintedGenerations.Count > 1) Interlocked.Increment(ref _mixedGenerationFrames);
            _paintedGenerations.Clear();

            if (_paintedOrder.Count > 1 && _lastPaintedOverlapPairs is > 0 && !IsDeclaredSubsequence(_paintedOrder, snapshot))
            {
                Interlocked.Increment(ref _orderMismatchFrames);
            }

            _paintedOrder.Clear();
        }

        _paintSnapshot = snapshot;
    }

    /// <summary>实际落笔序是否为声明序的单调子序列（声明序唯一来源 = <see cref="SurfaceFrameSnapshot.OrderedKeys"/>）。</summary>
    private static bool IsDeclaredSubsequence(List<string> painted, SurfaceFrameSnapshot snapshot)
    {
        var keys = snapshot.OrderedKeys;
        var rank = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        for (var i = 0; i < keys.Count; i++) rank.TryAdd(keys[i], i);

        var last = -1;
        for (var i = 0; i < painted.Count; i++)
        {
            if (!rank.TryGetValue(painted[i], out var value)) return false;
            if (value < last) return false;
            last = value;
        }

        return true;
    }

    /// <summary>本帧每张卡在窗体客户区像素里的实际落笔盒（卡矩形像素 ⊕ 面位图尺寸 ⊖ 1px 外扩）。</summary>
    private static Dictionary<string, Rectangle> PaintedPixels(SurfaceFrameSnapshot snapshot, float scale)
    {
        var raster = SurfaceRasterSpace.FromRatio(scale);
        var painted = new Dictionary<string, Rectangle>(snapshot.Cards.Count, StringComparer.Ordinal);
        foreach (var pair in snapshot.Cards)
        {
            if (pair.Value.Face is not { } face || face.Width <= 0 || face.Height <= 0) continue;
            var cardPx = raster.Rect(pair.Value.Bounds);
            var outer = SurfaceFaceGeometry.OuterBoundsOfFace(cardPx, face.Size);
            painted[pair.Key] = Rectangle.Inflate(outer, 1, 1);
        }

        return painted;
    }

    /// <summary>落笔盒两两相交的对数（负数 = 卡数超过统计上界，不作判断）。</summary>
    private static int OverlapPairs(IEnumerable<Rectangle> rects)
    {
        var list = new List<Rectangle>(rects);
        if (list.Count < 2) return 0;
        if (list.Count > MaxOverlapSample)
        {
            return -1;
        }

        var pairs = 0;
        for (var i = 0; i < list.Count; i++)
        {
            for (var j = i + 1; j < list.Count; j++)
            {
                var hit = Rectangle.Intersect(list[i], list[j]);
                if (hit.Width > 0 && hit.Height > 0) pairs++;
            }
        }

        return pairs;
    }

    private const int MaxOverlapSample = 64;
}
