#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using Card.Surface.Contract;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Raster;
using Ui.Vocabulary;
using UiBackend;

namespace Share.SurfacePaint.Blur;

/// <summary>
/// 模糊服务的本地实现：预算 → 配方 → 按区域模糊 → 跨控件缓存/节流。
/// <para>性能事实：同一窗口内相同键（材质/σ/区域/背板版本/配方）只算一次，后续控件直接拿同一帧；
/// <c>IntervalMs</c> 内背板换版也复用上一代结果（节流），避免滚动时逐控件全量重算。</para>
/// <para>所有失败返回 false + 原因码，不抛业务异常；缓存持有帧引用，不复制像素。</para>
/// </summary>
public sealed class SurfaceBlurService : ISurfaceBlurService, IDisposable
{
    /// <summary>计划原因：正常规划。</summary>
    public const string ReasonPlanned = "blur-planned";

    /// <summary>计划原因：σ 被 <c>budget.MaxBlurSigma</c> 钳制。</summary>
    public const string ReasonClamped = "blur-clamped";

    /// <summary>计划/执行原因：σ=0（材质无模糊或预算禁止）。</summary>
    public const string ReasonDisabled = "blur-disabled";

    /// <summary>执行原因：本拍现算。</summary>
    public const string ReasonComputed = "blur-computed";

    /// <summary>执行原因：同键命中缓存。</summary>
    public const string ReasonCached = "blur-cached";

    /// <summary>执行原因：重算间隔未到，复用上一代结果。</summary>
    public const string ReasonThrottled = "blur-throttled";

    /// <summary>失败原因：计划与请求不一致（调用方拿旧计划）。</summary>
    public const string ReasonPlanStale = "blur-plan-stale";

    /// <summary>失败原因：背板像素为空/不可用。</summary>
    public const string ReasonBackdropUnavailable = "blur-backdrop-unavailable";

    /// <summary>失败原因：背板像素格式不是 sRGB RGBA8。</summary>
    public const string ReasonFormatUnsupported = "blur-format-unsupported";

    /// <summary>失败原因：区域为空。</summary>
    public const string ReasonRegionEmpty = "blur-region-empty";

    /// <summary>失败原因：区域越出窗口（背板不可能覆盖）。</summary>
    public const string ReasonRegionOutside = "blur-region-outside-backdrop";

    /// <summary>失败原因：像素算法抛异常（类型进原因码）。</summary>
    public const string ReasonComputeFailed = "blur-compute-failed";

    /// <summary>失败原因：服务已释放。</summary>
    public const string ReasonDisposed = "blur-disposed";

    private readonly object _sync = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _index = new(StringComparer.Ordinal);
    private readonly LinkedList<CacheEntry> _order = new();
    private readonly Dictionary<string, ThrottleEntry> _throttle = new(StringComparer.Ordinal);
    private readonly int _maxEntries;
    private readonly long _maxCachedPixels;
    private readonly Func<long> _clock;
    private long _cachedPixels;
    private int _disposed;

    /// <summary>构造服务。</summary>
    /// <param name="maxEntries">缓存条目上限（≥1）。</param>
    /// <param name="maxCachedPixels">缓存像素总量上限（≥1；按帧宽×高累计）。</param>
    /// <param name="clockMs">毫秒时钟（可注入以测试节流；缺省 <see cref="Environment.TickCount64"/>）。</param>
    public SurfaceBlurService(
        int maxEntries = 64,
        long maxCachedPixels = 16L * 1024 * 1024,
        Func<long>? clockMs = null)
    {
        if (maxEntries <= 0) throw new ArgumentOutOfRangeException(nameof(maxEntries), maxEntries, "缓存条目上限必须为正");
        if (maxCachedPixels <= 0) throw new ArgumentOutOfRangeException(nameof(maxCachedPixels), maxCachedPixels, "缓存像素上限必须为正");

        _maxEntries = maxEntries;
        _maxCachedPixels = maxCachedPixels;
        _clock = clockMs ?? (static () => Environment.TickCount64);
    }

    /// <summary>当前缓存条目数（诊断/测试）。</summary>
    public int Count
    {
        get
        {
            lock (_sync) return _index.Count;
        }
    }

