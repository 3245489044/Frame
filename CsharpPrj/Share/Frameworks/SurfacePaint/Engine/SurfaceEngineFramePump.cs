#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.Concurrency;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace Share.SurfacePaint.Engine;

/// <summary>一卡渲染作业（单卡与批量共用同一构建路径；批量入口的中间形态）。</summary>
/// <param name="Request">跨边界请求。</param>
/// <param name="Token">帧 token（缓存键 / 内容指纹）。</param>
/// <param name="ContentToken">内容 token（归因日志用）。</param>
/// <param name="Domain">缓存域（窗口 id；多窗口不得互相命中）。</param>
/// <param name="Role">限流角色（材质槽：panel_surface / host_surface / …；空 = 不区分）。
/// 壳与卡可能共用同一材质 id，只按内容键限流会让壳的失败冷却掉卡的额度。</param>
public sealed record SurfaceFrameJob(
    EngineSurfaceRequest Request, string Token, string ContentToken, string Domain = "", string Role = "");

/// <summary>
/// 引擎帧泵（**载体无关**）：材质声明 → 绘制项 → Engine 帧 → 位图。
/// <para>端口 <see cref="ISurfaceEnginePort"/> 由载体注入（避免框架依赖 Share.Registry/TConfig）。</para>
/// <para>失败返回 null + 原因码（禁静默空位图）。</para>
/// </summary>
public static class SurfaceEngineFramePump
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Bitmap> Cache = new(StringComparer.Ordinal);

    /// <summary>实际落盘的降级行数（削减验收用）；与刷新渲染器共用同一发射闸。</summary>
    public static long DegradedLinesEmitted => SurfaceDegradationLog.EmittedLines;

    /// <summary>被 5s 窗口聚合掉的降级行数。</summary>
    public static long DegradedLinesFolded => SurfaceDegradationLog.FoldedLines;

    /// <summary>
    /// 仍在宽限期内、会阻塞同键重提交的在途键数（降级行的可观测字段）：
    /// 0 ⇒ 在途闸已收敛（下一拍失败是新一轮而非积压未清）；&gt;0 ⇒ 上一次「帧未就绪」仍未被成功帧清除。
    /// </summary>
    public static int ResubmitInFlight => Inflight.ActiveCount;

    /// <summary>
    /// 降级行落盘（**唯一降频实现**）：同 (reason, content) 5s 窗口内只落一条，其余折叠计数。
    /// <para>发射策略单源 = <see cref="SurfaceDegradationLog"/>；帧泵与刷新渲染器共用同一闸。</para>
    /// </summary>
    /// <param name="log">事件日志（可空）。</param>
    /// <param name="reason">降级原因码。</param>
    /// <param name="contentToken">内容/主体（窗口、宿主 id 等）。</param>
    internal static void LogDegraded(ISurfaceEventLog? log, string reason, string contentToken)
    {
        var verdict = SurfaceDegradationLog.Observe(reason, contentToken);
        if (!verdict.Emit) return;

        if (verdict.First)
        {
            log?.Write("surface.frame.degraded", new { reason, content = contentToken, resubmitInFlight = ResubmitInFlight });
            return;
        }

        log?.Write("surface.frame.degraded.repeat", new
        {
            reason,
            content = contentToken,
            count = verdict.Folded + 1,
            resubmitInFlight = ResubmitInFlight,
        });
    }

    /// <summary>缓存 LRU 序（尾=最近使用；容量上限内只淘汰最旧一项，不再整表清空）。</summary>
    private static readonly LinkedList<string> CacheOrder = new();

    /// <summary>瞬态降级冷却（key → 到期 TickCount64）：降级后 2s 内不再发起端口调用。</summary>
    private static readonly ConcurrentDictionary<string, long> DegradeUntil = new(StringComparer.Ordinal);

    /// <summary>
    /// 在途闸（通用重试策略，实现在 Modules.Concurrency）：键 = 域|请求 token。
    /// <para>引擎回 `frame-not-ready` = 上一份同 token 请求仍在画；宽限期内不占尺寸额度、不再提交
    /// （重提交只会把「未就绪」叠成「永不就绪」），超过宽限才放一次跨拍重试。</para>
    /// </summary>
    private static readonly InflightGate Inflight = new(500);

    /// <summary>瞬态预算（按内容键；成功一次即清零）。</summary>
    private static readonly ConcurrentDictionary<string, TransientBudget> TransientBudgets = new(StringComparer.Ordinal);

    private const int DegradeCooldownMs = 2000;

    private const int TransientSoftLimit = 3;
    private const int TransientHardLimit = 8;

    /// <summary>
    /// B1：每拍每个「尺寸槽」允许提交的卡数。设备侧同一 (W,H,Dpi) 共用一条回读 FIFO、容量 2
    /// （SurfaceFrameDeviceHost.SlotReadbackCapacity），一拍内 15 张同尺寸卡全提交必然满态。
    /// 这里按槽限流并轮转，保证每张卡在有限拍内至少成功一次（成功即入缓存，环才可能断开）。
    /// </summary>
    private const int SlotPacePerBeat = 2;

    /// <summary>B1：按尺寸槽轮转的提交游标（key → 本拍起点序号）。</summary>
    private static readonly ConcurrentDictionary<string, int> SlotCursor = new(StringComparer.Ordinal);

    /// <summary>B1：单卡路径的按槽配额窗口（key → 窗口起点 + 已提交数）；与批量路径同一额度口径。</summary>
    private static readonly ConcurrentDictionary<string, (long Start, int Count)> SlotWindow = new(StringComparer.Ordinal);

    private const int SlotWindowMs = 1000;

    /// <summary>
    /// 取本拍该尺寸槽的一个提交额度（每槽每 <see cref="SlotWindowMs"/> 最多 <see cref="SlotPacePerBeat"/> 个）。
    /// 设备侧同尺寸共用一条容量 2 的回读 FIFO，超过额度的提交只会换来满态/未就绪。
    /// </summary>
    private static bool TryTakeSlotBudget(SurfaceFrameJob job)
    {
        var key = SlotPaceKey(job);
        var now = Environment.TickCount64;
        while (true)
        {
            if (!SlotWindow.TryGetValue(key, out var state) || now - state.Start >= SlotWindowMs)
            {
                if (!SlotWindow.TryGetValue(key, out state))
                {
                    if (SlotWindow.TryAdd(key, (now, 1))) return true;
                    continue;
                }

                if (SlotWindow.TryUpdate(key, (now, 1), state)) return true;
                continue;
            }

            if (state.Count >= SlotPacePerBeat) return false;
            if (SlotWindow.TryUpdate(key, (state.Start, state.Count + 1), state)) return true;
        }
    }

    private static string SlotPaceKey(SurfaceFrameJob job)
        => CacheKey(job.Domain, job.Request.Width + "x" + job.Request.Height + "@" + job.Request.Dpi);

    private static string CacheKey(string domain, string token)
        => string.IsNullOrEmpty(domain) ? token : domain + "|" + token;

    private static TransientBudget BudgetFor(SurfaceFrameJob job)
        => TransientBudgets.GetOrAdd(
            BudgetKey(job),
            static _ => new TransientBudget("readback", TransientSoftLimit, TransientHardLimit));

    /// <summary>
    /// 瞬态预算/降级冷却键：域 | 角色 | 内容。
    /// <para>角色必须参与：面板壳与卡片可能共用同一材质 id（如 <c>panel_surface</c> → <c>panel_card_ref</c>），
    /// 只按内容键会让壳的一次失败把卡的额度一起冷却掉。</para>
    /// </summary>
    private static string BudgetKey(SurfaceFrameJob job)
        => CacheKey(
            job.Domain,
            (string.IsNullOrEmpty(job.Role) ? "-" : job.Role) + "|" +
            (string.IsNullOrEmpty(job.ContentToken) ? "no-content" : job.ContentToken));

    /// <summary>测试/排障：清空瞬态预算、降级冷却与在途闸（不触碰帧缓存）。</summary>
    public static void ResetTransientBudgets()
    {
        TransientBudgets.Clear();
        DegradeUntil.Clear();
        Inflight.ClearAll();
    }

    /// <summary>当前受预算跟踪的内容键数（诊断）。</summary>
    public static int TransientBudgetCount => TransientBudgets.Count;

    /// <summary>当前在途（已回未就绪、等跨拍重试）的请求数（诊断）。</summary>
    public static int PendingRenderCount => Inflight.Count;

    /// <summary>缓存容量上限（条数兜底；主约束见 <see cref="CacheByteLimit"/>）。</summary>
    private const int CacheCapacity = 24;

    /// <summary>
    /// 活体帧缓存字节预算（默认 96 MB）。
    /// <para>条数上限单独存在时会放大内存：24 张 1600×1000（6.1 MB/张）≈ 147 MB，
    /// 叠加退役区（再 24 张）≈ 294 MB。字节预算把「张数」换成「面积」，大卡先被淘汰、小卡可多留。</para>
    /// <para>可写：仅测试/对照用（设为 <see cref="long.MaxValue"/> 复原旧的纯条数口径）。</para>
    /// </summary>
    public static long CacheByteLimit { get; set; } = 96L * 1024 * 1024;

    /// <summary>
    /// 退役区字节预算（默认 32 MB）：已淘汰但可能仍被上一帧绘制引用的位图延迟释放，
    /// 但合计超限即按 FIFO 释放（始终保留最新 2 项，保证至少跨一次淘汰周期）。
    /// </summary>
    private const long RetiredByteBudget = 32L * 1024 * 1024;

    /// <summary>已退役但可能仍被上一帧绘制引用的位图（延迟一代释放，避免绘制中 Dispose）。</summary>
    private static readonly List<Bitmap> Retired = new();

    private static int _renderRequests;
    private static int _cacheHits;
    private static long _pairRejections;
    private static long _cacheBytes;
    private static long _retiredBytes;
    private static long _cacheEvictions;
    private static long _cacheRejections;
    private static long _peakCacheBytes;

    /// <summary>活体缓存合计字节（诊断/验收：字节预算生效后应稳定在 <see cref="CacheByteLimit"/> 附近）。</summary>
    public static long CacheBytes { get { lock (Gate) return _cacheBytes; } }

    /// <summary>退役区合计字节（延迟释放窗口内的常驻量）。</summary>
    public static long RetiredBytes { get { lock (Gate) return _retiredBytes; } }

    /// <summary>活体缓存条数。</summary>
    public static int CacheCount { get { lock (Gate) return Cache.Count; } }

    /// <summary>因字节/条数预算被淘汰的帧数（累计）。</summary>
    public static long CacheEvictions => Interlocked.Read(ref _cacheEvictions);

    /// <summary>单张就超过字节预算、独占缓存的次数（累计；旧条目已全部让位）。</summary>
    public static long CacheRejections => Interlocked.Read(ref _cacheRejections);

    /// <summary>活体缓存字节峰值（累计，<see cref="ClearCache"/> 重置）。</summary>
    public static long PeakCacheBytes => Interlocked.Read(ref _peakCacheBytes);

    /// <summary>缓存账心跳周期（毫秒）。</summary>
    private const int CacheBeatIntervalMs = 5000;

    private static long _lastCacheBeatMs;

    /// <summary>
    /// 缓存账心跳（上述计数的唯一读点）：最多每 5 s 落一行，字节预算是否生效可直接从日志复算。
    /// <para>没有这一行时，<see cref="CacheBytes"/> 等只是「写给自己看」的静态属性。</para>
    /// </summary>
    private static void ReportCacheHeartbeat(ISurfaceEventLog? log)
    {
        if (log is null) return;
        // 空转心跳不发：requests=0 时缓存账全为 0，逐周期落行只会淹没有效窗口（且缺少可判读字段）。
        // 首次真实渲染之后恢复按周期上报，缓存账仍可从日志复算。
        var requests = Volatile.Read(ref _renderRequests);
        if (requests == 0) return;
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastCacheBeatMs) < CacheBeatIntervalMs) return;
        Interlocked.Exchange(ref _lastCacheBeatMs, now);
        log.Write("surface.frame.cache", new
        {
            requests,
            hits = Volatile.Read(ref _cacheHits),
            count = CacheCount,
            bytes = CacheBytes,
            retiredBytes = RetiredBytes,
            evictions = CacheEvictions,
            rejections = CacheRejections,
            peakBytes = PeakCacheBytes,
            pairRejections = PairRejections,
        });
    }

    /// <summary>一张 32bpp 位图的常驻字节（32bppPArgb、按宽×高×4）。</summary>
    private static long BytesOf(Bitmap bitmap) => (long)bitmap.Width * bitmap.Height * 4;

    /// <summary>实际向引擎端口发起的渲染次数（诊断/断言用）。</summary>
    public static int RenderRequests => Volatile.Read(ref _renderRequests);

    /// <summary>帧缓存命中次数（诊断/断言用）。</summary>
    public static int CacheHits => Volatile.Read(ref _cacheHits);

    /// <summary>
    /// 单卡路径因「回读帧不属于本卡请求」而拒绝交付的次数（宁可不给；诊断/断言用）。
    /// <para>这些帧已按它们自己的 token 落缓存，不会丢像素；只是不当成交给当前卡。</para>
    /// </summary>
    public static long PairRejections => Interlocked.Read(ref _pairRejections);

    /// <summary>开关（配置态；off 仅用于对照/排障）。</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>质量档（full/balanced/minimal）。</summary>
    public static string Quality { get; set; } = "balanced";

    /// <summary>最近一次失败原因（诊断）。</summary>
    public static string LastReason { get; private set; } = "not-requested";

    /// <summary>以材质取一帧（静态/动态全含）。</summary>
    /// <param name="domain">窗口域（缓存键隔离；**必填**，不给默认值——空域会让多窗口串帧静默生效）。</param>
    /// <param name="budget">帧预算（跨边界到引擎的模糊配方；null ⇒ 引擎按 balanced 兜底）。</param>
    public static Bitmap? TryFrame(
        SurfaceViewport viewport, ResolvedMaterial? material, SurfaceLightState? light, string quality,
        string domain, ISurfaceEnginePort port, SurfaceTextureFrame? backdrop = null,
        SurfaceGlassSpec? glass = null, ISurfaceEventLog? log = null,
        SurfaceFrameBudget? budget = null, string role = "")
    {
        var job = PrepareFrame(viewport, material, light, quality, domain, backdrop, glass, log, budget, role);
        return job is null ? null : TryFrameJob(job, port, log);
    }

    /// <summary>
    /// 构建一卡渲染作业（**不**发起端口调用）：批量入口用，与单卡 <see cref="TryFrame"/> 共用同一构建路径。
    /// </summary>
    /// <param name="domain">窗口域（缓存键隔离；**必填**，不给默认值）。</param>
    /// <param name="budget">帧预算（跨边界到引擎的模糊配方；null ⇒ 引擎按 balanced 兜底）。</param>
    public static SurfaceFrameJob? PrepareFrame(
        SurfaceViewport viewport, ResolvedMaterial? material, SurfaceLightState? light, string quality,
        string domain, SurfaceTextureFrame? backdrop = null, SurfaceGlassSpec? glass = null,
        ISurfaceEventLog? log = null, SurfaceFrameBudget? budget = null, string role = "")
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
            "material:" + material.MaterialId, light, quality, backdrop, log, domain, budget, role);
    }

    /// <summary>
    /// 把旁带体积挂到作业上（**唯一挂载点**）：token 随体积重算，调用方不得自行 <c>with</c> 改 Request
    /// （否则体积变了而缓存键没变，会复用旧体积的像素）。
    /// <para><c>null</c> ⇒ 作业原样返回 / 剥掉旧体积（旧语义逐位不变）。<b>空数组 ⇒ 合法空集</b>：
    /// 照样挂上并写出 count=0 的带，读侧据此区分「没写带」与「写了但 0 条」。</para>
    /// </summary>
    internal static SurfaceFrameJob? WithVolumes(
        SurfaceFrameJob? job, IReadOnlyList<EngineSurfaceVolume>? volumes)
    {
        if (job is null) return null;
        if (volumes is null)
        {
            return job.Request.Volumes is null
                ? job
                : job with { Request = job.Request with { Volumes = null } };
        }

        var request = job.Request with { Volumes = volumes };
        return job with { Request = request, Token = EngineSurfaceBridge.FrameTokenOf(request, request.Items) };
    }

    /// <summary>
    /// 以显式绘制项取一帧（页面场/chrome 等非材质路径；同一 token 命中缓存）。
    /// <para>所有权：缓存是返回位图的**唯一所有者**，调用方只借用（禁 Dispose，禁跨帧持有）。</para>
    /// </summary>
    public static Bitmap? TryFrameRaw(
        SurfaceViewport viewport, IReadOnlyList<SurfaceDrawItem> items, string contentToken,
        SurfaceLightState? light, string quality, ISurfaceEnginePort port, string domain,
        SurfaceTextureFrame? backdrop = null, ISurfaceEventLog? log = null, string role = "")
    {
        if (!viewport.IsValid) return null;
        var job = PrepareRaw(viewport, items, contentToken, light, quality, backdrop, log, domain, role: role);
        return job is null ? null : TryFrameJob(job, port, log);
    }

    /// <summary>
    /// 构建渲染作业（请求 + token）；无效视口 ⇒ null（不发起调用）。
    /// <para>domain = 缓存域（窗口 id）：非单卡路径也必须带上，否则多窗口会互相命中同一 token 的位图。</para>
    /// </summary>
    private static SurfaceFrameJob? PrepareRaw(
        SurfaceViewport viewport, IReadOnlyList<SurfaceDrawItem> items, string contentToken,
        SurfaceLightState? light, string quality,
        SurfaceTextureFrame? backdrop, ISurfaceEventLog? log, string domain,
        SurfaceFrameBudget? budget = null, string role = "")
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
        if (Math.Abs(lightScale - 1f) > 1e-4f)
        {
            lightData = lightData with
            {
                SpotLocalX = lightData.SpotLocalX * lightScale,
                SpotLocalY = lightData.SpotLocalY * lightScale,
                SpotRadiusDips = lightData.SpotRadiusDips * lightScale,
                PointerLocalX = lightData.PointerLocalX * lightScale,
                PointerLocalY = lightData.PointerLocalY * lightScale,
                PointerRadiusDips = lightData.PointerRadiusDips * lightScale,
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
            quality, lightData, items, frameBackdrop, budget)
        {
            // 本帧玻璃 σ（已过选层/预算钳制）的唯一来源 = 本帧的玻璃绘制项：
            // BuildItems 已把 SurfaceGlassSpec.BlurSigma 写进 Backdrop 项的 Param0，这里只读项、不再抄一份规格
            // （规格与项两份 σ 必然漂移）。没有玻璃项（无背板/未达层/纯项路径）⇒ 0，
            // 引擎不回退到任何硬编码参考值。
            GlassBlurSigmaDip = GlassSigmaOf(items),
        };

        var token = EngineSurfaceBridge.FrameTokenOf(request, items);
        return new SurfaceFrameJob(request, token, contentToken, domain, role);
    }

    /// <summary>渲染作业：缓存 → 退避 → 端口 → 位图 → 缓存落位（单卡路径的唯一实现）。</summary>
    internal static Bitmap? TryFrameJob(
        SurfaceFrameJob job, ISurfaceEnginePort port, ISurfaceEventLog? log)
    {
        ReportCacheHeartbeat(log);
        if (port is null)
        {
            LastReason = "port-missing";
            return null;
        }

        var token = job.Token;
        var contentToken = job.ContentToken;
        var cacheKey = CacheKey(job.Domain, token);
        var budgetKey = BudgetKey(job);

        // 降级冷却期内不再跨边界（一次降级换 2s 静默，避免每拍重试）。
        if (DegradeUntil.TryGetValue(budgetKey, out var until) && Environment.TickCount64 < until)
        {
            LastReason = "transient-degraded";
            return null;
        }

        // 缓存优先于退避：退避只抑制「新请求」，不得把已缓存的可用帧也一起挡掉。
        lock (Gate)
        {
            if (Cache.TryGetValue(cacheKey, out var cached))
            {
                Interlocked.Increment(ref _cacheHits);
                Touch(cacheKey);
                BudgetFor(job).Reset();
                DegradeUntil.TryRemove(budgetKey, out _);
                Inflight.Clear(cacheKey);
                return cached;
            }
        }

        // 在途闸（T4）：引擎回「未就绪」= 上一份同 token 请求仍在画。宽限期内**不占尺寸额度、不重提交**，
        // 直接交回缓存/载体回退；超过宽限才放一次跨拍重试。否则每拍重提交会让回读永远等不到「画完」。
        if (Inflight.Blocks(cacheKey))
        {
            LastReason = SurfaceFramePairing.NotReadyReason;
            return null;
        }

        // 可用性/退避不在这里判断：唯一真源是引擎自报的 usable/nextRetryMs（端口按它闸门）。

        // B1：单卡路径也按尺寸槽限流（与批量路径同额度），否则逐卡合成时同尺寸 15 张仍会一拍全提交。
        if (!TryTakeSlotBudget(job))
        {
            LastReason = "slot-paced";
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
                // 在途记账（T4）：未就绪/积压不是「失败」，是「上一份同 token 请求还没画完」。
                // 记下时刻后，宽限期内后续调用在占额度之前就被挡回（见上方在途闸），
                // 只保留宽限之后的跨拍重试。
                Inflight.Mark(cacheKey);
                // 节奏问题有额度：Retry 记账继续；Degrade 一次性降级 + 冷却；Fail 按失败处置。
                var verdict = BudgetFor(job).Observe(LastReason);
                switch (verdict)
                {
                    case TransientVerdict.Retry:
                        log?.Write("surface.frame.pending", new { reason = LastReason, content = contentToken });
                        return null;
                    case TransientVerdict.Degrade:
                        DegradeUntil[budgetKey] = Environment.TickCount64 + DegradeCooldownMs;
                        LogDegraded(log, "transient-degraded:" + LastReason, contentToken);
                        return null;
                    default:
                        // B1：与批量路径同口径——硬失败也必须进冷却，否则「每拍重做全尺寸渲染」无出口。
                        DegradeUntil[budgetKey] = Environment.TickCount64 + DegradeCooldownMs;
                        LogDegraded(log, LastReason, contentToken);
                        return null;
                }
            }

            LogDegraded(log, LastReason, contentToken);
            return null;
        }

        BudgetFor(job).Reset();
        DegradeUntil.TryRemove(budgetKey, out _);
        Inflight.Clear(cacheKey);
        var bitmap = StoreFrame(
            frame, token, contentToken, log, job.Domain, out var actualToken, out var storeReason);
        if (bitmap is null)
        {
            LastReason = string.IsNullOrEmpty(storeReason) ? "bitmap-conversion-failed" : storeReason;
            return null;
        }

        // 统一配对契约（SurfaceFramePairing）：帧已按**实际 token** 落缓存（下一次同 token 请求可直接命中），
        // 但只有与本次请求同期的帧才能交给这张卡。异步 FIFO 下这一帧可能属于上一拍/上一尺寸/别的控件的请求 ——
        // 宁可不给（not-ready + 回退载体绘制），不要给错（错帧会把别的控件像素贴到本卡并被错误复用）。
        if (!SurfaceFramePairing.Claims(token, frame))
        {
            Interlocked.Increment(ref _pairRejections);
            LastReason = SurfaceFramePairing.NotReadyReason;
            // 收到的帧属于更早的请求 ⇒ 本次请求仍在途：记在途闸，宽限期内不重提交（与未就绪同口径）。
            Inflight.Mark(cacheKey);
            log?.Write("surface.frame.pending", new
            {
                reason = SurfaceFramePairing.NotReadyReason,
                content = contentToken,
            });
            return null;
        }

        return bitmap;
    }

    /// <summary>节奏类原因（未就绪/积压）：进入瞬态预算，不再无条件 Retry。判据单源见 <see cref="SurfaceFramePairing.IsTransient"/>。</summary>
    private static bool IsTransient(string reason) => SurfaceFramePairing.IsTransient(reason);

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
        ReportCacheHeartbeat(log);
        if (port is null)
        {
            for (var i = 0; i < count; i++) reasons[i] = "port-missing";
            LastReason = "port-missing";
            return results;
        }

        var pending = new List<(int Index, SurfaceFrameJob Job)>(count);
        var requests = new List<EngineSurfaceRequest>(count);

        // B1 预扫：按尺寸槽统计本批卡数，供轮转限流使用（缓存命中不占额度）。
        var slotCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            if (jobs![i] is not { } probe) continue;
            var paceKey = SlotPaceKey(probe);
            slotCounts[paceKey] = (slotCounts.TryGetValue(paceKey, out var seen) ? seen : 0) + 1;
        }

        var slotSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var slotTaken = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var job = jobs![i];
            if (job is null) continue;

            var budgetKey = BudgetKey(job);
            if (DegradeUntil.TryGetValue(budgetKey, out var until) && Environment.TickCount64 < until)
            {
                reasons[i] = "transient-degraded";
                continue;
            }

            var cacheKey = CacheKey(job.Domain, job.Token);
            lock (Gate)
            {
                if (Cache.TryGetValue(cacheKey, out var cached))
                {
                    Interlocked.Increment(ref _cacheHits);
                    Touch(cacheKey);
                    BudgetFor(job).Reset();
                    DegradeUntil.TryRemove(budgetKey, out _);
                    Inflight.Clear(cacheKey);
                    results[i] = cached;
                    continue;
                }
            }

            // 在途闸（T4，与单卡同口径）：未就绪的 token 在宽限期内不再占额度重提交。
            if (Inflight.Blocks(cacheKey))
            {
                reasons[i] = SurfaceFramePairing.NotReadyReason;
                continue;
            }

            // B1 限流：同一尺寸槽一拍最多提交 SlotPacePerBeat 张，按游标轮转；
            // 未获额度的卡本拍不跨边界（返回 null 由调用方走回退载体），下一拍优先。
            var paceKey = SlotPaceKey(job);
            var group = slotCounts.TryGetValue(paceKey, out var groupSize) ? groupSize : 1;
            var cursor = SlotCursor.TryGetValue(paceKey, out var cursorRaw) && group > 0 ? cursorRaw % group : 0;
            var ordinal = slotSeen.TryGetValue(paceKey, out var ordinalRaw) ? ordinalRaw : 0;
            slotSeen[paceKey] = ordinal + 1;
            if (group > 0 && (ordinal - cursor + group) % group >= SlotPacePerBeat
                || !TryTakeSlotBudget(job))
            {
                reasons[i] = "slot-paced";
                continue;
            }

            slotTaken[paceKey] = (slotTaken.TryGetValue(paceKey, out var taken) ? taken : 0) + 1;
            pending.Add((i, job));
            requests.Add(job.Request);
        }

        // 游标推进：下一拍从下一组卡开始，避免固定顺序让后面的卡永远轮不到。
        foreach (var pair in slotTaken)
        {
            var groupSize = slotCounts.TryGetValue(pair.Key, out var size) ? size : 1;
            if (groupSize <= 0) continue;
            var next = (SlotCursor.TryGetValue(pair.Key, out var current) ? current : 0) + SlotPacePerBeat;
            SlotCursor[pair.Key] = next % groupSize;
        }

        if (pending.Count == 0) return results;

        Interlocked.Add(ref _renderRequests, pending.Count);
        var frames = new EngineSurfaceFrame?[pending.Count];
        var batchReasons = new string[pending.Count];
        port.TryRenderMany(requests, frames, batchReasons);

        // 与单卡同一配对契约：按 token 认领，认领不到 ⇒ frame-not-ready（绝不把别人的帧塞给当前卡）。
        var tokens = new string[pending.Count];
        for (var k = 0; k < pending.Count; k++) tokens[k] = pending[k].Job.Token;
        SurfaceFramePairing.PairBatch(tokens, frames, batchReasons, 0, pending.Count);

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
                    // 在途记账（T4，与单卡同口径）：未就绪/积压 = 上一份同 token 请求还在画。
                    Inflight.Mark(CacheKey(job.Domain, job.Token));
                    var verdict = BudgetFor(job).Observe(failure);
                    var budgetKey = BudgetKey(job);
                    switch (verdict)
                    {
                        case TransientVerdict.Retry:
                            log?.Write("surface.frame.pending", new { reason = failure, content = job.ContentToken });
                            break;
                        case TransientVerdict.Degrade:
                            DegradeUntil[budgetKey] = Environment.TickCount64 + DegradeCooldownMs;
                            reasons[index] = "transient-degraded:" + failure;
                            LogDegraded(log, reasons[index], job.ContentToken);
                            break;
                        default:
                            // B1：硬失败也进冷却。旧行为只记一条降级就返回，下一拍立刻重新提交全尺寸渲染，
                            // 「成功才入缓存 ⇒ 永不命中 ⇒ 每拍重做」这个环因此没有出口（见 02-渲染效率与调用链 §0）。
                            DegradeUntil[budgetKey] = Environment.TickCount64 + DegradeCooldownMs;
                            LogDegraded(log, failure, job.ContentToken);
                            break;
                    }

                    continue;
                }

                LogDegraded(log, failure, job.ContentToken);
                continue;
            }

            BudgetFor(job).Reset();
            DegradeUntil.TryRemove(BudgetKey(job), out _);
            Inflight.Clear(CacheKey(job.Domain, job.Token));
            results[index] = StoreFrame(
                frame, job.Token, job.ContentToken, log, job.Domain, out _, out var storeReason);
            if (results[index] is null)
            {
                // 按卡归因：原因由本次调用经 out 带回，不读静态 LastReason
                //（多卡/多窗口并发时，别的卡刚写的原因会被记到这张卡上）。
                reasons[index] = string.IsNullOrEmpty(storeReason) ? "bitmap-conversion-failed" : storeReason;
            }
        }

        return results;
    }

    /// <summary>帧 → 位图 → 缓存落位（引擎回读是异步 FIFO，缓存键用实际帧 token；键含窗口域）。</summary>
    /// <param name="actualToken">这一帧真正的内容 token（引擎回填值；未回填则沿用请求 token）。</param>
    /// <param name="failureReason">失败原因（按调用返回，避免读静态 <see cref="LastReason"/> 串卡/串窗口）。</param>
    private static Bitmap? StoreFrame(
        EngineSurfaceFrame frame, string token, string contentToken, ISurfaceEventLog? log, string domain,
        out string actualToken, out string failureReason)
    {
        failureReason = string.Empty;
        var bitmap = ToBitmap(frame, out var conversionReason);
        if (bitmap is null)
        {
            // E-11：像素不完整不得画半帧；失败可见化后回退载体绘制。
            failureReason = conversionReason;
            LastReason = conversionReason;
            actualToken = string.Empty;
            LogDegraded(log, conversionReason, contentToken);
            return null;
        }

        // 引擎回读是异步 FIFO：返回帧的 token 可能对应上一拍请求。
        // 缓存键必须用**实际帧 token**，否则旧像素会被贴上新 token 永久复用（D2）。
        actualToken = string.IsNullOrEmpty(frame.FrameToken) ? token : frame.FrameToken;
        var cacheKey = CacheKey(domain, actualToken);
        var bytes = BytesOf(bitmap);
        lock (Gate)
        {
            // 同一 token 可能已被并发帧写入：以首个命中为准，后者释放自己的副本（缓存所有权唯一）。
            if (Cache.TryGetValue(cacheKey, out var existing))
            {
                bitmap.Dispose();
                Interlocked.Increment(ref _cacheHits);
                Touch(cacheKey);
                return existing;
            }

            // 字节预算优先、条数兜底：按 LRU 从最旧开始淘汰，直到「本条装得下」。
            // 淘汰顺序 = 最近最少使用（与旧实现一致），只是触发条件从「满 24 张」提前/推迟到「满 96 MB 或 24 张」。
            var oversized = bytes > CacheByteLimit;
            if (oversized && Cache.Count > 0)
            {
                // 单张就超预算：全部让位，让它独占（否则大卡永远进不了缓存，每帧重渲，比多占内存更贵）。
                Interlocked.Increment(ref _cacheRejections);
            }

            while (CacheOrder.First is { } oldest
                   && (oversized || Cache.Count >= CacheCapacity
                       || (Cache.Count > 0 && _cacheBytes + bytes > CacheByteLimit)))
            {
                CacheOrder.RemoveFirst();
                if (!Cache.Remove(oldest.Value, out var evicted)) continue;
                var evictedBytes = BytesOf(evicted);
                _cacheBytes -= evictedBytes;
                _retiredBytes += evictedBytes;
                Retired.Add(evicted);
                Interlocked.Increment(ref _cacheEvictions);
            }

            // 退役区：延迟一代释放（避免绘制中 Dispose），但仍受字节约束。
            // 始终保留最新 2 项 ≈ 一次淘汰周期，防止「刚淘汰就被上一帧绘制引用」。
            while (Retired.Count > 2 && _retiredBytes > RetiredByteBudget)
            {
                _retiredBytes -= BytesOf(Retired[0]);
                Retired[0].Dispose();
                Retired.RemoveAt(0);
            }

            Cache[cacheKey] = bitmap;
            CacheOrder.AddLast(cacheKey);
            _cacheBytes += bytes;
            var peak = Interlocked.Read(ref _peakCacheBytes);
            if (_cacheBytes > peak) Interlocked.Exchange(ref _peakCacheBytes, _cacheBytes);
        }

        LastReason = string.Empty;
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
            _retiredBytes = 0;
            foreach (var value in Cache.Values)
            {
                Retired.Add(value);
                _retiredBytes += BytesOf(value);
            }
            Cache.Clear();
            CacheOrder.Clear();
            _cacheBytes = 0;
            Interlocked.Exchange(ref _peakCacheBytes, 0);
        }
    }

    private static SurfaceFrameLightData ToLight(SurfaceLightState? light)
    {
        // 无光 ⇒ 零光帧（强度/环境/着色全 0）：引擎照常出像素，但不伪造太阳。
        if (light is not { HasValue: true } value) return default;
        return new SurfaceFrameLightData(
            value.DirectionX, value.DirectionY, value.DirectionZ,
            value.Intensity, value.Ambient, value.Warmth, value.TintArgb,
            value.SpotLocalX, value.SpotLocalY, value.SpotRadiusDips, value.Shade,
            value.PointerLocalX, value.PointerLocalY, value.PointerRadiusDips, value.PointerWeight,
            value.EdgeTop, value.EdgeLeft, value.EdgeRight, value.EdgeBottom,
            value.IridescencePhase);
    }

    /// <summary>本材质为容纳外阴影所需的单边外扩（像素；0 ⇒ 不需要扩大目标）。</summary>
    private static int ShadowPaddingPixels(ResolvedMaterial material, float scale)
        => SurfaceFaceGeometry.ComputePadPx(material, scale);

    /// <summary>
    /// 帧级玻璃 σ（DIP）= 本帧玻璃绘制项携带的模糊半径（多玻璃项取最大；无玻璃项 ⇒ 0）。
    /// <para>唯一来源是项本身（<see cref="SurfaceDrawItem.Param0"/>）：σ 由选层结论写入项后，
    /// 请求级字段只是同一个事实的读出，不再从 <see cref="SurfaceGlassSpec"/> 另抄一份。</para>
    /// </summary>
    /// <param name="items">本帧绘制项。</param>
    private static float GlassSigmaOf(IReadOnlyList<SurfaceDrawItem> items)
    {
        var sigma = 0f;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Kind != SurfaceDrawKind.Backdrop) continue;
            if (item.Param0 > sigma) sigma = item.Param0;
        }

        return sigma;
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

            // 介质光学进像素：厚度 × 消光 → T = exp(−σ·d)，由 Flags 位 3 + 高字节 8 位定点带给着色器。
            // 这是「声明厚度真的产像素」的唯一通道（此前 medium 恒为 null ⇒ 着色器一直走 0.78 常数混合）。
            var thicknessDip = DeclaredThicknessDip(specs);
            var tau = glass.Optics.TransmittancePerDepthUnit;
            var mediumDeclared = thicknessDip > 0f && tau.HasValue;
            var transmission = mediumDeclared
                ? SurfaceGlassCompositionMath.TransmissionOf(
                    SurfaceGlassCompositionMath.SigmaPerDepthUnit(tau!.Value), thicknessDip)
                : 1f;

            // glass_ior 折算进已有的无量纲折射强度槽位（不新增 b0 字段）；1.5 = 参考值 ⇒ 比值 1.0，旧观感不变。
            var refract = glass.RefractStrength;
            if (glass.Optics.Ior is { } ior)
                refract *= SurfaceGlassCompositionMath.IorDeviationRatio(ior);

            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                radius, unchecked((uint)glass.TintArgb), 1f, 0f,
                SurfaceDrawKind.Backdrop,
                unchecked((ushort)SurfaceGlassCompositionMath.PackTransmission(
                    SurfaceDrawFlags.Decor, mediumDeclared, transmission)),
                glass.BlurSigma, refract, glass.Dispersion, glass.FresnelStrength,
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

    /// <summary>
    /// 本卡声明的板厚（DIP）：层栈里正厚度之和；全为 0/未声明 ⇒ 0（零厚薄片）。
    /// <para>厚度只有层 <c>thickness</c> 一个来源（<c>glass_thickness</c> 令牌已退役，避免第二个真值）；
    /// 与 <c>SurfaceEngineVolumes.Collect</c> 同一解析源。</para>
    /// </summary>
    private static float DeclaredThicknessDip(ResolvedLayerSpecSet specs)
    {
        var sum = 0f;
        for (var i = 0; i < specs.Specs.Count; i++)
        {
            if (specs.Specs[i].Thickness is { } thickness && thickness > 0f) sum += thickness;
        }

        return sum;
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

