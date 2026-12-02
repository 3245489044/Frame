#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.Frameworks.FrameLink.Beat;
using Modules.Frameworks.FrameLink.Pump;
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
    EngineSurfaceRequest Request, string Token, string ContentToken, string Domain = "", string Role = "")
    : IFrameBeatJob<EngineSurfaceRequest>
{
    /// <inheritdoc />
    public int PixelWidth => Request.Width;

    /// <inheritdoc />
    public int PixelHeight => Request.Height;

    /// <inheritdoc />
    public int Dpi => Request.Dpi;

    /// <summary>
    /// 提交优先级：需要背板像素的玻璃槽取 1，其余 0。
    /// <para>只参与同尺寸槽内的本拍准入排序；不参与缓存键或帧身份。</para>
    /// </summary>
    public int Priority { get; init; }

    /// <inheritdoc />
    public string SubjectKey => Request.Subject;
}

/// <summary>
/// 引擎帧泵（**领域门面**）：材质声明 → 绘制项 → Engine 帧 → 位图。
/// <para>缓存/准入/提交/呈现/配对/落位的九相位编排已下沉到
/// <see cref="FrameBeatPump{TJob,TRequest,TFrame,TResident}"/>；本类只保留领域装配：
/// 作业构建（材质→绘制项/光/玻璃 σ）、位图解码、词表映射与日志出口。</para>
/// <para>端口 <see cref="ISurfaceEnginePort"/> 由载体注入（避免框架依赖 Share.Registry/TConfig）。
/// 失败返回 null + 原因码（禁静默空位图）。</para>
/// </summary>
public static class SurfaceEngineFramePump
{
    /// <summary>
    /// 端口未上报容量时的回退值（**不是**唯一真源）。
    /// <para>容量唯一真源 = 设备侧回读 FIFO 深度；本类经 <see cref="ISurfaceEnginePort.ReadbackCapacityOf"/>
    /// 读取后传给泵，泵再传给交付账本。此前本常量、账本默认值与设备侧常量三处各自声明，已收敛为端口一处。</para>
    /// </summary>
    private const int FallbackSlotItems = 2;

    /// <summary>端口容量来源（装配期由 <see cref="EngineSurfaceBackend"/> 挂上；未挂 ⇒ 回退值）。</summary>
    private static Func<int, int, int, int>? _portCapacity;

    /// <summary>挂接端口容量读取（幂等；端口是进程内实现）。</summary>
    internal static void AttachPortCapacity(ISurfaceEnginePort port)
        => _portCapacity = port.ReadbackCapacityOf;

    private static int SlotCapacityOf(int width, int height, int dpi)
    {
        var provider = _portCapacity;
        if (provider is null) return FallbackSlotItems;
        var capacity = provider(width, height, dpi);
        return capacity > 0 ? capacity : FallbackSlotItems;
    }

    private const string BeatLane = "EngineIo";

    /// <summary>影子对拍差异的受控键（S2-a：期望恒 0；出现即说明新账接管前语义不一致）。</summary>
    private const string LedgerDivergenceKey = "frame.ledger.divergence";

    /// <summary>差异行的窗口限频（差异是缺陷证据，不按拍刷屏）。</summary>
    private const int LedgerDivergenceWindowMs = 2000;

    /// <summary>通用帧泵实例（进程内唯一：缓存与交付账本随它）。</summary>
    private static readonly FrameBeatPump<SurfaceFrameJob, EngineSurfaceRequest, EngineSurfaceFrame, Bitmap> Pump =
        new(
            new FrameBeatPumpOptions(
                new FrameRetentionOptions(96L * 1024 * 1024, 24, 32L * 1024 * 1024, RetiredFloor: 2),
                new FrameDeliveryOptions(
                    InFlightGraceMs: 500,
                    CooldownMs: 2000,
                    SoftLimit: 3,
                    HardLimit: 8,
                    SlotWindowMs: 1000,
                    SlotItemsPerBeat: FallbackSlotItems,
                    RecentCapacity: 64),
                FallbackSlotItems,
                BeatLane,
                SlotCapacityOf: SlotCapacityOf),
            FrameDecoder.Instance,
            static frame => frame.FrameToken,
            FramePolicy.Instance,
            FrameObserver.Instance,
            static bitmap => (long)bitmap.Width * bitmap.Height * 4)
        {
            // 帧的 owner 与请求的 owner 同源：两者相等即「这张卡自己上一拍的提交」，
            // 不再要求内容 token 与当前拍逐字符同期（内容每拍变化时那会把所有帧判成不是我的）。
            FrameSubjectOf = static frame => frame.Subject,
        };

