#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.Frameworks.FrameLink.Beat;
using Modules.Hardware.Graphics;
using Modules.Hardware.Scheduling;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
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
    /// <summary>
    /// 帧保留的**唯一实例**（容量 + 淘汰 + 代际延迟释放）：字节预算 96 MB、条目上限 24、
    /// 退役区 32 MB、退役下限 2 项（保证至少跨一次淘汰周期，避免淘汰即释放）。
    /// </summary>
    private static readonly FrameRetention<string, Bitmap> Frames = new(
        new FrameRetentionOptions(96L * 1024 * 1024, 24, 32L * 1024 * 1024, RetiredFloor: 2),
        static bitmap => (long)bitmap.Width * bitmap.Height * 4);

    /// <summary>
    /// 交付账本的**唯一实例**：token 归属、在途宽限（500 ms）、冷却（2000 ms）、节奏软/硬限（3/8）、
    /// 尺寸槽窗口（1000 ms）与每槽每拍额度（<see cref="SubmitItemsPerSlot"/>）。
    /// </summary>
    private static readonly FrameDeliveryLedger Delivery = new(
        new FrameDeliveryOptions(
            InFlightGraceMs: 500,
            CooldownMs: 2000,
            SoftLimit: 3,
            HardLimit: 8,
            SlotWindowMs: 1000,
            SlotItemsPerBeat: SubmitItemsPerSlot,
            RecentCapacity: 64));

    /// <summary>本拍推进的车道标签（只是标签；相位体仍在调用线程同步执行）。</summary>
    private const string BeatLane = "EngineIo";

    /// <summary>
    /// B1：每拍每个「尺寸槽」允许提交的卡数 = 该槽回读 FIFO 的深度。
    /// <para><b>数值所有权（如实）</b>：本常量只是**泵内**额度的来源（<c>FrameDeliveryOptions.SlotItemsPerBeat</c>、
    /// <c>FramePhaseQuota.Count(Submit, ...)</c>、<c>Beat.SubmitCeiling</c> 都引用它）；它**不是**全仓唯一字面量。
    /// 同一数值现有三个声明点，彼此无机制保证同步：本常量、<c>FrameDeliveryOptions.SlotItemsPerBeat</c> 的默认值
    /// （<c>Modules\Foundations\Hardware\Graphics\FrameDeliveryLedger.cs</c>）、设备侧的
    /// <c>SurfaceFrameDeviceHost.SlotReadbackCapacity</c>（<c>Projects\Plug\Engine\GameEditor.Surface</c>）。</para>
    /// <para>真正的深度只有设备侧知道：待后端端口只读上报（<c>ISurfaceEnginePort.CapacityOf(w,h,dpi)</c>）落地后，
    /// 三处都改为读端口，本常量随之删除。</para>
    /// </summary>
    private const int SubmitItemsPerSlot = 2;

    /// <summary>实际落盘的降级行数（削减验收用）；与刷新渲染器共用同一发射闸。</summary>
    public static long DegradedLinesEmitted => SurfaceDegradationLog.EmittedLines;

    /// <summary>被 5s 窗口聚合掉的降级行数。</summary>
    public static long DegradedLinesFolded => SurfaceDegradationLog.FoldedLines;

    /// <summary>
    /// 仍在宽限期内、会阻塞同键重提交的在途键数（降级行的可观测字段）：
    /// 0 ⇒ 在途闸已收敛（下一拍失败是新一轮而非积压未清）；&gt;0 ⇒ 上一次「帧未就绪」仍未被成功帧清除。
    /// </summary>
    public static int ResubmitInFlight => Delivery.ActiveInFlightCount;

    /// <summary>
    /// 降级行落盘（**薄包装**）：限频/折叠/落盘体全在 <see cref="SurfaceDegradationLog.Write(ISurfaceEventLog?, string, string, int?)"/>，
    /// 本方法只补帧泵特有的在途字段（<see cref="ResubmitInFlight"/>）。
    /// <para>此处**不是**「唯一降频实现」：唯一实现在 <see cref="SurfaceDegradationLog"/>。</para>
    /// </summary>
    /// <param name="log">事件日志（可空）。</param>
    /// <param name="reason">降级原因码。</param>
    /// <param name="contentToken">内容/主体（窗口、宿主 id 等）。</param>
    internal static void LogDegraded(ISurfaceEventLog? log, string reason, string contentToken)
        => SurfaceDegradationLog.Write(log, reason, contentToken, ResubmitInFlight);

    /// <summary>
    /// 背板基底项缺失的出口码：**按缺口所在的那一态选码**，不把「未请求 / 进行中 / 不可用 / 有不放行」压成一句。
    /// <para>四态与两轴各自可分辨，读日志的人不必再从「backdrop-layer-without-glass」反推根因。</para>
    /// </summary>
    /// <param name="provision">背板裁决值。</param>
    private static string BackdropAbsenceCode(in SurfaceBackdropProvision provision) => provision.State switch
    {
        SurfaceSourceState.InProgress => SurfaceReasonCode.Of(SurfaceReason.BackdropPending),
        SurfaceSourceState.NotRequested => SurfaceReasonCode.Of(SurfaceReason.BackdropNotRequested),
        SurfaceSourceState.Unavailable => SurfaceReasonCode.Of(SurfaceReason.BackdropUnavailable),
        // 背板可用但档位未放行（需求侧缺口）：沿用既有码，语义未变。
        _ => "backdrop-layer-without-glass",
    };

    private static string SlotPaceKey(SurfaceFrameJob job)
        => CacheKey(job.Domain, job.Request.Width + "x" + job.Request.Height + "@" + job.Request.Dpi);

    private static string CacheKey(string domain, string token)
        => string.IsNullOrEmpty(domain) ? token : domain + "|" + token;

    /// <summary>节奏键：域 | 角色 | 内容。</summary>
    /// <remarks>角色必须参与：面板壳与卡片可能共用同一材质 id（如 <c>panel_surface</c> → <c>panel_card_ref</c>），
    /// 只按内容键会让壳的一次失败把卡的额度一起冷却掉。</remarks>
    private static string BudgetKey(SurfaceFrameJob job)
        => CacheKey(
            job.Domain,
            (string.IsNullOrEmpty(job.Role) ? "-" : job.Role) + "|" +
            (string.IsNullOrEmpty(job.ContentToken) ? "no-content" : job.ContentToken));

    /// <summary>测试/排障：清空交付账本的运行态（在途/冷却/连续计数/槽窗口），不触碰帧保留。</summary>
    public static void ResetTransientBudgets() => Delivery.Reset();

    /// <summary>当前受节奏跟踪的内容键数（诊断；投影自交付账本）。</summary>
    public static int TransientBudgetCount => Delivery.TrackedKeyCount;

    /// <summary>当前在途（已记未就绪、等跨拍重试）的键数（诊断；投影自交付账本）。</summary>
    public static int PendingRenderCount => Delivery.InFlightCount;

    /// <summary>
    /// 活体帧保留的字节预算（默认 96 MB；投影自 <see cref="FrameRetention{TKey,TValue}"/>，写入即改保留表）。
    /// <para>条数上限单独存在时会放大内存：24 张 1600×1000（6.1 MB/张）≈ 147 MB，
    /// 叠加退役区（再 24 张）≈ 294 MB。字节预算把「张数」换成「面积」，大卡先被淘汰、小卡可多留。</para>
    /// <para>可写：仅测试/对照用（设为 <see cref="long.MaxValue"/> 复原旧的纯条数口径）。</para>
    /// </summary>
    public static long CacheByteLimit
    {
        get => Frames.ByteBudget;
        set => Frames.ByteBudget = value;
    }

    /// <summary>跨拍累计：实际向引擎端口发起的渲染次数（单拍事实在 <see cref="FrameReport"/>，此项只做累计）。</summary>
    private static int _renderRequests;

    /// <summary>活体缓存合计字节（诊断/验收：字节预算生效后应稳定在 <see cref="CacheByteLimit"/> 附近）。</summary>
    public static long CacheBytes => Frames.Bytes;

    /// <summary>退役区合计字节（延迟释放窗口内的常驻量）。</summary>
    public static long RetiredBytes => Frames.RetiredBytes;

    /// <summary>活体缓存条数。</summary>
    public static int CacheCount => Frames.Count;

    /// <summary>因字节/条数预算被淘汰的帧数（累计）。</summary>
    public static long CacheEvictions => Frames.Evictions;

    /// <summary>单张就超过字节预算、独占缓存的次数（累计；旧条目已全部让位）。</summary>
    public static long CacheRejections => Frames.Rejections;

    /// <summary>活体缓存字节峰值（累计，<see cref="ClearCache"/> 重置）。</summary>
    public static long PeakCacheBytes => Frames.PeakBytes;

    /// <summary>
    /// 缓存账心跳（上述计数的唯一读点）：最多每 <see cref="SurfaceLogEmission.CacheBeatMs"/> 落一行，
    /// 字节预算是否生效可直接从日志复算。窗口与判定唯一实现 = 发射闸（本处不再自持时间戳字段）。
    /// <para>没有这一行时，<see cref="CacheBytes"/> 等只是「写给自己看」的静态属性。</para>
    /// </summary>
    private static void ReportCacheHeartbeat(ISurfaceEventLog? log)
    {
        if (log is null) return;
        // 空转心跳不发：requests=0 时缓存账全为 0，逐周期落行只会淹没有效窗口（且缺少可判读字段）。
        // 首次真实渲染之后恢复按周期上报，缓存账仍可从日志复算。
        var requests = Volatile.Read(ref _renderRequests);
        if (requests == 0) return;
        if (!SurfaceLogEmission.ShouldEmit(SurfaceLogEmission.CacheBeatKey, SurfaceLogEmission.CacheBeatMs)) return;
        var tally = Delivery.Tally;
        log.Write("surface.frame.cache", new
        {
            requests,
            hits = CacheHits,
            count = CacheCount,
            bytes = CacheBytes,
            retiredBytes = RetiredBytes,
            evictions = CacheEvictions,
            rejections = CacheRejections,
            peakBytes = PeakCacheBytes,
            pairRejections = PairRejections,
            delivered = tally.Delivered,
            notReady = tally.NotReady,
            rejected = tally.Rejected,
            cancelled = tally.Cancelled,
            // 心跳读**本线程**泵实例的上一拍（本拍尚未结账，读按拍账只会读到 null）。
            lastFrameMs = _beatPump?.LastReport?.TotalElapsedMs ?? 0d,
        });
    }

    /// <summary>实际向引擎端口发起的渲染次数（诊断/断言用）。</summary>
    public static int RenderRequests => Volatile.Read(ref _renderRequests);

    /// <summary>帧缓存命中次数（诊断/断言用；投影自帧保留表）。</summary>
    public static int CacheHits => unchecked((int)Frames.Hits);

    /// <summary>
    /// 因「回读帧不属于本卡请求」而拒绝交付的次数（宁可不给；诊断/断言用；投影自交付账本）。
    /// <para>这些帧已按它们自己的 token 落缓存，不会丢像素；只是不当成交给当前卡。</para>
    /// </summary>
    public static long PairRejections => Delivery.Mismatched;

    /// <summary>
    /// **本拍**最近一次泵结账的报告（相位状态/额度/超支事实的唯一读点）。
    /// <para>取自按拍交接账 <see cref="FrameBeatAccounts.Current"/>，**不是**本线程的
    /// <c>_beatPump.LastReport</c>：合成在车道线程、读取在刷新线程，线程静态会让读者恒读到 null，
    /// 把「泵跑过」写成「泵没跑」。null ⇒ 本拍真的没有结账（跳过拍/CPU 拍/未进入合成）。</para>
    /// </summary>
    public static FrameReport? LastFrameReport => FrameBeatAccounts.Current.Report;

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
            renderViewport, BuildItems(material, content, scale, light, backdrop, glass, log, "material:" + material.MaterialId),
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

    /// <summary>渲染作业：缓存 → 准入 → 端口 → 位图 → 落位（单卡与批量共用同一条九相位推进）。</summary>
    internal static Bitmap? TryFrameJob(
        SurfaceFrameJob job, ISurfaceEnginePort port, ISurfaceEventLog? log)
        => TryFrameJob(job, port, log, out _);

    /// <summary>
    /// 渲染作业，并带出本卡原因（**逐卡归因**）：多窗口/多线程并发时不得回读进程级静态 <c>LastReason</c>。
    /// </summary>
    /// <param name="job">渲染作业。</param>
    /// <param name="port">引擎端口。</param>
    /// <param name="log">事件日志。</param>
    /// <param name="reason">本卡失败原因（成功 ⇒ 空串）。</param>
    internal static Bitmap? TryFrameJob(
        SurfaceFrameJob job, ISurfaceEnginePort port, ISurfaceEventLog? log, out string reason)
    {
        var results = RunBeat(new SurfaceFrameJob?[] { job }, port, log, out var reasons);
        reason = reasons.Length > 0 ? reasons[0] ?? string.Empty : string.Empty;
        return results[0];
    }

    /// <summary>本线程唯一的帧泵：相位表只登记一次，账本每拍新建（<see cref="IFramePump.Start"/> 声明额度）。</summary>
    /// <remarks>线程亲和是**对的**：这是可复用的执行器，不是事实载体。事实走
    /// <see cref="FrameBeatAccounts"/>（按拍交接，跨线程）。</remarks>
    [ThreadStatic] private static IFramePump? _beatPump;

    /// <summary>当前正在推进的一拍（本线程内同步执行，相位体经它取数据）。</summary>
    [ThreadStatic] private static Beat? _activeBeat;

    /// <summary>端口缺失状态位（0 = 有端口，1 = 缺失）：只用于状态迁移判定。</summary>
    private static int _portMissing;

    /// <summary>
    /// 端口可用性只按**状态迁移**发证据：进入 `port-missing` 发一条、恢复发一条，中间不重复。
    /// <para>长跑不刷屏；出问题时日志能直接回答「这条链是不是从某一刻起一直没有端口」。</para>
    /// </summary>
    private static void NotePortState(bool missing, ISurfaceEventLog? log)
    {
        var previous = Interlocked.Exchange(ref _portMissing, missing ? 1 : 0);
        if ((previous == 1) == missing) return;

        log?.Write("surface.frame.port", new
        {
            state = missing ? "missing" : "resumed",
            requests = Volatile.Read(ref _renderRequests),
        });
    }

    /// <summary>
    /// 一拍（一帧）推进：单卡与批量共用同一相位表，单卡 = 只有一张候选。
    /// <para>相位事实一律进 <see cref="FrameReport"/>；跨拍只保留请求累计量。</para>
    /// </summary>
    private static Bitmap?[] RunBeat(
        IReadOnlyList<SurfaceFrameJob?> jobs, ISurfaceEnginePort port, ISurfaceEventLog? log, out string[] reasons)
    {
        var count = jobs?.Count ?? 0;
        var results = new Bitmap?[count];
        reasons = new string[count];
        if (count == 0) return results;

        if (port is null)
        {
            NotePortState(missing: true, log);
            for (var i = 0; i < count; i++) reasons[i] = "port-missing";
            LastReason = "port-missing";
            return results;
        }

        NotePortState(missing: false, log);

        var beat = new Beat(jobs!, count, port, log, results, reasons);
        var pump = BeatPump();
        _activeBeat = beat;
        try
        {
            pump.Start(new FramePumpOptions
            {
                Profile = HardwareProfile.Unspecified,
                Phases = BeatQuotas(beat.SubmitCeiling),
            });
            // 本拍结账：报告交给**这一拍**的账（按拍交接对象），不再留在本线程静态上。
            if (pump.PumpThrough(FramePhase.Present) is { } report)
                FrameBeatAccounts.Current.Publish(report);
        }
        finally
        {
            _activeBeat = null;
        }

        return results;
    }

    private static IFramePump BeatPump()
    {
        if (_beatPump is not null) return _beatPump;

        IFramePump pump = new FramePump();
        pump.SetPhase(FramePhase.Input, InputPhase);
        pump.SetPhase(FramePhase.Derive, DerivePhase);
        pump.SetPhase(FramePhase.PlanVisibility, PlanVisibilityPhase);
        pump.SetPhase(FramePhase.Encode, EncodePhase);
        pump.SetPhase(FramePhase.Submit, SubmitPhase);
        pump.SetPhase(FramePhase.Present, PresentPhase);
        return _beatPump = pump;
    }

    /// <summary>
    /// 九相位额度表（下标 = 相位，缺一即启动失败）。
    /// <para>Simulate / Materialize / Upload 不登记相位体：本泵既不模拟、也不建 GPU 资源、也不做后台上传，
    /// 这三相在报告里显式为 <see cref="FramePhaseStatus.Fused"/>（"handler:not-registered"）——
    /// 说明它们是「本链路不做」，不是「漏接线」。</para>
    /// <para>Submit 的条目额度 = 本拍尺寸槽数 × 每槽额度（上限与实际准入同源：<see cref="SubmitItemsPerSlot"/>）。</para>
    /// </summary>
    private static FramePhaseQuota[] BeatQuotas(int submitItems) => new[]
    {
        FramePhaseQuota.Measure(FramePhase.Input, BeatLane),
        FramePhaseQuota.Measure(FramePhase.Simulate, BeatLane),
        FramePhaseQuota.Measure(FramePhase.Derive, BeatLane),
        FramePhaseQuota.Measure(FramePhase.PlanVisibility, BeatLane),
        FramePhaseQuota.Measure(FramePhase.Materialize, BeatLane),
        FramePhaseQuota.Count(FramePhase.Encode, BudgetChannel.EncodeDraw, 0, BeatLane),
        FramePhaseQuota.Measure(FramePhase.Upload, BeatLane),
        FramePhaseQuota.Count(FramePhase.Submit, BudgetChannel.EncodeDraw, submitItems, BeatLane),
        FramePhaseQuota.Measure(FramePhase.Present, BeatLane),
    };

    /// <summary>Input：本拍起点（缓存账心跳 + 交付账本拍号前进）。</summary>
    private static void InputPhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;
        ReportCacheHeartbeat(beat.Log);
        Delivery.BeginBeat();
    }

    /// <summary>
    /// Derive：本拍每张卡的处置前置（缓存 → 冷却 → 在途），并把可提交的卡收进候选。
    /// <para><b>实现顺序就是缓存优先</b>：缓存命中意味着这一帧已可交付；冷却的本意只是抑制「对同一目标反复重新提交」，
    /// 不得把本来就能交付的缓存帧一并压住（否则冷却期内屏上是旧帧）。</para>
    /// </summary>
    private static void DerivePhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;
        for (var i = 0; i < beat.Count; i++)
        {
            if (beat.Jobs[i] is not { } job) continue;

            var budgetKey = BudgetKey(job);
            // 缓存优先：命中意味着这一帧已可交付；冷却的本意是抑制「对同一目标反复重新提交」，
            // 不得把本来就能交付的缓存帧一起压住（否则 2s 冷却期内屏上是旧帧）。
            var cacheKey = CacheKey(job.Domain, job.Token);
            if (Frames.TryGet(cacheKey, out var cached))
            {
                Delivery.ClearBackoff(cacheKey, budgetKey);
                beat.Results[i] = cached;
                continue;
            }

            if (Delivery.InCooldown(budgetKey))
            {
                // 冷却 ≠ 降级：本拍不提交、下一拍自然重试；用专用节奏码，禁止借用降级码。
                beat.Reasons[i] = SurfaceFrameStatusVocabulary.Cooldown;
                LastReason = SurfaceFrameStatusVocabulary.Cooldown;
                continue;
            }

            // 在途（T4）：引擎回「未就绪」= 上一份同 token 请求仍在画。宽限期内不占尺寸额度、不重提交，
            // 否则每拍重提交会让回读永远等不到「画完」。
            if (Delivery.InFlightBlocks(cacheKey))
            {
                beat.Reasons[i] = SurfaceFramePairing.NotReadyReason;
                LastReason = SurfaceFramePairing.NotReadyReason;
                continue;
            }

            beat.AddCandidate(i, job, budgetKey);
        }
    }

    /// <summary>
    /// PlanVisibility：按尺寸槽取本拍额度（<see cref="FrameDeliveryLedger.ReserveSlots"/> 是唯一写点），
    /// 未获额度的卡本拍不跨边界，下一拍按游标优先。
    /// </summary>
    private static void PlanVisibilityPhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;
        foreach (var slot in beat.Slots)
        {
            var groupSize = beat.GroupSize(slot.Key);
            var allowed = Delivery.ReserveSlots(slot.Key, groupSize, out var start);

            var ordinal = 0;
            foreach (var index in slot.Value)
            {
                var offset = ((ordinal - start) % groupSize + groupSize) % groupSize;
                if (offset < allowed)
                {
                    beat.Admit(index);
                }
                else
                {
                    beat.Reasons[index] = SurfaceFrameStatusVocabulary.SlotPaced;
                    LastReason = SurfaceFrameStatusVocabulary.SlotPaced;
                }

                ordinal++;
            }
        }
    }

    /// <summary>Encode：把获准的卡编成一次请求列表（绘制单元数记到 EncodeDraw 通道）。</summary>
    private static void EncodePhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;
        for (var k = 0; k < beat.Admitted.Count; k++)
        {
            var job = beat.Jobs[beat.Admitted[k]]!;
            beat.Requests.Add(job.Request);
        }

        // 不在 Encode 记绘制单元数：本相尚未跨边界，且可能被 Submit 截断（记 admitted 会高报）。
    }

    /// <summary>
    /// Submit：跨边界（单卡 = 单请求端口，批量 = 一次批量端口）+ 按 token 认领。
    /// <para>取消按 <see cref="OperationCanceledException"/> 识别：本拍记为未完成，不上抛、不记失败。</para>
    /// </summary>
    private static void SubmitPhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;
        if (beat.Requests.Count == 0) return;

        var allowed = budget.ItemsAllowed is { } cap ? Math.Min(cap, beat.Requests.Count) : beat.Requests.Count;
        if (allowed < beat.Requests.Count)
        {
            // 额度耗尽：余下的卡本拍不跨边界（显式原因，不静默丢）。
            for (var k = allowed; k < beat.Admitted.Count; k++)
            {
                beat.Reasons[beat.Admitted[k]] = "quota:items";
                LastReason = "quota:items";
            }

            beat.TruncateAdmitted(allowed);
        }

        if (allowed == 0) return;

        Interlocked.Add(ref _renderRequests, allowed);
        // 实际提交单位是「获批的卡数」：Encode 记的是 admitted（可能被截断），Submit 才是真正跨边界的量。
        account.Add(BudgetChannel.EncodeDraw, allowed);

        if (beat.IsSingle)
        {
            try
            {
                beat.Port.TryRender(beat.Requests[0], out var frame, out var reason);
                beat.Frames = new EngineSurfaceFrame?[] { frame };
                beat.BatchReasons = new[] { reason ?? string.Empty };
            }
            catch (OperationCanceledException)
            {
                beat.CancelledInSubmit = true;
            }

            return;
        }

        var frames = new EngineSurfaceFrame?[allowed];
        var batchReasons = new string[allowed];
        try
        {
            beat.Port.TryRenderMany(beat.Requests, frames, batchReasons);
            // 配对由**响应解析者**（批量桥）完成：泵再配一次等于同一判据执行两遍，
            // 且泵内结果被直接丢弃（若配对将来带计数/去重账，会双计）。
        }
        catch (OperationCanceledException)
        {
            beat.CancelledInSubmit = true;
        }

        beat.Frames = frames;
        beat.BatchReasons = batchReasons;
    }

    /// <summary>
    /// Present：帧 → 位图 → 保留表落位 → 交付账本判定。
    /// <para>帧先按**实际 token** 落位（下一次同 token 可直接命中），再判定能否交给当前卡：
    /// 异步 FIFO 下这一帧可能属于上一拍/上一尺寸/别的控件，宁可不给，不要给错。</para>
    /// </summary>
    private static void PresentPhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;

        if (beat.CancelledInSubmit)
        {
            for (var k = 0; k < beat.Admitted.Count; k++)
            {
                var index = beat.Admitted[k];
                var job = beat.Jobs[index]!;
                Delivery.NoteCancelled(
                    CacheKey(job.Domain, job.Token), job.Token, BeatLane, FramePhase.Submit.ToString());
                beat.Reasons[index] = SurfaceFramePairing.CancelledReason;
                LastReason = SurfaceFramePairing.CancelledReason;
            }

            return;
        }

        for (var k = 0; k < beat.Admitted.Count; k++)
        {
            var index = beat.Admitted[k];
            var job = beat.Jobs[index]!;
            var frame = beat.FrameAt(k);
            var pairReason = beat.ReasonAt(k);

            // 取消 = 未完成，不是失败：单独留账，且不触发 CPU 回退（由上层的原因判定保证）。
            // 与瞬态同理按段判定：端口/桥返回的原因可能是复合串。
            if (SurfaceFrameReasonLine.IsCanceled(pairReason))
            {
                Delivery.NoteCancelled(
                    CacheKey(job.Domain, job.Token), job.Token, BeatLane, FramePhase.Submit.ToString());
                beat.Reasons[index] = SurfaceFramePairing.CancelledReason;
                LastReason = SurfaceFramePairing.CancelledReason;
                continue;
            }

            if (frame is null || !frame.HasPixels)
            {
                var failure = frame is null
                    ? pairReason
                    : (string.IsNullOrEmpty(frame.Reason) ? "no-pixels" : frame.Reason);
                NoteCardFailure(beat, index, job, failure);
                continue;
            }

            var bitmap = StoreFrame(
                frame, job.Token, job.ContentToken, beat.Log, job.Domain, out _, out var storeReason);
            if (bitmap is null)
            {
                // 按卡归因：原因由本次调用经 out 带回，不读静态 LastReason
                //（多卡/多窗口并发时，别的卡刚写的原因会被记到这张卡上）。
                beat.Reasons[index] = string.IsNullOrEmpty(storeReason) ? "bitmap-conversion-failed" : storeReason;
                continue;
            }

            var cacheKey = CacheKey(job.Domain, job.Token);
            var budgetKey = beat.BudgetKeyOf(index);
            if (!SurfaceFramePairing.Claims(job.Token, frame))
            {
                Delivery.NoteMismatch(cacheKey, job.Token, BeatLane);
                beat.Reasons[index] = SurfaceFramePairing.NotReadyReason;
                LastReason = SurfaceFramePairing.NotReadyReason;
                beat.Log?.Write("surface.frame.pending", new
                {
                    reason = SurfaceFramePairing.NotReadyReason,
                    content = job.ContentToken,
                });
                continue;
            }

            // 引擎未回填帧 token ⇒ 兼容语义放行；该路径必须可数（否则错帧缺口在诊断里不可见）。
            if (string.IsNullOrEmpty(frame.FrameToken)) Delivery.NoteEmptyTokenClaim();
            Delivery.NoteDelivered(cacheKey, budgetKey, job.Token, BeatLane);
            beat.Results[index] = bitmap;
        }
    }

    /// <summary>节奏类原因（未就绪/积压/取消）：进交付账本，不再无条件 Retry。判据单源见 <see cref="SurfaceFrameReasonLine.IsTransient"/>。</summary>
    private static bool IsTransient(string reason) => SurfaceFrameReasonLine.IsTransient(reason);

    /// <summary>按卡归因失败：节奏类进交付账本（软/硬限决定措辞与冷却），其余记一条降级（不进冷却，与旧路径一致）。</summary>
    private static void NoteCardFailure(Beat beat, int index, SurfaceFrameJob job, string failure)
    {
        failure = string.IsNullOrEmpty(failure) ? "engine-frame-missing" : failure;
        beat.Reasons[index] = failure;
        LastReason = failure;

        var cacheKey = CacheKey(job.Domain, job.Token);
        var budgetKey = beat.BudgetKeyOf(index);

        // 首拍 Warming：本拍已提交、首帧未完成。只记「未完成」，不登记在途——它不代表
        // 「同 token 仍在渲染」，下一拍要允许立刻提交，否则首帧被 500ms 在途宽限拖住。
        // 判据按**段**：桥产出的是 `frame-not-ready|frame-warming` 这类复合码，整串等值会把 warming 吞成拒绝（E1）。
        if (SurfaceFrameReasonLine.Matches(failure, SurfaceFramePairing.WarmingReason)
            || SurfaceFrameReasonLine.Matches(failure, SurfaceFramePairing.WarmingStalledReason))
        {
            Delivery.NotePending(job.Token, BeatLane, failure);
            beat.Log?.Write("surface.frame.pending", new { reason = failure, content = job.ContentToken });
            return;
        }

        if (IsTransient(failure))
        {
            var escalation = Delivery.NoteNotReady(cacheKey, budgetKey, job.Token, BeatLane, failure);
            switch (escalation)
            {
                case FrameDeliveryEscalation.Retry:
                    beat.Log?.Write("surface.frame.pending", new { reason = failure, content = job.ContentToken });
                    return;
                case FrameDeliveryEscalation.Degrade:
                    // 「软限升级」是降级事实，与「瞬态」是两回事：前缀取自词表，不再复用瞬态码字面量。
                    beat.Reasons[index] = SurfaceFrameStatusVocabulary.DegradeEscalation + ":" + failure;
                    LogDegraded(beat.Log, beat.Reasons[index], job.ContentToken);
                    return;
                default:
                    LogDegraded(beat.Log, failure, job.ContentToken);
                    return;
            }
        }

        Delivery.NoteRejected(job.Token, BeatLane, failure);
        LogDegraded(beat.Log, failure, job.ContentToken);
    }

    /// <summary>本拍的一帧状态（单卡与批量同构；只活在一次 <see cref="RunBeat"/> 内）。</summary>
    private sealed class Beat
    {
        private readonly Dictionary<string, int> _groups = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<int>> _slots = new(StringComparer.Ordinal);
        private readonly List<string> _budgetKeys = new();

        public Beat(
            IReadOnlyList<SurfaceFrameJob?> jobs, int count, ISurfaceEnginePort port,
            ISurfaceEventLog? log, Bitmap?[] results, string[] reasons)
        {
            Jobs = jobs;
            Count = count;
            Port = port;
            Log = log;
            Results = results;
            Reasons = reasons;
            _budgetKeys.Capacity = count;

            // B1 预扫：按尺寸槽统计本拍卡数（缓存命中也计入组大小，与旧实现一致），供轮转取起点使用；
            // 缓存命中不占额度。逐卡节奏键一并预算，避免相位体里重复拼串。
            var slotCount = 0;
            for (var i = 0; i < count; i++)
            {
                if (jobs[i] is not { } job)
                {
                    _budgetKeys.Add(string.Empty);
                    continue;
                }

                _budgetKeys.Add(BudgetKey(job));
                var slotKey = SlotPaceKey(job);
                _groups[slotKey] = (_groups.TryGetValue(slotKey, out var seen) ? seen : 0) + 1;
                if (_groups[slotKey] == 1) slotCount++;
            }

            SubmitCeiling = Math.Max(1, SubmitItemsPerSlot * Math.Max(1, slotCount));
        }

        public IReadOnlyList<SurfaceFrameJob?> Jobs { get; }

        public int Count { get; }

        public ISurfaceEnginePort Port { get; }

        public ISurfaceEventLog? Log { get; }

        public Bitmap?[] Results { get; }

        public string[] Reasons { get; }

        /// <summary>本拍提交条目额度的上限（= 尺寸槽数 × 每槽额度）。</summary>
        public int SubmitCeiling { get; }

        public bool IsSingle => Count == 1;

        public IReadOnlyDictionary<string, List<int>> Slots => _slots;

        public List<int> Admitted { get; } = new();

        public List<EngineSurfaceRequest> Requests { get; } = new();

        public EngineSurfaceFrame?[] Frames { get; set; } = Array.Empty<EngineSurfaceFrame?>();

        public string[] BatchReasons { get; set; } = Array.Empty<string>();

        public bool CancelledInSubmit { get; set; }

        /// <summary>本拍第 <paramref name="index"/> 张的帧（Submit 未执行时为空 ⇒ 按缺帧归因，不越界）。</summary>
        public EngineSurfaceFrame? FrameAt(int index) => index < Frames.Length ? Frames[index] : null;

        /// <summary>本拍第 <paramref name="index"/> 张的端口原因码。</summary>
        public string ReasonAt(int index) => index < BatchReasons.Length ? BatchReasons[index] : string.Empty;

        public int GroupSize(string slotKey) => _groups.TryGetValue(slotKey, out var size) ? Math.Max(1, size) : 1;

        public string BudgetKeyOf(int index) => _budgetKeys[index];

        public void AddCandidate(int index, SurfaceFrameJob job, string budgetKey)
        {
            var slotKey = SlotPaceKey(job);
            if (!_slots.TryGetValue(slotKey, out var list))
            {
                list = new List<int>();
                _slots[slotKey] = list;
            }

            list.Add(index);
            _budgetKeys[index] = budgetKey;
        }

        public void Admit(int index) => Admitted.Add(index);

        public void TruncateAdmitted(int allowed)
        {
            if (Admitted.Count <= allowed) return;
            Admitted.RemoveRange(allowed, Admitted.Count - allowed);
            Requests.RemoveRange(allowed, Requests.Count - allowed);
        }
    }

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
        => RunBeat(jobs, port, log, out reasons);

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

        // 容量、淘汰顺序与退役延迟释放全部交给保留表（唯一写者）：
        // 同键已存在 ⇒ 以首份为准并释放本副本；单张超预算 ⇒ 其余让位让它独占。
        var resident = Frames.Add(CacheKey(domain, actualToken), bitmap);
        LastReason = string.Empty;
        return resident;
    }

    /// <summary>清空帧缓存（换肤/测试）。延迟一代释放：本代转入退役区，下次清空时才 Dispose。</summary>
    public static void ClearCache() => Frames.Clear();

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
        SurfaceTextureFrame? backdrop = null, SurfaceGlassSpec? glass = null,
        ISurfaceEventLog? log = null, string subject = "")
    {
        // 引擎也不「默认全能」：四项光学按兑现表的 engine 行取真值（全兑现 ⇒ 原实例返回，零分配、零像素变化）。
        glass = glass?.ForDelivery(SurfaceGlassCompute.Engine);
        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers);
        var ordered = SurfacePaintPlan.Order(specs.Specs, includeStatic: true, includeDynamic: true);
        var items = new List<SurfaceDrawItem>(ordered.Count + 1);
        var hasBackdropItem = false;

        // 背板判据拆两轴（不再压成 `Available && EmitsBackdrop` 一个 bool）：
        // 需求不成立（档位未放行/载体不声明）与供给不成立（不可用/进行中）必须可分辨，各自落不同的出口码。
        // 需求轴判据**唯一实现** = SurfaceBackdropDemandRules.Of（与合成器同一个函数，本处不再自写条件集）。
        var backdropDemand = SurfaceBackdropDemandRules.Of(glass, SurfaceBackendKind.Engine);
        var backdropProvision = SurfaceBackdropProvision.Evaluate(backdrop, backdropDemand);

        // 真玻璃基底：只有真实背景源 + 规格允许出玻璃时才生成（无源不生成，禁以 Fill 冒充）。
        // 「算不算玻璃」不再在本处二次判定：读选层规格的唯一放行结论（档位 ∧ 载体兑现，同源于契约判据）。
        if (backdropProvision.Admits && glass is { } glassSpec)
        {
            var radius = Math.Max(0f, specs.MaterialRadius) * scale;

            // 介质光学进像素：厚度 × 消光 → T = exp(−σ·d)，由 Flags 位 3 + 高字节 8 位定点带给着色器。
            // 这是「声明厚度真的产像素」的唯一通道（此前 medium 恒为 null ⇒ 着色器一直走 0.78 常数混合）。
            var thicknessDip = DeclaredThicknessDip(specs);
            var tau = glassSpec.Optics.TransmittancePerDepthUnit;
            var mediumDeclared = thicknessDip > 0f && tau.HasValue;
            var transmission = mediumDeclared
                ? SurfaceGlassCompositionMath.TransmissionOf(
                    SurfaceGlassCompositionMath.SigmaPerDepthUnit(tau!.Value), thicknessDip)
                : 1f;

            // glass_ior 折算进已有的无量纲折射强度槽位（不新增 b0 字段）；1.5 = 参考值 ⇒ 比值 1.0，旧观感不变。
            var refract = glassSpec.RefractStrength;
            if (glassSpec.Optics.Ior is { } ior)
                refract *= SurfaceGlassCompositionMath.IorDeviationRatio(ior);
            // 厚度 → 折射位移（E3）：d=18 时因子 1.0（旧观感不变），薄/厚介质才产生可测差异。
            refract *= SurfaceGlassCompositionMath.DepthRefractionScale(thicknessDip);

            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                radius, unchecked((uint)glassSpec.TintArgb), 1f, 0f,
                SurfaceDrawKind.Backdrop,
                unchecked((ushort)SurfaceGlassCompositionMath.PackTransmission(
                    SurfaceDrawFlags.Decor, mediumDeclared, transmission)),
                glassSpec.BlurSigma, refract, glassSpec.Dispersion, glassSpec.FresnelStrength,
                textureId: 1));
            hasBackdropItem = true;
        }

        foreach (var spec in ordered)
        {
            // 材质自身的 backdrop 层由上面唯一一条基底项替代（避免双画/双采样）。
            // 没有基底项时**不得**降级成一条采样型 Backdrop 项：它的 Param0..3 是角度/宽度/模糊/强度，
            // 与基底项的「模糊/折射/色散/菲涅耳」参数语义不同，会让着色器画出「错误的玻璃」。
            if (spec.Kind == LayerPrimitive.Backdrop)
            {
                if (!hasBackdropItem)
                {
                    LogDegraded(
                        log, BackdropAbsenceCode(backdropProvision),
                        subject + "|" + spec.Primitive + "|" + backdropProvision.Describe());
                }

                continue;
            }
            // engine 列的临时补表（appearance.ushar 无 engine 载体记录）：不支持 ⇒ 不落笔 + 留痕。
            var placement = SurfaceEnginePrimitiveMap.Resolve(spec.Kind);
            if (placement.DrawKind is not { } kind)
            {
                LogDegraded(log, SurfaceReasonCode.Of(SurfaceReason.PlanUnsupported), subject + "|" + spec.Primitive);
                continue;
            }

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