    /// <inheritdoc />
    public SurfaceBlurPlan Plan(in SurfaceBlurRequest request)
    {
        var budget = request.Budget
            ?? throw new ArgumentNullException(nameof(request), "SurfaceBlurRequest.Budget 不得为空（禁静默使用缺省预算）");
        if (string.IsNullOrWhiteSpace(request.MaterialId))
        {
            throw new ArgumentException("MaterialId 不得为空：它是模糊缓存身份的一部分", nameof(request));
        }

        if (!request.Window.IsValid)
        {
            throw new ArgumentException("WindowSurfaceKey 不可用于取样（WindowId/WidthPx/HeightPx 必须成立）", nameof(request));
        }

        if (request.Window.Dpi <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Window.Dpi, "窗口 DPI 必须为正");
        }

        var maxSigma = float.IsFinite(budget.MaxBlurSigma) ? budget.MaxBlurSigma : 0f;
        var requested = float.IsFinite(request.SigmaDip) && request.SigmaDip > 0f ? request.SigmaDip : 0f;

        float effectiveSigma;
        string reason;
        if (maxSigma <= 0f)
        {
            // 预算禁止模糊：σ 是唯一可见的降级轴，必须显式给出 0，不得用隐藏系数降幅。
            effectiveSigma = 0f;
            reason = ReasonDisabled;
        }
        else
        {
            var cap = Math.Min(maxSigma, SurfaceBlurRecipeMath.MaxBlurSigmaDip);
            effectiveSigma = Math.Min(requested, cap);
            reason = effectiveSigma < requested ? ReasonClamped : ReasonPlanned;
            if (effectiveSigma <= 0f) reason = ReasonDisabled;
        }

        var scale = SurfaceRasterSpace.AtDpi(request.Window.Dpi).Scale;
        var sigmaPixels = SurfaceBlurRecipeMath.SigmaToPixels(effectiveSigma, scale);
        var viewportPixels = (int)Math.Min(
            int.MaxValue, (long)request.Window.WidthPx * request.Window.HeightPx);
        var recipe = SurfaceBlurRecipeMath.Resolve(sigmaPixels, budget, viewportPixels, readbackLatencyMs: 0d);
        var key = SurfaceBlurCacheKey.Build(
            request, effectiveSigma, sigmaPixels, recipe, includeBackdropVersion: true);