    /// <summary>实际落盘的降级行数（削减验收用）；与刷新渲染器共用同一发射闸。</summary>
    public static long DegradedLinesEmitted => SurfaceDegradationLog.EmittedLines;

    /// <summary>被 5s 窗口聚合掉的降级行数。</summary>
    public static long DegradedLinesFolded => SurfaceDegradationLog.FoldedLines;

    /// <summary>
    /// 仍在宽限期内、会阻塞同键重提交的在途键数（降级行的可观测字段）：
    /// 0 ⇒ 在途闸已收敛（下一拍失败是新一轮而非积压未清）；&gt;0 ⇒ 上一次「帧未就绪」仍未被成功帧清除。
    /// </summary>
    public static int ResubmitInFlight => Pump.ResubmitInFlight;

    /// <summary>
    /// 降级行落盘（**薄包装**）：限频/折叠/落盘体全在 <see cref="SurfaceDegradationLog.Write(ISurfaceEventLog?, string, string, int?)"/>，
    /// 本方法只补帧泵特有的在途字段（<see cref="ResubmitInFlight"/>）。
    /// </summary>
    internal static void LogDegraded(ISurfaceEventLog? log, string reason, string contentToken)
        => SurfaceDegradationLog.Write(log, reason, contentToken, ResubmitInFlight);

    private static string BackdropAbsenceCode(in SurfaceBackdropProvision provision) => provision.State switch
    {
        SurfaceSourceState.InProgress => SurfaceReasonCode.Of(SurfaceReason.BackdropPending),
        SurfaceSourceState.NotRequested => SurfaceReasonCode.Of(SurfaceReason.BackdropNotRequested),
        SurfaceSourceState.Unavailable => SurfaceReasonCode.Of(SurfaceReason.BackdropUnavailable),
        // 背板可用但档位未放行（需求侧缺口）：沿用既有码，语义未变。
        _ => "backdrop-layer-without-glass",
    };

    /// <summary>测试/排障：清空交付账本的运行态（在途/冷却/连续计数/槽窗口），不触碰帧保留。</summary>
    public static void ResetTransientBudgets() => Pump.ResetTransientBudgets();

    /// <summary>合成器每帧入口调用一次：尺寸槽额度按 compose 帧重置，让同尺寸多卡轮转提交/读取。</summary>
    public static void BeginComposeFrame() => Pump.BeginFrame();

    /// <summary>当前受节奏跟踪的内容键数（诊断；投影自交付账本）。</summary>
    public static int TransientBudgetCount => Pump.TransientBudgetCount;

    /// <summary>当前在途（已记未就绪、等跨拍重试）的键数（诊断；投影自交付账本）。</summary>
    public static int PendingRenderCount => Pump.PendingRenderCount;

    /// <summary>单账影子的 subject 行数（诊断；投影自 <c>FrameSubjectLedger</c>）。</summary>
    public static int SubjectLedgerCount => Pump.SubjectLedgerCount;

    /// <summary>
    /// 活体帧保留的字节预算（默认 96 MB；投影自 <see cref="FrameRetention{TKey,TValue}"/>，写入即改保留表）。
    /// <para>可写：仅测试/对照用（设为 <see cref="long.MaxValue"/> 复原旧的纯条数口径）。</para>
    /// </summary>
    public static long CacheByteLimit
    {
        get => Pump.CacheByteLimit;
        set => Pump.CacheByteLimit = value;
    }

    /// <summary>活体缓存合计字节（诊断/验收：字节预算生效后应稳定在 <see cref="CacheByteLimit"/> 附近）。</summary>
    public static long CacheBytes => Pump.CacheBytes;

    /// <summary>退役区合计字节（延迟释放窗口内的常驻量）。</summary>
    public static long RetiredBytes => Pump.RetiredBytes;

