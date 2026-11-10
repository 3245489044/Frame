#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace Share.SurfacePaint.Engine;

/// <summary>一卡渲染作业（单卡与批量共用同一构建路径；批量入口的中间形态）。</summary>
/// <param name="Request">跨边界请求。</param>
/// <param name="Token">帧 token（缓存键 / 内容指纹）。</param>
/// <param name="ContentToken">内容 token（归因日志用）。</param>
public sealed record SurfaceFrameJob(EngineSurfaceRequest Request, string Token, string ContentToken);

/// <summary>
/// 引擎帧泵（**载体无关**）：材质声明 → 绘制项 → Engine 帧 → 位图。
/// <para>端口 <see cref="ISurfaceEnginePort"/> 由载体注入（避免框架依赖 Share.Registry/TConfig）。</para>
/// <para>失败返回 null + 原因码（禁静默空位图）。</para>
/// </summary>
public static class SurfaceEngineFramePump
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Bitmap> Cache = new(StringComparer.Ordinal);

    // 引擎帧降级是"持续失败"：同 reason 首次 Warning，5s 内的重复只计数，到期补一条 repeat（Debug）带 count。
    private static readonly Dictionary<string, (long LastMs, int Folded)> _degradedLog = new(StringComparer.Ordinal);
    private static long _degradedEmitted;
    private static long _degradedFolded;

    /// <summary>实际落盘的降级行数（削减验收用）。</summary>
    public static long DegradedLinesEmitted => Interlocked.Read(ref _degradedEmitted);

    /// <summary>被 5s 窗口聚合掉的降级行数。</summary>
    public static long DegradedLinesFolded => Interlocked.Read(ref _degradedFolded);

    private static void LogDegraded(ISurfaceEventLog? log, string reason, string contentToken)
    {
        var key = string.IsNullOrEmpty(reason) ? "unknown" : reason;
        var nowMs = Environment.TickCount64;
        if (_degradedLog.TryGetValue(key, out var state) && nowMs - state.LastMs < 5000)
        {
            _degradedLog[key] = (state.LastMs, state.Folded + 1);
            Interlocked.Increment(ref _degradedFolded);
            return;
        }

        var first = !_degradedLog.ContainsKey(key);
        var folded = state.Folded;
        _degradedLog[key] = (nowMs, 0);
        Interlocked.Increment(ref _degradedEmitted);
        log?.Write(first ? "surface.frame.degraded" : "surface.frame.degraded.repeat",
            new { reason, content = contentToken, count = folded + 1 });
    }

    /// <summary>缓存 LRU 序（尾=最近使用；容量上限内只淘汰最旧一项，不再整表清空）。</summary>
    private static readonly LinkedList<string> CacheOrder = new();

    /// <summary>缓存容量上限。</summary>
    private const int CacheCapacity = 24;

    /// <summary>已退役但可能仍被上一帧绘制引用的位图（延迟一代释放，避免绘制中 Dispose）。</summary>
    private static readonly List<Bitmap> Retired = new();

    private static int _renderRequests;
    private static int _cacheHits;

    /// <summary>实际向引擎端口发起的渲染次数（诊断/断言用）。</summary>
    public static int RenderRequests => Volatile.Read(ref _renderRequests);

    /// <summary>帧缓存命中次数（诊断/断言用）。</summary>
    public static int CacheHits => Volatile.Read(ref _cacheHits);

    /// <summary>开关（配置态；off 仅用于对照/排障）。</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>质量档（full/balanced/minimal）。</summary>
    public static string Quality { get; set; } = "balanced";

    /// <summary>最近一次失败原因（诊断）。</summary>
    public static string LastReason { get; private set; } = "not-requested";

    private static long _retryNotBeforeMs;
    private static int _consecutiveFailures;

    /// <summary>连续失败次数（诊断）。</summary>
    public static int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);

    /// <summary>下一次允许尝试的时刻（<see cref="Environment.TickCount64"/>；诊断）。</summary>
    public static long RetryNotBeforeMs => Volatile.Read(ref _retryNotBeforeMs);

    private static void RecordFailure(string reason)
    {
        LastReason = reason;
        var failures = Interlocked.Increment(ref _consecutiveFailures);
        var exponent = Math.Min(failures - 1, 5);
        var delay = Math.Min(30_000, 500 * (1 << exponent));
        Interlocked.Exchange(ref _retryNotBeforeMs, Environment.TickCount64 + delay);
    }

    private static void RecordSuccess()
    {
        LastReason = string.Empty;
        Interlocked.Exchange(ref _consecutiveFailures, 0);
        Interlocked.Exchange(ref _retryNotBeforeMs, 0);
    }

    /// <summary>以材质取一帧（静态/动态全含）。</summary>
    public static Bitmap? TryFrame(
        SurfaceViewport viewport, ResolvedMaterial? material, SurfaceLightState? light, string quality,
        ISurfaceEnginePort port, SurfaceTextureFrame? backdrop = null, SurfaceGlassSpec? glass = null,
        ISurfaceEventLog? log = null)
    {
        var job = PrepareFrame(viewport, material, light, quality, backdrop, glass, log);
        return job is null ? null : TryFrameJob(job, port, log);
    }

    /// <summary>
    /// 构建一卡渲染作业（**不**发起端口调用）：批量入口用，与单卡 <see cref="TryFrame"/> 共用同一构建路径。
    /// </summary>
    public static SurfaceFrameJob? PrepareFrame(
        SurfaceViewport viewport, ResolvedMaterial? material, SurfaceLightState? light, string quality,
        SurfaceTextureFrame? backdrop = null, SurfaceGlassSpec? glass = null, ISurfaceEventLog? log = null)
    {
        if (material is null || !viewport.IsValid) return null;
        var scale = viewport.Scale;

        // 外阴影需要落在卡片矩形之外 ⇒ 渲染目标按阴影可达半径外扩，内容整体偏移到 (pad, pad)。
        // 粘贴侧以「面尺寸 - 控件尺寸」反推同一 pad 并反向平移（见 SurfacePaintSession）。
        var pad = ShadowPaddingPixels(material, scale);
        var renderViewport = pad > 0
            ? viewport with
            {
                Width = viewport.Width + pad * 2,
                Height = viewport.Height + pad * 2,
                OffsetX = viewport.OffsetX - pad,
                OffsetY = viewport.OffsetY - pad,
                OriginXDip = viewport.OriginXDip - pad / scale,
                OriginYDip = viewport.OriginYDip - pad / scale,
            }
            : viewport;
        var content = pad > 0
            ? new Rectangle(pad, pad, viewport.Width, viewport.Height)
            : viewport.Bounds;

        return PrepareRaw(
            renderViewport, BuildItems(material, content, scale, light, backdrop, glass),
            "material:" + material.MaterialId, light, quality, backdrop, log);
    }

    /// <summary>
    /// 以显式绘制项取一帧（页面场/chrome 等非材质路径；同一 token 命中缓存）。
    /// <para>所有权：缓存是返回位图的**唯一所有者**，调用方只借用（禁 Dispose，禁跨帧持有）。</para>
    /// </summary>
    public static Bitmap? TryFrameRaw(
        SurfaceViewport viewport, IReadOnlyList<SurfaceDrawItem> items, string contentToken,
        SurfaceLightState? light, string quality, ISurfaceEnginePort port,
        SurfaceTextureFrame? backdrop = null, ISurfaceEventLog? log = null)
    {
        if (!viewport.IsValid) return null;
        var job = PrepareRaw(viewport, items, contentToken, light, quality, backdrop, log);
        return job is null ? null : TryFrameJob(job, port, log);
    }

    /// <summary>构建渲染作业（请求 + token）；无效视口 ⇒ null（不发起调用）。</summary>
    private static SurfaceFrameJob? PrepareRaw(
        SurfaceViewport viewport, IReadOnlyList<SurfaceDrawItem> items, string contentToken,
        SurfaceLightState? light, string quality,
        SurfaceTextureFrame? backdrop, ISurfaceEventLog? log)
    {
        if (!viewport.IsValid) return null;

        // 无光不进 D3D 的判定由调用方（场景/会话）负责；本泵保留零光帧能力（ToLight 的既有语义）。
        var dpi = viewport.Dpi > 0 ? viewport.Dpi : 96;

        // L-5：帧光签名必须与进程内唯一光帧一致；不一致 ⇒ 显式记账（以 registry 为准，不静默）。
        // 同源比较（E3）：请求侧签名可能来自帧的 Signature（含时间桶）或 StableSignature（不含时间桶），
        // 二者都代表「同一帧」；只比 StableSignature 会让每帧恒不等（门禁永久红并污染真实降级归因）。
        // 口径与 SurfaceFrameComposer 的跨帧回采样判据一致。
        var registryFrame = SurfaceLightRegistry.Current;
        if (light is SurfaceLightState lightState && lightState.HasValue && registryFrame is not null
            && lightState.LightSignature != registryFrame.Signature
            && lightState.LightSignature != registryFrame.StableSignature)
        {
            LastReason = "light-frame-mismatch";
            log?.Write("surface.light.mismatch", new
            {
                request = lightState.LightSignature,
                registry = registryFrame.Signature,
                stable = registryFrame.StableSignature,
                content = contentToken,
            });
        }

        var lightData = ToLight(light);
        // 引擎着色器按**像素**比较 Spot：DIP → px 只在这里转换一次（卡片/页场同源）。
        var lightScale = dpi / 96f;
        if (lightData.SpotRadiusDips > 0f && Math.Abs(lightScale - 1f) > 1e-4f)
        {
            lightData = lightData with
            {
                SpotLocalX = lightData.SpotLocalX * lightScale,
                SpotLocalY = lightData.SpotLocalY * lightScale,
                SpotRadiusDips = lightData.SpotRadiusDips * lightScale,
            };
        }

        // 背景原点换成为**卡片相对** DIP：着色器只需 (origin + local) / 纹理尺寸 即可对齐屏幕位置。
        // 背景帧是跨卡共享的，必须 with 派生副本，禁就地改共享实例。
        var frameBackdrop = backdrop is { Available: true } rawBackdrop
            ? rawBackdrop with
            {
                OriginX = SurfaceGlassCompositionMath.CardRelativeOrigin(rawBackdrop.OriginX, viewport.OriginXDip),
                OriginY = SurfaceGlassCompositionMath.CardRelativeOrigin(rawBackdrop.OriginY, viewport.OriginYDip),
            }
            : backdrop;

        var request = new EngineSurfaceRequest(
            viewport.Width, viewport.Height, dpi,
            (light?.CacheToken ?? "no-light") + "|" + contentToken,
            quality, lightData, items, frameBackdrop);

        var token = EngineSurfaceBridge.FrameTokenOf(request, items);
        return new SurfaceFrameJob(request, token, contentToken);
    }

    /// <summary>渲染作业：缓存 → 退避 → 端口 → 位图 → 缓存落位（单卡路径的唯一实现）。</summary>
    private static Bitmap? TryFrameJob(
        SurfaceFrameJob job, ISurfaceEnginePort port, ISurfaceEventLog? log)
    {
        if (port is null)
        {
            LastReason = "port-missing";
            return null;
        }

        var token = job.Token;
        var contentToken = job.ContentToken;

        // 缓存优先于退避：退避只抑制「新请求」，不得把已缓存的可用帧也一起挡掉。
        lock (Gate)
        {
            if (Cache.TryGetValue(token, out var cached))
            {
                Interlocked.Increment(ref _cacheHits);
                Touch(token);
                return cached;
            }
        }

        // 负缓存/退避：设备丢失或连续失败期间不允许每个控件每帧重试。
        if (Environment.TickCount64 < Volatile.Read(ref _retryNotBeforeMs))
        {
            LastReason = "retry-backoff";
            return null;
        }

        Interlocked.Increment(ref _renderRequests);
        if (!port.TryRender(job.Request, out var frame, out var reason) || frame is null || !frame.HasPixels)
        {
            var failure = frame is null
                ? reason
                : (string.IsNullOrEmpty(frame.Reason) ? "no-pixels" : frame.Reason);
            LastReason = string.IsNullOrEmpty(failure) ? "engine-frame-missing" : failure;
            if (IsTransient(LastReason))
            {
                // NotReady/积压是节奏问题，不是故障：不升级熔断、不触发全局退避。
                log?.Write("surface.frame.pending", new { reason = LastReason, content = contentToken });
                return null;
            }

            RecordFailure(LastReason);
            LogDegraded(log, LastReason, contentToken);
            return null;
        }

        return StoreFrame(frame, token, contentToken, log);
    }

    /// <summary>节奏类原因（未就绪/积压）：不升级熔断，仅下一拍重试。</summary>
    private static bool IsTransient(string reason)
        => reason is "frame-not-ready" or "readback-backlogged" or "retry-backoff";

    /// <summary>
    /// 批量取帧：缓存命中照旧即时返回；未命中合并成**一次**端口批量调用（失败按卡归因）。
    /// <para>
    /// 调用方必须在「卡间无像素依赖」时使用（分层累加器生效时卡 N 的裁片依赖卡 N−1 的面 ⇒ 只能逐卡）。
    /// </para>
    /// </summary>
    /// <param name="jobs">与输出同序的作业（null = 本卡不参渲，例如材质缺失）。</param>
    /// <param name="port">引擎端口。</param>
    /// <param name="log">事件日志。</param>
    /// <param name="reasons">逐卡失败原因（成功位为空串）。</param>
    public static Bitmap?[] TryFrameMany(
        IReadOnlyList<SurfaceFrameJob?> jobs, ISurfaceEnginePort port, ISurfaceEventLog? log,
        out string[] reasons)
    {
        var count = jobs?.Count ?? 0;
        var results = new Bitmap?[count];
        reasons = new string[count];
        if (count == 0) return results;
        if (port is null)
        {
            for (var i = 0; i < count; i++) reasons[i] = "port-missing";
            LastReason = "port-missing";
            return results;
        }

        var pending = new List<(int Index, SurfaceFrameJob Job)>(count);
        var requests = new List<EngineSurfaceRequest>(count);
        for (var i = 0; i < count; i++)
        {
            var job = jobs![i];
            if (job is null) continue;

            lock (Gate)
            {
                if (Cache.TryGetValue(job.Token, out var cached))
                {
                    Interlocked.Increment(ref _cacheHits);
                    Touch(job.Token);
                    results[i] = cached;
                    continue;
                }
            }

            pending.Add((i, job));
            requests.Add(job.Request);
        }

        if (pending.Count == 0) return results;

        if (Environment.TickCount64 < Volatile.Read(ref _retryNotBeforeMs))
        {
            LastReason = "retry-backoff";
            foreach (var (index, _) in pending) reasons[index] = "retry-backoff";
            return results;
        }

        Interlocked.Add(ref _renderRequests, pending.Count);
        var frames = new EngineSurfaceFrame?[pending.Count];
        var batchReasons = new string[pending.Count];
        port.TryRenderMany(requests, frames, batchReasons);

        for (var k = 0; k < pending.Count; k++)
        {
            var (index, job) = pending[k];
            var frame = frames[k];
            if (frame is null || !frame.HasPixels)
            {
                var failure = frame is null
                    ? batchReasons[k]
                    : (string.IsNullOrEmpty(frame.Reason) ? "no-pixels" : frame.Reason);
                failure = string.IsNullOrEmpty(failure) ? "engine-frame-missing" : failure;
                reasons[index] = failure;
                LastReason = failure;
                if (IsTransient(failure))
                {
                    log?.Write("surface.frame.pending", new { reason = failure, content = job.ContentToken });
                    continue;
                }

                RecordFailure(failure);
                LogDegraded(log, failure, job.ContentToken);
                continue;
            }

            results[index] = StoreFrame(frame, job.Token, job.ContentToken, log);
            if (results[index] is null)
            {
                reasons[index] = string.IsNullOrEmpty(LastReason) ? "bitmap-conversion-failed" : LastReason;
            }
        }

        return results;
    }

    /// <summary>帧 → 位图 → 缓存落位（引擎回读是异步 FIFO，缓存键用实际帧 token）。</summary>
    private static Bitmap? StoreFrame(
        EngineSurfaceFrame frame, string token, string contentToken, ISurfaceEventLog? log)
    {
        var bitmap = ToBitmap(frame, out var conversionReason);
        if (bitmap is null)
        {
            // E-11：像素不完整不得画半帧；失败可见化后回退载体绘制。
            LastReason = conversionReason;
            RecordFailure(conversionReason);
            LogDegraded(log, conversionReason, contentToken);
            return null;
        }

        // 引擎回读是异步 FIFO：返回帧的 token 可能对应上一拍请求。
        // 缓存键必须用**实际帧 token**，否则旧像素会被贴上新 token 永久复用（D2）。
        var actualToken = string.IsNullOrEmpty(frame.FrameToken) ? token : frame.FrameToken;
        lock (Gate)
        {
            // 同一 token 可能已被并发帧写入：以首个命中为准，后者释放自己的副本（缓存所有权唯一）。
            if (Cache.TryGetValue(actualToken, out var existing))
            {
                bitmap.Dispose();
                Interlocked.Increment(ref _cacheHits);
                Touch(actualToken);
                return existing;
            }

            // LRU：只淘汰最旧一项（上一代延迟释放，避免绘制中 Dispose）。
            if (Cache.Count >= CacheCapacity && CacheOrder.First is { } oldest)
            {
                CacheOrder.RemoveFirst();
                if (Cache.Remove(oldest.Value, out var evicted))
                {
                    Retired.Add(evicted);
                }

                while (Retired.Count > CacheCapacity)
                {
                    Retired[0].Dispose();
                    Retired.RemoveAt(0);
                }
            }

            Cache[actualToken] = bitmap;
            CacheOrder.AddLast(actualToken);
        }

        RecordSuccess();
        return bitmap;
    }



    /// <summary>把命中项移到 LRU 尾部（调用方持 <see cref="Gate"/>）。</summary>
    private static void Touch(string token)
    {
        var node = CacheOrder.Find(token);
        if (node is null)
        {
            CacheOrder.AddLast(token);
            return;
        }

        if (!ReferenceEquals(node, CacheOrder.Last))
        {
            CacheOrder.Remove(node);
            CacheOrder.AddLast(node);
        }
    }

    /// <summary>清空帧缓存（换肤/测试）。延迟一代释放：本代转入退役区，下次清空时才 Dispose。</summary>
    public static void ClearCache()
    {
        lock (Gate)
        {
            foreach (var stale in Retired) stale.Dispose();
            Retired.Clear();
            foreach (var value in Cache.Values) Retired.Add(value);
            Cache.Clear();
            CacheOrder.Clear();
        }
    }

    private static SurfaceFrameLightData ToLight(SurfaceLightState? light)
    {
        // 无光 ⇒ 零光帧（强度/环境/着色全 0）：引擎照常出像素，但不伪造太阳。
        if (light is not { HasValue: true } value) return default;
        return new SurfaceFrameLightData(
            value.DirectionX, value.DirectionY, value.DirectionZ,
            value.Intensity, value.Ambient, value.Warmth, value.TintArgb,
            value.SpotLocalX, value.SpotLocalY, value.SpotRadiusDips, value.Shade);
    }

    /// <summary>本材质为容纳外阴影所需的单边外扩（像素；0 ⇒ 不需要扩大目标）。</summary>
    private static int ShadowPaddingPixels(ResolvedMaterial material, float scale)
    {
        var parsed = ResolvedLayerSpecProjection.ParseCached(material.Layers);
        var reach = 0f;
        for (var i = 0; i < parsed.Specs.Count; i++)
        {
            var spec = parsed.Specs[i];
            if (spec.Kind != LayerPrimitive.Shadow) continue;

            var candidate = SurfaceShadowGeometryMath.ReachDip(spec.Blur, spec.Spread, spec.OffsetX, spec.OffsetY);
            if (candidate > reach) reach = candidate;
        }

        return SurfaceShadowGeometryMath.ToPaddingPixels(reach, scale);
    }

    private static IReadOnlyList<SurfaceDrawItem> BuildItems(
        ResolvedMaterial material, Rectangle bounds, float scale, SurfaceLightState? light,
        SurfaceTextureFrame? backdrop = null, SurfaceGlassSpec? glass = null)
    {
        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers);
        var ordered = SurfacePaintPlan.Order(specs.Specs, includeStatic: true, includeDynamic: true);
        var items = new List<SurfaceDrawItem>(ordered.Count + 1);
        var hasBackdropItem = false;

        // 真玻璃基底：只有真实背景源 + 可达玻璃层时才生成（无源不生成，禁以 Fill 冒充）。
        if (backdrop is { Available: true } && glass is { Tier: >= GlassTier.T0 })
        {
            var radius = Math.Max(0f, specs.MaterialRadius) * scale;
            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                radius, unchecked((uint)glass.TintArgb), 1f, 0f,
                SurfaceDrawKind.Backdrop, SurfaceDrawFlags.Decor,
                glass.BlurSigma, glass.RefractStrength, glass.Dispersion, glass.FresnelStrength,
                textureId: 1));
            hasBackdropItem = true;
        }

        foreach (var spec in ordered)
        {
            // 材质自身的 backdrop 层由上面唯一一条基底项替代（避免双画/双采样）。
            if (hasBackdropItem && spec.Kind == LayerPrimitive.Backdrop) continue;
            var kind = spec.Kind switch
            {
                LayerPrimitive.Fill => SurfaceDrawKind.Fill,
                LayerPrimitive.Gradient => SurfaceDrawKind.Gradient,
                LayerPrimitive.Stroke => SurfaceDrawKind.Edge,
                LayerPrimitive.Shadow => SurfaceDrawKind.Shadow,
                LayerPrimitive.InnerShadow => SurfaceDrawKind.Edge,
                LayerPrimitive.Backdrop => SurfaceDrawKind.Backdrop,
                LayerPrimitive.Specular => SurfaceDrawKind.Spot,
                LayerPrimitive.Texture => SurfaceDrawKind.Texture,
                LayerPrimitive.Decal => SurfaceDrawKind.Texture,
                LayerPrimitive.Noise => SurfaceDrawKind.Noise,
                _ => SurfaceDrawKind.Fill,
            };

            // 无光 ⇒ 不生成 specular 项（不得用零强度伪造高光；高光必须来自 Engine 光帧）。
            if (kind == SurfaceDrawKind.Spot && light is not { HasValue: true })
            {
                continue;
            }

            if (!spec.HasColor && spec.Kind is not (LayerPrimitive.Backdrop or LayerPrimitive.Specular))
            {
                continue;
            }

            var radius = Math.Max(spec.RadiusDeclared, specs.MaterialRadius) * scale;
            var width = spec.Width * scale;
            var blur = spec.Blur * scale;
            var opacity = spec.Kind == LayerPrimitive.Specular ? 0.85f : 1f;

            var x = bounds.X;
            var y = bounds.Y;
            var w = bounds.Width;
            var h = bounds.Height;
            var param0 = spec.Angle;
            var param1 = width;
            var param2 = blur;
            if (spec.Kind == LayerPrimitive.Shadow)
            {
                // 阴影盒必须 > 卡片盒，否则 SDF 落在盒外、被目标裁掉 = 永远看不见投影。
                var (inflate, offsetY) = SurfaceShadowGeometryMath.ShadowBox(
                    spec.Blur, spec.Spread, spec.OffsetY, scale);
                x -= inflate;
                y -= inflate;
                w += inflate * 2;
                h += inflate * 2;
                param1 = offsetY; // 着色器 Kind==6：Params.y = 下移像素
                param2 = Math.Max(blur, 1f);
            }

            items.Add(new SurfaceDrawItem(
                x, y, w, h,
                radius, unchecked((uint)spec.ColorArgb), opacity, spec.Z,
                kind, SurfaceDrawFlags.Decor,
                param0, param1, param2, spec.Strength));
        }

        return items;
    }

    private static Bitmap? ToBitmap(EngineSurfaceFrame frame, out string reason)
    {
        reason = string.Empty;
        var expected = frame.Width * frame.Height * SurfacePixelFormat.BytesPerPixel;
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Rgba.Length < expected)
        {
            // E-11：长度不足即失败（禁静默画半帧）。
            reason = "pixels-truncated";
            return null;
        }

        // 引擎帧 = 直通 RGBA；GDI+ 位图 = 预乘 BGRA。转换只在 SurfacePixelFormat 一处发生。
        var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppPArgb);
        var data = bitmap.LockBits(
            new Rectangle(0, 0, frame.Width, frame.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var row = new byte[frame.Width * SurfacePixelFormat.BytesPerPixel];
            var source = frame.Rgba;
            for (var y = 0; y < frame.Height; y++)
            {
                var offset = y * frame.Width * SurfacePixelFormat.BytesPerPixel;
                if (offset + row.Length > source.Length)
                {
                    reason = "pixels-truncated";
                    bitmap.Dispose();
                    return null;
                }
                SurfacePixelFormat.RgbaToPremultipliedBgra(
                    new ReadOnlySpan<byte>(source, offset, row.Length), row);
                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }
}