        return new SurfaceBlurPlan(
            effectiveSigma,
            sigmaPixels,
            recipe.DownsampleDivisor,
            recipe.TapCount,
            recipe.StepTexels,
            recipe.MinIntervalMs,
            key,
            reason);
    }

    /// <inheritdoc />
    public bool TryBlur(
        in SurfaceBlurRequest request, in SurfaceBlurPlan plan,
        out SurfaceRasterFrame result, out string reason)
    {
        result = null!;

        if (Volatile.Read(ref _disposed) == 1)
        {
            reason = ReasonDisposed;
            return false;
        }

        var expected = Plan(request);
        if (!string.Equals(expected.CacheKey, plan.CacheKey, StringComparison.Ordinal))
        {
            reason = ReasonPlanStale;
            return false;
        }

        if (plan.EffectiveSigmaDip <= 0f)
        {
            reason = ReasonDisabled;
            return false;
        }

        var pixels = request.Backdrop.Pixels;
        if (pixels is null)
        {
            reason = string.IsNullOrEmpty(request.Backdrop.Reason)
                ? ReasonBackdropUnavailable
                : UiReason.Format(ReasonBackdropUnavailable, request.Backdrop.Reason);
            return false;
        }

        if (pixels.Format != SurfaceRasterFormat.SrgbRgba8)
        {
            reason = ReasonFormatUnsupported;
            return false;
        }

        if (request.Region.IsEmpty)
        {
            reason = ReasonRegionEmpty;
            return false;
        }

        var space = SurfaceRasterSpace.AtDpi(request.Window.Dpi);
        var regionPx = space.Rect(new RectangleF(
            request.Region.X, request.Region.Y, request.Region.W, request.Region.H));
        var windowPx = new Rectangle(0, 0, request.Window.WidthPx, request.Window.HeightPx);
        if (!windowPx.Contains(regionPx))
        {
            reason = ReasonRegionOutside;
            return false;
        }

        var recipe = new SurfaceBlurRecipeValues(
            plan.DownsampleDivisor, plan.TapCount, plan.StepTexels, plan.MinIntervalMs);
        var stableKey = SurfaceBlurCacheKey.Build(
            request, plan.EffectiveSigmaDip, plan.EffectiveSigmaPixels, recipe, includeBackdropVersion: false);
        var now = _clock();

        lock (_sync)
        {
            if (_index.TryGetValue(plan.CacheKey, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                result = node.Value.Frame;
                reason = ReasonCached;
                return true;
            }

            if (plan.MinIntervalMs > 0
                && _throttle.TryGetValue(stableKey, out var throttled)
                && string.Equals(throttled.WindowId, request.Window.WindowId, StringComparison.Ordinal)
                && now >= throttled.AtMs
                && now - throttled.AtMs < plan.MinIntervalMs)
            {
                result = throttled.Frame;
                reason = ReasonThrottled;
                return true;
            }
        }

        SurfaceRasterFrame computed;
        try
        {
            computed = Blur(pixels, plan, space.Scale);
        }
        catch (Exception ex)
        {
            reason = UiReason.Format(ReasonComputeFailed, ex.GetType().Name);
            return false;
        }

        lock (_sync)
        {
            StoreLocked(plan.CacheKey, request.Window.WindowId, computed);
            _throttle[stableKey] = new ThrottleEntry(request.Window.WindowId, computed, _clock());
        }

        result = computed;
        reason = ReasonComputed;
        return true;
    }

    /// <summary>丢弃某窗口的全部模糊缓存（窗口关闭 / 几何代次整体失效）。</summary>
    /// <param name="windowId">窗口标识。</param>
    public void Forget(string windowId)
    {
        if (string.IsNullOrEmpty(windowId)) return;

        lock (_sync)
        {
            var node = _order.First;
            while (node is not null)
            {
                var next = node.Next;
                if (string.Equals(node.Value.WindowId, windowId, StringComparison.Ordinal))
                {
                    _order.Remove(node);
                    _index.Remove(node.Value.Key);
                    _cachedPixels -= node.Value.Pixels;
                }

                node = next;
            }

            List<string>? stale = null;
            foreach (var pair in _throttle)
            {
                if (string.Equals(pair.Value.WindowId, windowId, StringComparison.Ordinal))
                {
                    (stale ??= new List<string>()).Add(pair.Key);
                }
            }

            if (stale is not null)
            {
                for (var i = 0; i < stale.Count; i++) _throttle.Remove(stale[i]);
            }
        }
    }

    /// <summary>清空全部缓存。</summary>
    public void Clear()
    {
        lock (_sync)
        {
            _index.Clear();
            _order.Clear();
            _throttle.Clear();
            _cachedPixels = 0;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        Clear();
    }

    private static SurfaceRasterFrame Blur(
        SurfaceRasterFrame source, in SurfaceBlurPlan plan, float dpiScale)
    {
        // σ→半径的唯一换算在 SurfaceFaceGeometry（内部委托 SurfaceRasterMath.BlurRadiusOf）。
        var radius = SurfaceFaceGeometry.BlurRadiusPx(plan.EffectiveSigmaDip, dpiScale);
        using var bitmap = SurfaceRasterFrameBitmap.ToBitmap(source);
        using var blurred = SurfaceRaster.Blur(bitmap, radius);
        return SurfaceRasterFrameBitmap.ToFrame(blurred);
    }

    private void StoreLocked(string key, string windowId, SurfaceRasterFrame frame)
    {
        if (_index.TryGetValue(key, out var existing))
        {
            _order.Remove(existing);
            _index.Remove(key);
            _cachedPixels -= existing.Value.Pixels;
        }

        var node = _order.AddFirst(new CacheEntry(key, windowId, frame));
        _index[key] = node;
        _cachedPixels += (long)frame.Width * frame.Height;

        while (_index.Count > _maxEntries || _cachedPixels > _maxCachedPixels)
        {
            var last = _order.Last;
            if (last is null) break;
            _order.RemoveLast();
            _index.Remove(last.Value.Key);
            _cachedPixels -= last.Value.Pixels;
        }
    }

    private sealed class CacheEntry
    {
        internal CacheEntry(string key, string windowId, SurfaceRasterFrame frame)
        {
            Key = key;
            WindowId = windowId;
            Frame = frame;
            Pixels = (long)frame.Width * frame.Height;
        }

        internal string Key { get; }

        internal string WindowId { get; }

        internal SurfaceRasterFrame Frame { get; }

        internal long Pixels { get; }
    }

    private readonly record struct ThrottleEntry(string WindowId, SurfaceRasterFrame Frame, long AtMs);
}