    /// <summary>活体缓存条数。</summary>
    public static int CacheCount => Pump.CacheCount;

    /// <summary>因字节/条数预算被淘汰的帧数（累计）。</summary>
    public static long CacheEvictions => Pump.CacheEvictions;

    /// <summary>单张就超过字节预算、独占缓存的次数（累计；旧条目已全部让位）。</summary>
    public static long CacheRejections => Pump.CacheRejections;

    /// <summary>活体缓存字节峰值（累计，<see cref="ClearCache"/> 重置）。</summary>
    public static long PeakCacheBytes => Pump.PeakCacheBytes;

    /// <summary>实际向引擎端口发起的渲染次数（诊断/断言用）。</summary>
    public static int RenderRequests => Pump.RenderRequests;

    /// <summary>帧缓存命中次数（诊断/断言用；投影自帧保留表）。</summary>
    public static int CacheHits => Pump.CacheHits;

    /// <summary>累计帧泵拍数（每次批量/单卡推进记 1；周期账用）。</summary>
    public static long BeatCalls => Pump.BeatCalls;

    /// <summary>累计卡-拍数（每拍每张作业记 1；与 <see cref="CacheHits"/> 相除即缓存命中拍率）。</summary>
    public static long CardBeats => Pump.CardBeats;

    /// <summary>累计真正跨引擎边界的端口调用次数（单卡一次 / 批量一次；含失败调用）。</summary>
    public static long PortCalls => Pump.PortCalls;

    /// <summary>
    /// 因「回读帧不属于本卡请求」而拒绝交付的次数（宁可不给；诊断/断言用；投影自交付账本）。
    /// <para>这些帧已按它们自己的 token 落缓存，不会丢像素；只是不当成交给当前卡。</para>
    /// </summary>
    public static long PairRejections => Pump.PairRejections;

    /// <summary>
    /// **本拍**最近一次泵结账的报告（相位状态/额度/超支事实的唯一读点）。
    /// <para>取自按拍交接账 <see cref="FrameBeatAccounts.Current"/>，**不是**本线程的
    /// <c>LastReport</c>：合成在车道线程、读取在刷新线程，线程静态会让读者恒读到 null。</para>
    /// </summary>
    public static FrameReport? LastFrameReport => FrameBeatAccounts.Current.Report;

    /// <summary>开关（配置态；off 仅用于对照/排障）。</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>质量档（full/balanced/minimal）。</summary>
    public static string Quality { get; set; } = "balanced";

    /// <summary>最近一次失败原因（诊断）。</summary>
    public static string LastReason => Pump.LastReason;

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
        // DPI 归一口径唯一 = UiScale（≤0 ⇒ 96）。
        var ui = UiScale.FromDpi(viewport.Dpi);
        var dpi = ui.Dpi;

        // L-5：帧光签名必须与进程内唯一光帧一致；不一致 ⇒ 显式记账（以 registry 为准，不静默）。
        var registryFrame = SurfaceLightRegistry.Current;
        if (light is SurfaceLightState lightState && lightState.HasValue && registryFrame is not null
            && lightState.LightSignature != registryFrame.Signature
            && lightState.LightSignature != registryFrame.StableSignature)
        {
            Pump.NoteDiagnostic("light-frame-mismatch");
            log?.Write("surface.light.mismatch", new
            {
                request = lightState.LightSignature,
                registry = registryFrame.Signature,
                stable = registryFrame.StableSignature,
                content = contentToken,
            });
        }

        var lightData = ToLight(light);
        // 引擎着色器按**像素**比较 Spot：DIP → px 只在这里转换一次（卡片/页场同源；比例来自 UiScale）。
        var lightScale = ui.Scale;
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

        // 背景原点换成**卡片相对裁片的像素原点**：着色器只需 (origin + local) / 纹理尺寸 即可对齐屏幕位置。
        // 背景帧是跨卡共享的，必须 with 派生副本，禁就地改共享实例。
        // 组合顺序（card − crop 再 × dpi/96）只经 CardOriginInBackdropPixels（唯一入口），不再手写两次；
        // 下游宿主直接消费像素值，不得再次按 dpi 换算。
        var frameBackdrop = backdrop is { Available: true } rawBackdrop
            ? rawBackdrop with
            {
                OriginX = SurfaceGlassCompositionMath.CardOriginInBackdropPixels(
                    rawBackdrop.OriginX, viewport.OriginXDip, rawBackdrop.Dpi),
                OriginY = SurfaceGlassCompositionMath.CardOriginInBackdropPixels(
                    rawBackdrop.OriginY, viewport.OriginYDip, rawBackdrop.Dpi),
            }
            : backdrop;

        var request = new EngineSurfaceRequest(
            viewport.Width, viewport.Height, dpi,
            (light?.CacheToken ?? "no-light") + "|" + contentToken,
            quality, lightData, items, frameBackdrop, budget)
        {
            // 本帧玻璃 σ（已过选层/预算钳制）的唯一来源 = 本帧的玻璃绘制项。
            GlassBlurSigmaDip = GlassSigmaOf(items),
            // 量测旁带：缓存域即窗口 id（不进 token/协议，只给阶段账做窗口归属）。
            WindowId = domain,
        };

        var token = EngineSurfaceBridge.FrameTokenOf(request, items);
        return new SurfaceFrameJob(request, token, contentToken, domain, role);
    }

    /// <summary>渲染作业：缓存 → 准入 → 端口 → 位图 → 落位（单卡与批量共用同一条九相位推进）。</summary>
    internal static Bitmap? TryFrameJob(
        SurfaceFrameJob job, ISurfaceEnginePort port, ISurfaceEventLog? log)
        => Pump.RunOneDetailed(job, port is null ? null : new PortAdapter(port), log, out _, out _);

    /// <summary>
    /// 渲染作业，并带出本卡原因（**逐卡归因**）：多窗口/多线程并发时不得回读进程级静态原因。
    /// </summary>
    internal static Bitmap? TryFrameJob(
        SurfaceFrameJob job, ISurfaceEnginePort port, ISurfaceEventLog? log, out string reason)
        => Pump.RunOneDetailed(job, port is null ? null : new PortAdapter(port), log, out reason, out _);

    /// <summary>
    /// 渲染作业，并带回**像素来源回执**（帧自带 token）：调用方据此判定交付的像素是否本拍产物。
    /// </summary>
    internal static Bitmap? TryFrameJob(
        SurfaceFrameJob job, ISurfaceEnginePort port, ISurfaceEventLog? log, out string reason,
        out FrameDeliveryReceipt receipt)
        => Pump.RunOneDetailed(job, port is null ? null : new PortAdapter(port), log, out reason, out receipt);

    /// <summary>
    /// 批量取帧：缓存命中照旧即时返回；未命中合并成**一次**端口批量调用（失败按卡归因）。
    /// <para>调用方必须在「卡间无像素依赖」时使用（分层累加器生效时卡 N 的裁片依赖卡 N−1 的面 ⇒ 只能逐卡）。</para>
    /// </summary>
    /// <param name="jobs">与输出同序的作业（null = 本卡不参渲，例如材质缺失）。</param>
    public static Bitmap?[] TryFrameMany(
        IReadOnlyList<SurfaceFrameJob?> jobs, ISurfaceEnginePort port, ISurfaceEventLog? log,
        out string[] reasons)
        => Pump.Run(jobs, port is null ? null : new PortAdapter(port), log, out reasons);

    /// <summary>
    /// 批量取帧并带回**逐卡回执**（与 <paramref name="jobs"/> 同序）：与 <see cref="TryFrameMany"/> 同一次端口调用。
    /// </summary>
    internal static Bitmap?[] TryFrameManyDetailed(
        IReadOnlyList<SurfaceFrameJob?> jobs, ISurfaceEnginePort port, ISurfaceEventLog? log,
        out string[] reasons, out FrameDeliveryReceipt[] receipts)
    {
        var detailed = Pump.RunDetailed(
            jobs, port is null ? null : new PortAdapter(port), log, out reasons);
        var results = new Bitmap?[detailed.Length];
        receipts = new FrameDeliveryReceipt[detailed.Length];
        for (var i = 0; i < detailed.Length; i++)
        {
            results[i] = detailed[i].Pixels;
            receipts[i] = detailed[i].Receipt;
        }

        return results;
    }

    /// <summary>清空帧缓存（换肤/测试）。延迟一代释放：本代转入退役区，下次清空时才 Dispose。</summary>
    public static void ClearCache() => Pump.ClearCache();

    /// <summary>
    /// 读一张卡最近一次交付结论（只读投影；不存在 ⇒ false）。
    /// <para>用于把「回读被拒（Mismatched）」与「回读未就绪（NotReady）」分开归因，
    /// 不改变既有原因码契约（<c>frame-not-ready</c> 仍是原因串）。</para>
    /// </summary>
    public static bool TryCardVerdict(string domain, string token, out FrameSubjectVerdict verdict)
    {
        if (Pump.TrySubjectState(domain, token, out var state))
        {
            verdict = state.LastVerdict;
            return true;
        }

        verdict = FrameSubjectVerdict.Unknown;
        return false;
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
    /// </summary>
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
        var backdropDemand = SurfaceBackdropDemandRules.Of(glass, SurfaceBackendKind.Engine);
        var backdropProvision = SurfaceBackdropProvision.Evaluate(backdrop, backdropDemand);

        // 真玻璃基底：只有真实背景源 + 规格允许出玻璃时才生成（无源不生成，禁以 Fill 冒充）。
        if (backdropProvision.Admits && glass is { } glassSpec)
        {
            var radius = Math.Max(0f, specs.MaterialRadius) * scale;

            // 介质光学进像素：厚度 × 逐通道消光 → T_λ = exp(−σ_λ·d)。
            // 守恒契约（OpticalResolve）：吸收是**乘性衰减**，tint 不再作为加法染色。
            var thicknessDip = DeclaredThicknessDip(specs);
            var tau = glassSpec.Optics.TransmittancePerDepthUnit;
            var mediumDeclared = thicknessDip > 0f && tau.HasValue;
            var chromatic = mediumDeclared
                ? ChromaticTransmission(
                    SurfaceGlassCompositionMath.SigmaPerDepthUnit(tau!.Value),
                    thicknessDip,
                    glassSpec.Optics.AbsorbColorArgb)
                : (R: 1f, G: 1f, B: 1f);

            // glass_ior 折算进已有的无量纲折射强度槽位（不新增 b0 字段）；1.5 = 参考值 ⇒ 比值 1.0，旧观感不变。
            var refract = glassSpec.RefractStrength;
            if (glassSpec.Optics.Ior is { } ior)
                refract *= SurfaceGlassCompositionMath.IorDeviationRatio(ior);
            // 厚度 → 折射位移（E3）：d=18 时因子 1.0（旧观感不变），薄/厚介质才产生可测差异。
            refract *= SurfaceGlassCompositionMath.DepthRefractionScale(thicknessDip);

            // 介质已声明时 Argb 的三个字节承载逐通道 T（着色器 Kind==8 按同一布局解码）；
            // 未声明介质时 Argb 仍是卡片基色。
            var glassArgb = mediumDeclared
                ? PackChromaticTransmission(chromatic.R, chromatic.G, chromatic.B)
                : unchecked((uint)glassSpec.TintArgb);

            items.Add(new SurfaceDrawItem(
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                radius, glassArgb, 1f, 0f,
                SurfaceDrawKind.Backdrop,
                unchecked((ushort)SurfaceGlassCompositionMath.PackTransmission(
                    SurfaceDrawFlags.Decor, mediumDeclared, chromatic.R)),
                glassSpec.BlurSigma, refract, glassSpec.Dispersion, glassSpec.FresnelStrength,
                textureId: 1));
            hasBackdropItem = true;
        }

        foreach (var spec in ordered)
        {
            // 材质自身的 backdrop 层由上面唯一一条基底项替代（避免双画/双采样）。
            if (spec.Kind == LayerPrimitive.Backdrop)
            {
                // 需求侧不需要背板时，缺基底不是降级（避免 demand=not-required 常态化刷降级面）。
                if (!hasBackdropItem && backdropProvision.Needed)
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
    /// 逐通道透射率（与 <c>OpticalSpectrum.SigmaPerChannel</c> 同一条模型）：
    /// <c>σ_λ = σ / w_λ</c>，<c>w_λ = 吸收色 sRGB 通道 / 255</c>（白 = 1 ⇒ 三通道同值）。
    /// <para>未声明吸收色（null）⇒ 无色散消光，三通道都等于标量 T。</para>
    /// </summary>
    private static (float R, float G, float B) ChromaticTransmission(
        float sigmaPerDip, float thicknessDip, int? absorbArgb)
    {
        if (!(sigmaPerDip > 0f) || !(thicknessDip > 0f)) return (1f, 1f, 1f);

        if (absorbArgb is not { } argb)
        {
            var neutral = SurfaceGlassCompositionMath.TransmissionOf(sigmaPerDip, thicknessDip);
            return (neutral, neutral, neutral);
        }

        return (
            ChannelTransmission(sigmaPerDip, thicknessDip, (argb >> 16) & 255),
            ChannelTransmission(sigmaPerDip, thicknessDip, (argb >> 8) & 255),
            ChannelTransmission(sigmaPerDip, thicknessDip, argb & 255));
    }

    private static float ChannelTransmission(float sigmaPerDip, float thicknessDip, int srgbByte)
    {
        var weight = Math.Clamp(srgbByte / 255f, 1f / 255f, 1f);
        return SurfaceGlassCompositionMath.TransmissionOf(sigmaPerDip / weight, thicknessDip);
    }

    /// <summary>逐通道 T 打包进 Argb 的 3 个字节（RRGGBB；唯一打包点 = 这里）。</summary>
    private static uint PackChromaticTransmission(float r, float g, float b)
        => ((uint)SurfaceGlassCompositionMath.QuantizeTransmission(r) << 16)
           | ((uint)SurfaceGlassCompositionMath.QuantizeTransmission(g) << 8)
           | (uint)SurfaceGlassCompositionMath.QuantizeTransmission(b);

    /// <summary>
    /// 本卡声明的板厚（DIP）：层栈里正厚度之和；全为 0/未声明 ⇒ 0（零厚薄片）。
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
        // 先判非正尺寸再做乘法：三个 int 相乘在超大帧下会溢出为负，使长度校验失效。
        // 用 long 计算期望字节数，与 SurfaceRasterFrameAdapter 的口径一致。
        if (frame.Width <= 0 || frame.Height <= 0) return FailTruncated(out reason);
        var expected = (long)frame.Width * frame.Height * SurfacePixelFormat.BytesPerPixel;
        if (expected > int.MaxValue || frame.Rgba.Length < expected)
        {
            // E-11：长度不足即失败（禁静默画半帧）；期望长度超大（>int.MaxValue）同样无法安全索引。
            return FailTruncated(out reason);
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

    private static Bitmap? FailTruncated(out string reason)
    {
        reason = "pixels-truncated";
        return null;
    }

    /// <summary>端口适配：把载体注入的 <see cref="ISurfaceEnginePort"/> 接到通用泵。</summary>
    private sealed class PortAdapter : IFrameBeatPort<EngineSurfaceRequest, EngineSurfaceFrame>
    {
        private readonly ISurfaceEnginePort _port;

        public PortAdapter(ISurfaceEnginePort port) => _port = port;

        public bool TryRender(EngineSurfaceRequest request, out EngineSurfaceFrame? frame, out string reason)
            => _port.TryRender(request, out frame, out reason);

        public void TryRenderMany(
            IReadOnlyList<EngineSurfaceRequest> requests, EngineSurfaceFrame?[] frames, string[] reasons)
            => _port.TryRenderMany(requests, frames, reasons);
    }

    /// <summary>帧 → 位图（宿主载体转换；通用泵不认识 System.Drawing）。</summary>
    private sealed class FrameDecoder : IFrameBeatDecoder<EngineSurfaceFrame, Bitmap>
    {
        public static readonly FrameDecoder Instance = new();

        public Bitmap? Decode(EngineSurfaceFrame frame, out string reason) => ToBitmap(frame, out reason);
    }

    /// <summary>节奏词表：表面原因码 + 瞬态/取消/预热判据（唯一实现仍在契约词表）。</summary>
    private sealed class FramePolicy : IFrameBeatPolicy
    {
        public static readonly FramePolicy Instance = new();

        public FrameBeatCodes Codes { get; } = new(
            PortMissing: "port-missing",
            Cooldown: SurfaceFrameStatusVocabulary.Cooldown,
            SlotPaced: SurfaceFrameStatusVocabulary.SlotPaced,
            QuotaItems: "quota:items",
            NotReady: SurfaceFramePairing.NotReadyReason,
            Cancelled: SurfaceFramePairing.CancelledReason,
            DegradeEscalation: SurfaceFrameStatusVocabulary.DegradeEscalation,
            NoPixels: "no-pixels",
            EngineFrameMissing: "engine-frame-missing",
            BitmapConversionFailed: "bitmap-conversion-failed");

        public bool IsTransient(string reason) => SurfaceFramePairing.IsTransient(reason);

        public bool IsCanceled(string reason) => SurfaceFrameReasonLine.IsCanceled(reason);

        public bool IsWarming(string reason)
            => SurfaceFrameReasonLine.Matches(reason, SurfaceFramePairing.WarmingReason)
               || SurfaceFrameReasonLine.Matches(reason, SurfaceFramePairing.WarmingStalledReason);
    }

    /// <summary>日志/状态出口：把通用泵的事实写进既有降级账与事件日志（不新增第二套措辞）。</summary>
    private sealed class FrameObserver : IFrameBeatObserver, IFrameLedgerDivergenceSink
    {
        public static readonly FrameObserver Instance = new();

        /// <summary>
        /// 影子对拍差异（S2-a）：只记「同 subject 同判据、新旧答案不同」。
        /// <para>期望恒 0；出现即阻断 S2-b，先定位再切换。</para>
        /// </summary>
        public void Divergence(in FrameLedgerDivergence divergence, object? context)
        {
            if (context is not ISurfaceEventLog log) return;
            if (!SurfaceLogEmission.ShouldEmit(
                    LedgerDivergenceKey, LedgerDivergenceWindowMs,
                    divergence.Subject + "|" + divergence.Facet)) return;
            log.Write(LedgerDivergenceKey, new
            {
                subject = divergence.Subject,
                inflight = divergence.InFlight,
                facet = divergence.Facet.ToString(),
                legacy = divergence.Legacy,
                ledger = divergence.Ledger,
            });
        }

        public void PortState(bool missing, int requests, object? context)
            => (context as ISurfaceEventLog)?.Write("surface.frame.port", new
            {
                state = missing ? "missing" : "resumed",
                requests,
            });

        public void Pending(string reason, string contentToken, object? context)
            => (context as ISurfaceEventLog)?.Write("surface.frame.pending", new
            {
                reason,
                content = contentToken,
            });

        public void Degraded(string reason, string contentToken, int inFlight, object? context)
            => SurfaceDegradationLog.Write(context as ISurfaceEventLog, reason, contentToken, inFlight);

        public void Cancelled(string contentToken, object? context)
        {
            // 取消只在交付账本留账（canceled:<相位>），不落降级行：与迁移前逐位一致。
        }

        public void CacheHeartbeat(in FrameBeatCacheStats stats, object? context)
        {
            if (context is not ISurfaceEventLog log) return;
            // 空转心跳不发：requests=0 时缓存账全为 0，逐周期落行只会淹没有效窗口。
            if (stats.Requests == 0) return;
            if (!SurfaceLogEmission.ShouldEmit(SurfaceLogEmission.CacheBeatKey, SurfaceLogEmission.CacheBeatMs)) return;
            log.Write("surface.frame.cache", new
            {
                requests = stats.Requests,
                hits = stats.Hits,
                count = stats.Count,
                bytes = stats.Bytes,
                retiredBytes = stats.RetiredBytes,
                evictions = stats.Evictions,
                rejections = stats.Rejections,
                peakBytes = stats.PeakBytes,
                pairRejections = stats.PairRejections,
                delivered = stats.Delivered,
                notReady = stats.NotReady,
                rejected = stats.Rejected,
                cancelled = stats.Cancelled,
                lastFrameMs = stats.LastFrameMs,
            });
        }
    }
}
