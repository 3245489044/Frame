#nullable enable

// 段池类型在 Modules：分区文件（.Batch/.Volumes）共用，避免各文件重复加 using。
global using Modules.Hardware.Ipc;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using MathematicalAlgorithms.Surface;
using Modules.Hardware.Graphics;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint.Engine;

/// <summary>宿主侧一帧请求（绘制项已由材质声明生成）。</summary>
/// <param name="Budget">
/// 帧预算（质量档的四个上限）。引擎侧据此配置模糊配方（降采样倍率/tap/σ/节流窗口）；
/// 缺省 null ⇒ 引擎按 balanced 兜底（不改变既有行为）。
/// </param>
public sealed record EngineSurfaceRequest(
    int Width, int Height, int Dpi,
    string LightToken, string Quality,
    SurfaceFrameLightData Light,
    IReadOnlyList<SurfaceDrawItem> Items,
    UiBackend.SurfaceTextureFrame? Backdrop = null,
    UiBackend.SurfaceFrameBudget? Budget = null)
{
    /// <summary>
    /// 旁带体积（进程内装配面；<c>null</c> = 本帧不带体积带，旧语义逐位不变；
    /// <b>空集 ≠ null</b>：空集表示「有开关、合法为 0 条」，带必须写出 count=0，供读侧区分「没写」与「没有体积」）。
    /// <para>体积**不**进 56B item：走独立共享段（见 <c>EngineSurfaceBridge.Volumes.cs</c>）。
    /// 生产者（声明/合成侧）负责给出 DIP 域的值与 sRGB8 介质色；本属性参与
    /// <see cref="EngineSurfaceBridge.FrameTokenOf"/> ⇒ 体积变化必然换帧，不会命中旧像素。</para>
    /// </summary>
    internal IReadOnlyList<EngineSurfaceVolume>? Volumes { get; init; }

    /// <summary>
    /// 本帧玻璃声明的模糊 σ（DIP；已过选层与预算钳制；0 = 本帧无玻璃）。
    /// <para>引擎按它烘焙模糊底并把同一个值作为着色器的模糊参考，声明因此直接决定模糊幅度；
    /// 引擎侧不再存在「与令牌同值」的参考常量。</para>
    /// </summary>
    public float GlassBlurSigmaDip { get; init; }
}

/// <summary>整帧光照参数（与引擎契约同序）。</summary>
public readonly record struct SurfaceFrameLightData(
    float DirectionX, float DirectionY, float DirectionZ,
    float Intensity, float Ambient, float Warmth, int TintArgb,
    float SpotLocalX, float SpotLocalY, float SpotRadiusDips, float Shade,
    float PointerLocalX, float PointerLocalY, float PointerRadiusDips, float PointerWeight,
    float EdgeTop, float EdgeLeft, float EdgeRight, float EdgeBottom,
    float IridescencePhase)
{
    public static readonly SurfaceFrameLightData Default = new(
        0f, 0f, 1f, 0.85f, 0.18f, 0.12f, unchecked((int)0xFFDCEBFF), 0f, 0f, 64f, 1f,
        0f, 0f, 0f, 0f,
        0f, 0f, 0f, 0f,
        0f);
}

/// <summary>引擎返回的一帧（像素已从共享内存取出）。</summary>
public sealed record EngineSurfaceFrame(
    int Width, int Height, int Stride, byte[] Rgba,
    string FrameToken, string LightToken,
    double GpuMs, double ReadbackMs, string Reason)
{
    /// <summary>本帧引擎侧降级项（协议 <c>degradations[]</c> 的结构化投影；位置参数未变，调用方零改动）。</summary>
    public SurfaceDegradationSet Degradations { get; init; } = SurfaceDegradationSet.Empty;

    public bool HasPixels => Rgba.Length > 0;
}

/// <summary>
/// 引擎自报的可用性（协议字段 <c>engine</c> 的一次投影）。
/// <para>
/// **唯一真源是引擎侧的 <c>SurfaceRenderHealth</c>**：框架侧只读本结构回答"引擎是否可用"，
/// 不自行计次、不猜瞬态、不用探针通过推断可用（探针绿而真实帧失败是已知陷阱）。
/// 引擎不可用时 <see cref="Kind"/>/<see cref="Stage"/> 必须随行，否则框架只能退化成一句 engine-error。
/// </para>
/// </summary>
/// <param name="Usable">引擎自报能否渲染（Warm/Ready ⇒ true；Recovering/Degraded ⇒ false）。</param>
/// <param name="State">状态码（warm/ready/recovering/degraded）。</param>
/// <param name="Kind">故障分类码（可用时可能为空）。</param>
/// <param name="Stage">故障阶段。</param>
/// <param name="Scope">故障范围。</param>
/// <param name="RetryClass">重试分类（deterministic/transient）。</param>
/// <param name="FatalToDevice">是否设备级致命。</param>
/// <param name="BackoffLevel">引擎自管退避档（0 起）。</param>
/// <param name="NextRetryMs">引擎建议的下一次尝试间隔（0 ⇒ 未在退避）。</param>
public readonly record struct EngineSelfReport(
    bool Usable, string State, string Kind, string Stage, string Scope,
    string RetryClass, bool FatalToDevice, int BackoffLevel, int NextRetryMs)
{
    /// <summary>可直接进原因码的形态：<c>engine-&lt;state&gt;:&lt;kind&gt;@&lt;stage&gt;</c>。</summary>
    public string Code => "engine-"
                          + (State.Length == 0 ? "unknown" : State) + ":"
                          + (Kind.Length == 0 ? "unclassified" : Kind) + "@"
                          + (Stage.Length == 0 ? "unknown" : Stage);
}

/// <summary>跨 ALC 端口桥：控制面 JSON + 数据面共享内存。</summary>
public static partial class EngineSurfaceBridge
{
    private static int _sequence;

    /// <summary>体积带段池（键 = 条数）：与 items / 输出帧同一实现，无字节预算。</summary>
    private static readonly SharedSectionPool<int> _volumeSections = new(
        () => SurfaceVolumeBandContract.ShmPrefix + "in_" + Environment.ProcessId + "_" + Interlocked.Increment(ref _sequence),
        SectionPoolCapacity);

    /// <summary>取体积带段：命中即租用，未命中按条数新建（失败带分类明细，调用方显式降级）。</summary>
    private static SharedSection? AcquireVolumeSection(int volumeCount, out string error)
    {
        error = string.Empty;
        if (_volumeSections.TryRent(volumeCount, out var pooled)) return pooled;
        var length = SurfaceVolumeBandContract.HeaderSize + volumeCount * SurfaceVolumeBandContract.VolumeSize;
        var section = _volumeSections.TryCreateLeased(length, out var failure);
        if (section is null) error = SurfaceVolumeBandCodes.Section + ":" + failure;
        return section;
    }

    static EngineSurfaceBridge()
    {
        SurfaceFrameContract.Validate();
        // 旁带体积带的布局断言与绘制项分开：两条线各自的漂移必须各自 fail-fast。
        SurfaceVolumeBandContract.Validate();
    }

    /// <summary>渲染一帧；端口缺失/失败 ⇒ null（调用方必须可见降级）。</summary>
    public static EngineSurfaceFrame? TryRender(
        Func<string, string>? port, EngineSurfaceRequest request, out string reason)
        => TryRender(port, request, out reason, out _);

    /// <summary>
    /// 渲染一帧，并带出引擎自报的可用性（成功/失败都带；协议缺失 ⇒ null）。
    /// </summary>
    /// <param name="port">跨 ALC 端口。</param>
    /// <param name="request">一卡请求。</param>
    /// <param name="reason">失败原因（分类码 + 明细）。</param>
    /// <param name="report">引擎自报可用性（<c>engine</c> 段；无该段 ⇒ null）。</param>
    public static EngineSurfaceFrame? TryRender(
        Func<string, string>? port, EngineSurfaceRequest request, out string reason,
        out EngineSelfReport? report)
        => TryRender(port, request, out reason, out report, out _);

    /// <summary>
    /// 渲染一帧，并带出「是否真正发起了跨边界调用」（端口健康判据的唯一输入）。
    /// <para>本地校验（条目/体积超限、段创建失败）不产生跨边界调用 ⇒ <paramref name="invoked"/> = false，
    /// 调用方不得据此改写端口健康（否则一张超限卡会把整进程闸死 5s）。</para>
    /// </summary>
    /// <param name="port">跨 ALC 端口。</param>
    /// <param name="request">一卡请求。</param>
    /// <param name="reason">失败原因（分类码 + 明细）。</param>
    /// <param name="report">引擎自报可用性（<c>engine</c> 段；无该段 ⇒ null）。</param>
    /// <param name="invoked">是否真正调用了端口函数（本地校验失败 ⇒ false）。</param>
    public static EngineSurfaceFrame? TryRender(
        Func<string, string>? port, EngineSurfaceRequest request, out string reason,
        out EngineSelfReport? report, out bool invoked)
    {
        invoked = false;
        reason = string.Empty;
        report = null;
        if (port is null)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.PortMissing);
            return null;
        }

        var items = request.Items ?? Array.Empty<SurfaceDrawItem>();
        if (items.Count > SurfaceFrameContract.MaxItems)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.ItemOverflow);
            return null;
        }

        // 每次调用重置线程暂存：失败路径没有帧对象可挂，降级只能经此交给组合器。
        // 上一批若没人取走，重置会把它折成一条 loss 记录（见 ResetPendingDegradations），不静默蒸发。
        ResetPendingDegradations();
        var volumeCount = request.Volumes?.Count ?? 0;
        if (volumeCount > SurfaceVolumeBandContract.MaxVolumes)
        {
            reason = "volume-band-overflow";
            return null;
        }

        var token = FrameTokenOf(request, items);
        var frameSequence = NextFrameSequence();

        SharedSection? itemsSection = null;
        SharedSection? frameSection = null;
        SharedSection? volumeSection = null;
        MemoryMappedFile? oneShotItems = null;
        MemoryMappedFile? oneShotVolumes = null;
        MemoryMappedFile? textureMapping = null;
        try
        {
            // 单卡路径（分层累加生效时逐卡调用）复用与批量入口同一套命名段池：
            // items 段按条目数、输出帧段按 (w,h,单卡槽位)。池命中 ⇒ 只重写内容，不再每卡 CreateNew。
            // “零新建”的前提：每帧卡数、每卡尺寸、每卡条目总数都不变；任一项变化各触发一次新建。
            var itemsShm = string.Empty;
            // 有体积时即使 0 条目也要发 items 段：体积带靠 items 头的帧序号证明「同帧」，
            // 没有这一段就没有可比的序号，读侧只能整帧拒绝。
            if (items.Count > 0 || request.Volumes is not null)
            {
                itemsSection = AcquireItemsSection(items.Count);
                if (itemsSection is not null && TryWriteSingleItems(itemsSection, items, frameSequence, out _))
                {
                    itemsShm = itemsSection.Name;
                }
                else
                {
                    // 池化段不可用（池满/尺寸不符/创建失败）⇒ 退回一次性段，正确性不受影响。
                    if (itemsSection is not null)
                    {
                        _itemsSections.Return(items.Count, itemsSection);
                        itemsSection = null;
                    }

                    oneShotItems = WriteItems(items, frameSequence, out itemsShm);
                }
            }

            // 体积带：与 items 同一帧序号；写不出来就整帧失败（禁把有体积的帧当无体积画）。
            var volumeShm = string.Empty;
            var volumeError = string.Empty;
            ulong volumeBandToken = 0UL;
            if (request.Volumes is not null)
            {
                volumeSection = AcquireVolumeSection(volumeCount, out volumeError);
                if (volumeSection is null
                    || !TryWriteVolumeBand(
                        volumeSection, request.Volumes!, frameSequence, out volumeBandToken, out volumeError))
                {
                    if (volumeSection is not null)
                    {
                        _volumeSections.Return(volumeCount, volumeSection);
                        volumeSection = null;
                    }

                    oneShotVolumes = WriteVolumeBandOneShot(
                        request.Volumes!, frameSequence, out volumeShm, out volumeBandToken, out var oneShotError);
                    if (oneShotVolumes is null && !string.IsNullOrEmpty(oneShotError))
                    {
                        volumeError = oneShotError;
                    }
                }
                else
                {
                    volumeShm = volumeSection.Name;
                }

                if (string.IsNullOrEmpty(volumeShm))
                {
                    // 分类码 + 实际错误原样带出（禁压平成一句 unwritable）。
                    reason = string.IsNullOrEmpty(volumeError) ? SurfaceVolumeBandCodes.Write : volumeError;
                    return null;
                }
            }

            textureMapping = WriteTextureIfAny(
                request, out var textureShm, out var textureWidth, out var textureHeight, out var backdropPublish);

            // 输出帧段：预建后引擎直接写进来，省掉引擎侧每帧一次发布段 CreateNew。
            // 形状登记在 AcquireFrameSection 内统一完成（单卡与批量同一入口，只登记、不写预算）。
            frameSection = AcquireFrameSection(
                request.Width, request.Height, SingleFrameSlot, SectionRegistrationSource.SingleCard,
                out var outputShm, out var sectionOverCapacity, out var sectionCreateFailed);

            // 预建失败是可见降级（引擎会自建段，正确性不受影响）：按成因计数 + 限频一条。
            // 两个 out 必须真的接进账目——传 out _ 等于「新增判据但调用方不看」。
            if (sectionOverCapacity || sectionCreateFailed)
            {
                if (sectionOverCapacity) Interlocked.Increment(ref _singleCardSectionPoolRejections);
                else Interlocked.Increment(ref _singleCardSectionCreateFailures);
                LogFrameSectionFallback(request.Width, request.Height, sectionCreateFailed);
            }
            var envelope = new SurfaceFrameEnvelope(
                token, request.LightToken, request.Quality,
                request.Width, request.Height, request.Dpi,
                0, items.Count,
                SurfaceFrameBand.Of(itemsShm), SurfaceFrameBand.Of(outputShm),
                request.GlassBlurSigmaDip);
            var json = BuildRequest(
                envelope, request, textureShm, textureWidth, textureHeight,
                volumeShm, volumeCount, frameSequence, volumeBandToken, backdropPublish);
            string? response;
            try
            {
                invoked = true;
                response = port(json);
            }
            catch (OperationCanceledException)
            {
                // 取消不是传输故障：原样上抛，由帧泵按「未完成」记账（不得在这里吞成字符串）。
                throw;
            }
            catch (Exception ex)
            {
                // 端口调用本身抛出（跨 ALC 类型/序列化等）：与「响应不可解析」分开归因。
                reason = SurfaceReasonCode.Of(SurfaceReason.PortCallException) + ":" + ex.GetType().Name;
                return null;
            }

            if (string.IsNullOrWhiteSpace(response))
            {
                reason = SurfaceReasonCode.Of(SurfaceReason.PortEmpty);
                return null;
            }

            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            report = ReadEngine(root);
            var degradations = ReadDegradations(root);
            // 响应头判据与批量同一实现（TryAcceptCard）：两处各写一遍会让同一响应在两条路径得出不同结论。
            if (!TryAcceptCard(root, out var pixelsShm, out var failure))
            {
                reason = failure;
                return null;
            }

            var rgba = ReadPixelsOf(pixelsShm, frameSection);
            if (rgba is null)
            {
                // 读侧缺值只有一个表示：null（长度 0 已由契约头校验判死，不再做第二道判据）。
                reason = SurfaceReasonCode.Of(SurfaceReason.PixelsUnreadable);
                return null;
            }

            return ComposeFrame(root, request, rgba, degradations);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.ResponseParseError) + ":" + ex.GetType().Name;
            return null;
        }
        finally
        {
            // 段必须活到端口调用返回（引擎按名字打开）；一次性的（池不可用）在这里释放。
            if (itemsSection is not null) _itemsSections.Return(items.Count, itemsSection);
            if (volumeSection is not null)
            {
                _volumeSections.Return(volumeCount, volumeSection);
            }

            if (frameSection is not null)
            {
                _frameSections.Return((request.Width, request.Height, SingleFrameSlot), frameSection);
            }

            oneShotItems?.Dispose();
            oneShotVolumes?.Dispose();
            textureMapping?.Dispose();
        }
    }

    /// <summary>
    /// 帧 token（同视口/同绘制项/同光/同背景 ⇒ 同帧）。
    /// <para>绘制项的**全部像素字段**都进键：玻璃档位（模糊/折射/色散/菲涅耳）就落在 Param0..3，
    /// 不进键会在切档后复用旧档位像素（同一材质/光/尺寸 ⇒ 假命中）。</para>
    /// <para>键的载体是**定长二进制**（量化后的定点整数），不再逐字段 <c>float.ToString</c>：
    /// 原实现对每项 11 个浮点各分配一个字符串，15 卡 × 5 项 ≈ 825 次格式化/帧。
    /// 量化位数与旧格式一致（F1/F2/F3），因此「近似相等 ⇒ 同键」的缓存语义不变。</para>
    /// </summary>
    public static string FrameTokenOf(EngineSurfaceRequest request, IReadOnlyList<SurfaceDrawItem> items)
    {
        var volumes = request.Volumes;
        var volumeCount = volumes?.Count ?? 0;
        // 头 88 字节 + 每项 60 字节（15 个 int）+ 体积段 4 + 每体积 48 字节（12 个 int）；
        // 小帧走栈，大帧才落堆（一项一分配也无中间字符串）。
        var size = 88 + items.Count * 60 + 4 + volumeCount * 48;
        // 大帧租用 ArrayPool，不再每次都分配（P3 的可消部分：稳态零分配；键的内容与量化完全不变）。
        byte[]? rented = null;
        Span<byte> buffer = size <= 1024 ? stackalloc byte[size] : (rented = ArrayPool<byte>.Shared.Rent(size));
        var offset = 0;

        WriteInt(buffer, ref offset, request.Width);
        WriteInt(buffer, ref offset, request.Height);
        WriteInt(buffer, ref offset, request.Dpi);
        WriteLong(buffer, ref offset, (long)HashText(FnvOffset, request.LightToken));
        WriteLong(buffer, ref offset, (long)HashText(FnvOffset, request.Quality));
        WriteLong(buffer, ref offset, (long)HashText(FnvOffset, request.Backdrop?.Transport));
        WriteInt(buffer, ref offset, (int)(request.Backdrop?.Kind ?? UiBackend.SurfaceTextureKind.None));
        WriteLong(buffer, ref offset, request.Backdrop?.Version ?? 0L);
        // 覆盖区/原点：旧键用 F1（0.1 像素），这里同样按 ×10 量化，保住「抖动 0.05 像素仍命中」。
        WriteInt(buffer, ref offset, Quantize(request.Backdrop?.Coverage.Width ?? 0f, 10f));
        WriteInt(buffer, ref offset, Quantize(request.Backdrop?.Coverage.Height ?? 0f, 10f));
        WriteInt(buffer, ref offset, Quantize(request.Backdrop?.OriginX ?? 0f, 10f));
        WriteInt(buffer, ref offset, Quantize(request.Backdrop?.OriginY ?? 0f, 10f));
        WriteInt(buffer, ref offset, items.Count);

        // 预算进键：同一 items 换预算（MaxPixels/MaxBlurSigma/IntervalMs/MaxReadbackLatencyMs）
        // 会得到不同模糊配方，不写进键 ⇒ 复用按旧预算烘焙的像素。present 位区分「无预算」与「全 0」。
        var budget = request.Budget;
        WriteInt(buffer, ref offset, budget is null ? 0 : 1);
        WriteInt(buffer, ref offset, budget?.MaxPixels ?? 0);
        WriteInt(buffer, ref offset, Quantize(budget?.MaxBlurSigma ?? 0f, 1000f));
        WriteInt(buffer, ref offset, budget?.IntervalMs ?? 0);
        WriteInt(buffer, ref offset, budget?.MaxReadbackLatencyMs ?? 0);

        foreach (var item in items)
        {
            WriteInt(buffer, ref offset, Quantize(item.X, 10f));
            WriteInt(buffer, ref offset, Quantize(item.Y, 10f));
            WriteInt(buffer, ref offset, Quantize(item.Width, 10f));
            WriteInt(buffer, ref offset, Quantize(item.Height, 10f));
            WriteInt(buffer, ref offset, Quantize(item.Radius, 100f));
            WriteInt(buffer, ref offset, unchecked((int)item.Argb));
            WriteInt(buffer, ref offset, (int)item.Kind);
            WriteInt(buffer, ref offset, (int)item.Flags);
            WriteInt(buffer, ref offset, Quantize(item.Opacity, 100f));
            WriteInt(buffer, ref offset, Quantize(item.Z, 100f));
            WriteInt(buffer, ref offset, item.TextureId);
            WriteInt(buffer, ref offset, Quantize(item.Param0, 1000f));
            WriteInt(buffer, ref offset, Quantize(item.Param1, 1000f));
            WriteInt(buffer, ref offset, Quantize(item.Param2, 1000f));
            WriteInt(buffer, ref offset, Quantize(item.Param3, 1000f));
        }

        // 体积进键：同一批 item 换体积（厚度/光学/区间）必须换帧，否则会复用旧体积的像素。
        WriteInt(buffer, ref offset, volumeCount);
        if (volumes is not null)
        {
            foreach (var volume in volumes)
            {
                WriteInt(buffer, ref offset, volume.ItemIndex);
                WriteInt(buffer, ref offset, Quantize(volume.MinXDip, 10f));
                WriteInt(buffer, ref offset, Quantize(volume.MinYDip, 10f));
                WriteInt(buffer, ref offset, Quantize(volume.MaxXDip, 10f));
                WriteInt(buffer, ref offset, Quantize(volume.MaxYDip, 10f));
                WriteInt(buffer, ref offset, Quantize(volume.NearDepthDip, 100f));
                WriteInt(buffer, ref offset, Quantize(volume.FarDepthDip, 100f));
                WriteInt(buffer, ref offset, Quantize(volume.ThicknessDip, 100f));
                WriteInt(buffer, ref offset, Quantize(volume.CornerRadiusDip, 100f));
                WriteInt(buffer, ref offset, Quantize(volume.SigmaPerDip, 1000f));
                WriteInt(buffer, ref offset, Quantize(volume.Ior, 1000f));
                WriteInt(buffer, ref offset, volume.TintArgb);
            }
        }

        var token = SurfaceFrameContract.Fingerprint(buffer.Slice(0, offset));
        if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        return token;
    }

    /// <summary>
    /// 失败原因合成（**唯一实现**，单卡与批量共用）：分类码 + 明细都保留，以
    /// <see cref="SurfaceFrameReasonLine.SegmentSeparator"/> 分段（线格式语法的唯一生产者，解析见
    /// <see cref="SurfaceFrameReasonLine"/>）。
    /// <para>只留分类码会把真实异常吞掉（根因不可见）；重复的 degraded/reason 不重复拼接。</para>
    /// <para><b>读侧必须按段判定，不得对整串做等值/前缀匹配</b>：<c>frame-not-ready|frame-warming</c>
    /// 的分类码与明细段都是节奏词，整串等值会把 warming 吞成「拒绝」（E1）。</para>
    /// </summary>
    private static string ComposeFailureReason(string? degraded, string? responseReason)
        => string.IsNullOrEmpty(degraded)
            ? (string.IsNullOrEmpty(responseReason)
                ? SurfaceReasonCode.Of(SurfaceReason.NoPixels)
                : responseReason)
            : (string.IsNullOrEmpty(responseReason) || responseReason == degraded
                ? degraded
                : degraded + "|" + responseReason);

    /// <summary>
    /// 帧对象构造（**唯一实现**，单卡与批量共用）：字段集合只此一处，禁在第二个响应解析里再写一遍。
    /// </summary>
    private static EngineSurfaceFrame ComposeFrame(
        JsonElement card, EngineSurfaceRequest request, byte[] rgba, SurfaceDegradationSet degradations)
        => new(
            GetInt(card, "width", request.Width),
            GetInt(card, "height", request.Height),
            GetInt(card, "stride", request.Width * 4),
            rgba,
            GetString(card, "frameToken"),
            GetString(card, "lightToken"),
            GetFloat(card, "gpuMs"),
            GetFloat(card, "readbackMs"),
            string.Empty)
        {
            Degradations = degradations,
        };

    private const ulong FnvOffset = 14695981039346656037UL;

    /// <summary>浮点 → 定点（不可表示的值走位模式，避免 NaN/∞ 全部塌成 0 而误命中）。</summary>
    private static int Quantize(float value, float scale)
        => float.IsFinite(value)
            ? (int)MathF.Round(value * scale, MidpointRounding.AwayFromZero)
            : unchecked((int)BitConverter.SingleToUInt32Bits(value));

    private static ulong HashText(ulong hash, string? text)
    {
        if (string.IsNullOrEmpty(text)) return hash;
        for (var i = 0; i < text.Length; i++)
        {
            hash ^= text[i];
            hash *= 1099511628211UL;
        }

        return hash;
    }

    private static void WriteInt(Span<byte> buffer, ref int offset, int value)
    {
        MemoryMarshal.Write(buffer.Slice(offset), in value);
        offset += sizeof(int);
    }

    private static void WriteLong(Span<byte> buffer, ref int offset, long value)
    {
        MemoryMarshal.Write(buffer.Slice(offset), in value);
        offset += sizeof(long);
    }

    private static string BuildRequest(
        in SurfaceFrameEnvelope envelope, EngineSurfaceRequest request,
        string textureShm, int textureWidth, int textureHeight,
        string volumeShm, int volumeCount, ulong frameSequence, ulong volumeBandToken,
        SurfaceBackdropPublishReason backdropPublish)
    {
        var builder = new StringBuilder(512);
        builder.Append("{\"v\":").Append(SurfaceFrameContract.Version).Append(',');
        AppendCardEnvelope(builder, envelope);
        AppendBackdropField(builder, request, textureShm, textureWidth, textureHeight, backdropPublish);
        AppendVolumeBandField(builder, volumeShm, volumeCount, frameSequence, volumeBandToken, string.Empty);
        AppendBudgetField(builder, request.Budget);
        AppendLightField(builder, request.Light);
        builder.Append('}');
        return builder.ToString();
    }

    /// <summary>
    /// 一帧信封的**唯一序列化点**（单卡与批量卡共用）：字段集合只此一处，禁在第二个编排里再写一遍。
    /// <para><paramref name="batchCard"/> 只声明批量卡多出的 <c>itemsOffset</c>（单卡由约定隐含 0）；
    /// 其余字段两条路径同集合，包括 <c>glassBlurSigma</c>（两边同一解析器按名取值）。</para>
    /// </summary>
    private static void AppendCardEnvelope(
        StringBuilder builder, in SurfaceFrameEnvelope envelope, bool batchCard = false)
    {
        builder.Append("\"width\":").Append(envelope.Width);
        builder.Append(",\"height\":").Append(envelope.Height);
        builder.Append(",\"dpi\":").Append(envelope.Dpi);
        builder.Append(",\"frameToken\":\"").Append(Escape(envelope.FrameToken)).Append('"');
        builder.Append(",\"lightToken\":\"").Append(Escape(envelope.LightToken)).Append('"');
        builder.Append(",\"quality\":\"").Append(Escape(envelope.Quality)).Append('"');
        builder.Append(",\"itemsShm\":\"").Append(Escape(envelope.Items.Name)).Append('"');
        if (batchCard)
        {
            builder.Append(",\"itemsOffset\":").Append(envelope.ItemOffset);
        }

        builder.Append(",\"itemCount\":").Append(envelope.ItemCount);
        if (envelope.Output.Present)
        {
            // 预建输出段（与批量入口同一协议字段）：省掉引擎侧每帧一次发布段新建。
            builder.Append(",\"outShm\":\"").Append(Escape(envelope.Output.Name)).Append('"');
        }

        // 玻璃声明 σ 与预算分开：预算是上限，声明是幅度；引擎按 min(两者) 烘焙，不另立参考常量。
        // 批量卡与单卡同一解析器（SurfaceFrameBatchRequest:66 → SurfaceFrameRequestJson:175 按名取该字段）：
        // 此前批量缺此字段 ⇒ 引擎读到 0（批量路径画不出玻璃模糊），补齐即可见行为变化。
        if (envelope.HasGlassBlur)
        {
            builder.Append(",\"glassBlurSigma\":")
                .Append(envelope.GlassBlurSigmaDip.ToString("F2", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// 帧预算段（四个上限的**唯一跨边界载体**）：引擎侧据此推导模糊配方，禁在引擎侧另立质量档常量表。
    /// <para>缺省（无预算）⇒ 不写该段，引擎按 balanced 兜底（与既有行为逐位一致）。</para>
    /// </summary>
    private static void AppendBudgetField(StringBuilder builder, UiBackend.SurfaceFrameBudget? budget)
    {
        if (budget is null) return;
        builder.Append(",\"blur\":{\"maxPixels\":").Append(budget.MaxPixels)
            .Append(",\"maxBlurSigma\":").Append(budget.MaxBlurSigma.ToString("F1", CultureInfo.InvariantCulture))
            .Append(",\"intervalMs\":").Append(budget.IntervalMs)
            .Append(",\"maxReadbackMs\":").Append(budget.MaxReadbackLatencyMs)
            .Append('}');
    }

    /// <summary>
    /// 背景段（单卡与批量共用同一序列化，禁两处漂移）。
    /// <para>可用：原有 shm/尺寸/原点字段不变。不可用：**必须写清是哪一段、哪条原因码、哪些结构事实**
    /// —— 旧实现把所有不可用折叠成常量 <c>backdrop-unavailable</c>，引擎侧无法回答「为什么」。</para>
    /// </summary>
    private static void AppendBackdropField(
        StringBuilder builder, EngineSurfaceRequest request,
        string textureShm, int textureWidth, int textureHeight,
        SurfaceBackdropPublishReason publishReason)
    {
        if (request.Backdrop is { Available: true } backdrop && !string.IsNullOrEmpty(textureShm))
        {
            builder.Append(",\"backdrop\":{\"transport\":\"shm\",\"shm\":\"").Append(Escape(textureShm)).Append('"');
            // 背景覆盖区是 DIP；外部 shm 未给像素尺寸时按 DPI 换算，禁把 DIP 当 px 直接读长度。
            var backdropScale = backdrop.Dpi > 0 ? backdrop.Dpi / 96f : 1f;
            builder.Append(",\"width\":").Append(textureWidth > 0
                ? textureWidth
                : (int)Math.Max(1f, backdrop.Coverage.Width * backdropScale));
            builder.Append(",\"height\":").Append(textureHeight > 0
                ? textureHeight
                : (int)Math.Max(1f, backdrop.Coverage.Height * backdropScale));
            builder.Append(",\"dpi\":").Append(backdrop.Dpi);
            builder.Append(",\"version\":").Append(backdrop.Version);
            builder.Append(",\"originX\":").Append(backdrop.OriginX.ToString("F2", CultureInfo.InvariantCulture));
            builder.Append(",\"originY\":").Append(backdrop.OriginY.ToString("F2", CultureInfo.InvariantCulture));
            builder.Append('}');
            return;
        }

        AppendUnavailableBackdrop(builder, request.Backdrop, textureWidth, textureHeight, publishReason);
    }

    /// <summary>
    /// 不可用背景段：<c>stage + reason（受控码）+ reasonKind（枚举名）+ facts（结构事实）</c>。
    /// <para>发布段失败优先于采集段原因：帧可用但没写进 shm 时，采集本身是成功的。</para>
    /// </summary>
    private static void AppendUnavailableBackdrop(
        StringBuilder builder, UiBackend.SurfaceTextureFrame? backdrop,
        int textureWidth, int textureHeight, SurfaceBackdropPublishReason publishReason)
    {
        // 帧声明可用却没有段名 ⇒ 发布段没有报因（返回 null 且没写原因）：归为载荷不可用。
        var publish = publishReason != SurfaceBackdropPublishReason.None
                      || backdrop is { Available: true };
        if (publish)
        {
            var code = SurfaceBackdropCodes.OfPublish(
                publishReason == SurfaceBackdropPublishReason.None
                    ? SurfaceBackdropPublishReason.PayloadUnavailable
                    : publishReason);
            var kind = (publishReason == SurfaceBackdropPublishReason.None
                ? SurfaceBackdropPublishReason.PayloadUnavailable
                : publishReason).ToString();
            var payload = backdrop?.Content switch
            {
                SurfaceBackdropView => "view",
                System.Drawing.Bitmap => "bitmap",
                string => "shm",
                null => "none",
                _ => "unknown",
            };
            builder.Append(",\"backdrop\":{\"available\":false,\"stage\":\"publish\",\"reason\":\"")
                .Append(Escape(code)).Append("\",\"reasonKind\":\"").Append(Escape(kind))
                .Append("\",\"facts\":{\"width\":").Append(textureWidth)
                .Append(",\"height\":").Append(textureHeight)
                .Append(",\"payload\":\"").Append(Escape(payload)).Append("\"}}");
            return;
        }

        var detail = backdrop?.Detail;
        string reasonCode;
        string reasonKind;
        if (SurfaceBackdropCodes.TryParseToken(detail, out _, out var captureReason))
        {
            reasonCode = SurfaceBackdropCodes.Of(captureReason);
            reasonKind = captureReason.ToString();
        }
        else
        {
            // 未入词表：保留原文（唯一来源是帧自身），但显式标注 unspecified，避免再次折叠成常量。
            reasonCode = string.IsNullOrEmpty(backdrop?.Reason)
                ? SurfaceBackdropCodes.Unspecified
                : backdrop!.Reason;
            reasonKind = "Unspecified";
        }

        SurfaceBackdropFacts.TryParse(detail, out var facts);
        builder.Append(",\"backdrop\":{\"available\":false,\"stage\":\"capture\",\"reason\":\"")
            .Append(Escape(reasonCode)).Append("\",\"reasonKind\":\"").Append(Escape(reasonKind))
            .Append("\",\"facts\":{\"controls\":").Append(facts.Controls)
            .Append(",\"excluded\":").Append(facts.Excluded)
            .Append(",\"occluded\":").Append(facts.Occluded)
            .Append(",\"skipped\":").Append(facts.Skipped)
            .Append(",\"vanished\":").Append(facts.Vanished)
            .Append(",\"failed\":").Append(facts.Failed)
            .Append(",\"samples\":").Append(facts.Samples)
            .Append(",\"differing\":").Append(facts.Differing)
            .Append(",\"passes\":").Append(facts.Passes);
        if (facts.FirstFailure.Length > 0)
        {
            builder.Append(",\"first\":\"").Append(Escape(facts.FirstFailure)).Append('"');
        }

        builder.Append("}}");
    }

    /// <summary>整帧光段（单卡与批量共用同一序列化）。</summary>
    private static void AppendLightField(StringBuilder builder, SurfaceFrameLightData light)
    {
        builder.Append(",\"light\":{\"dirX\":").Append(light.DirectionX.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"dirY\":").Append(light.DirectionY.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"dirZ\":").Append(light.DirectionZ.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"intensity\":").Append(light.Intensity.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"ambient\":").Append(light.Ambient.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"warmth\":").Append(light.Warmth.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"tint\":").Append(light.TintArgb);
        builder.Append(",\"spotX\":").Append(light.SpotLocalX.ToString("F2", CultureInfo.InvariantCulture));
        builder.Append(",\"spotY\":").Append(light.SpotLocalY.ToString("F2", CultureInfo.InvariantCulture));
        builder.Append(",\"spotRadius\":").Append(light.SpotRadiusDips.ToString("F2", CultureInfo.InvariantCulture));
        builder.Append(",\"shade\":").Append(light.Shade.ToString("F3", CultureInfo.InvariantCulture));
        // 指针光 / 边光 / 虹彩：与 GDI/CSS 同一份状态字段（引擎不再丢弃成员）。
        builder.Append(",\"ptrX\":").Append(light.PointerLocalX.ToString("F2", CultureInfo.InvariantCulture));
        builder.Append(",\"ptrY\":").Append(light.PointerLocalY.ToString("F2", CultureInfo.InvariantCulture));
        builder.Append(",\"ptrRadius\":").Append(light.PointerRadiusDips.ToString("F2", CultureInfo.InvariantCulture));
        builder.Append(",\"ptrWeight\":").Append(light.PointerWeight.ToString("F3", CultureInfo.InvariantCulture));
        builder.Append(",\"edgeTop\":").Append(light.EdgeTop.ToString("F3", CultureInfo.InvariantCulture));
        builder.Append(",\"edgeLeft\":").Append(light.EdgeLeft.ToString("F3", CultureInfo.InvariantCulture));
        builder.Append(",\"edgeRight\":").Append(light.EdgeRight.ToString("F3", CultureInfo.InvariantCulture));
        builder.Append(",\"edgeBottom\":").Append(light.EdgeBottom.ToString("F3", CultureInfo.InvariantCulture));
        builder.Append(",\"iridescence\":").Append(light.IridescencePhase.ToString("F3", CultureInfo.InvariantCulture));
        builder.Append('}');
    }

    private static MemoryMappedFile WriteItems(
        IReadOnlyList<SurfaceDrawItem> items, ulong frameSequence, out string name)
    {
        name = SurfaceFrameContract.DrawShmPrefix + Environment.ProcessId + "_"
               + System.Threading.Interlocked.Increment(ref _sequence);
        var length = SurfaceFrameContract.HeaderSize + items.Count * SurfaceFrameContract.ItemSize;
        var mapping = MemoryMappedFile.CreateNew(name, length);
        using (var view = mapping.CreateViewAccessor(0, length, MemoryMappedFileAccess.Write))
        {
            var header = new SurfaceDrawHeader
            {
                Magic = SurfaceFrameContract.DrawMagic,
                Version = SurfaceFrameContract.Version,
                ItemSize = SurfaceFrameContract.ItemSize,
                Count = items.Count,
                Dpi = 96,
                // 帧序号：体积带靠它与本段同帧（读侧比对 header.TokenA 与 band.FrameSequence）。
                TokenA = frameSequence,
            };
            view.Write(0, ref header);
            if (items.Count > 0)
            {
                var array = new SurfaceDrawItem[items.Count];
                for (var i = 0; i < items.Count; i++) array[i] = items[i];
                view.WriteArray(SurfaceFrameContract.HeaderSize, array, 0, array.Length);
            }
        }

        // 命名段必须活到端口调用返回；using 在 TryRender 内释放。
        return mapping;
    }

    /// <summary>
    /// 已发布背景的命名段缓存上界。
    /// <para>
    /// 键是 <c>(版本, 宽, 高, 裁片原点)</c>：分层开时一帧有 20 个不同裁片（各自的版本与裁片矩形），
    /// 上界 2 会让它们每帧互相挤掉 ⇒ 稳态每帧重发 18 份内容逐字节相同的段。
    /// 容量按「一帧裁片数 + 余量」给，仍是有界表（另有字节预算兜住大裁片）。
    /// </para>
    /// </summary>
    private const int BackdropCacheCapacity = 32;

    /// <summary>背景段常驻字节预算：超出即按最久未用淘汰（禁让缓存随裁片尺寸膨胀）。</summary>
    private const long BackdropCacheByteBudget = 32L * 1024 * 1024;

    /// <summary>像素缓冲池的桶上界（有界：不随窗口尺寸/裁片集合增长）。</summary>
    private const int BackdropBufferLimit = 8;

    /// <summary>
    /// 已发布背景段池：与 items / 输出帧 / 体积段同一实现（<see cref="SharedSectionPool{TKey}"/>），
    /// 键 = <see cref="SurfaceBackdropKey"/>（版本 + 内容尺寸 + 裁片原点的唯一命名）。
    /// </summary>
    private static readonly SharedSectionPool<SurfaceBackdropKey> _backdropSections = new(
        () => SurfaceFrameContract.TextureShmPrefix + Environment.ProcessId + "_" + Interlocked.Increment(ref _sequence),
        BackdropCacheCapacity, BackdropCacheByteBudget);
    /// <summary>
    /// 像素缓冲池：键 = 桶字节数（面积向上取 2 的幂 × 4B），不是精确 <c>(w,h)</c>。
    /// <para>键取精确尺寸时，一帧 17 张卡的裁片尺寸各异 ⇒ 组数超界就整池清零 ⇒ 帧内命中率≈0，
    /// 每卡都新分配一块（<c>allocKB</c> / <c>gc2</c> 的直接来源）。按面积分桶后，面积相近的裁片共用同一块缓冲。</para>
    /// </summary>
    private static readonly Dictionary<int, byte[]> _backdropBuffers = new();

    // 低频汇总（修前/修后同一计数器对比）；窗口与执行体见 SurfaceLogEmission。
    private static long _publishedSections;
    private static long _reusedSections;
    private static long _copiedBytes;
    private static long _versionMisses;
    private static long _cropMisses;

    // 累计口径（不被低频日志的 Exchange 归零），供验收断言使用。
    private static long _totalBackdropCreated;
    private static long _totalBackdropBytes;
    private static long _totalVersionMisses;
    private static long _totalCropMisses;

    /// <summary>背景命名段累计新建次数（稳态期望：只在版本集合或裁片键集合变化时增长）。</summary>
    public static long BackdropSectionsCreated => Interlocked.Read(ref _totalBackdropCreated);

    /// <summary>背景命名段累计拷贝字节数（验收口径：版本与裁片集合不变时，稳态每帧应为 0）。</summary>
    public static long BackdropCopiedBytes => Interlocked.Read(ref _totalBackdropBytes);

    /// <summary>累计“版本变了”导致的失效次数（内容真的变了，必须重发）。</summary>
    public static long BackdropVersionMisses => Interlocked.Read(ref _totalVersionMisses);

    /// <summary>累计“同版本、不同裁片键”导致的失效次数（缓存没覆盖住这块裁片）。</summary>
    public static long BackdropCropMisses => Interlocked.Read(ref _totalCropMisses);

    /// <summary>当前常驻背景段条数（验收口径：受 <see cref="BackdropCacheCapacity"/> 约束，不随帧数增长）。</summary>
    public static int BackdropCacheCount => _backdropSections.Count;

    /// <summary>
    /// 把背景载荷写入共享内存（RGBA 直通）；无位图/已有 shm 名 ⇒ 不新建。
    /// <para>
    /// 背景载荷有两种：<c>Bitmap</c>（旧裁片，整张拷）与 <see cref="SurfaceBackdropView"/>（只读视图，
    /// 按矩形就地读，**不再先物化一张裁片位图**）。两者写出的 shm 内容一致。
    /// </para>
    /// <para>
    /// 同一 <c>(version,w,h)</c> 只发布一次：后续卡片直接复用命名段，连像素换色都省掉。
    /// 帧 token / 原点 / UV 语义不变。
    /// </para>
    /// <para>返回值仅表示「一次性命名段」（调用方 using 释放）；缓存持有的映射返回 null。</para>
    /// </summary>
    private static MemoryMappedFile? WriteTextureIfAny(
        EngineSurfaceRequest request, out string name, out int width, out int height,
        out SurfaceBackdropPublishReason publishReason)
    {
        name = string.Empty;
        width = 0;
        height = 0;
        publishReason = SurfaceBackdropPublishReason.None;
        if (request.Backdrop is not { Available: true } backdrop) return null;
        if (backdrop.Content is string existing)
        {
            // 发布侧已给名（复用他人已发布的那一份）：不新建、不换色。
            name = existing;
            Interlocked.Increment(ref _reusedSections);
            LogTexturePublish(width, height);
            return null;
        }

        if (backdrop.Content is SurfaceBackdropView backdropView)
        {
            var viewWidth = backdropView.Width;
            var viewHeight = backdropView.Height;
            width = viewWidth;
            height = viewHeight;
            if (!IsTextureSizeValid(viewWidth, viewHeight))
            {
                publishReason = SurfaceBackdropPublishReason.SizeInvalid;
                return null;
            }

            // 裁片键取视图在场坐标里的矩形：同版本不同裁片必须分键，否则会拿别的卡裁片喂本卡。
            var bounds = backdropView.SourceBounds;
            var key = new SurfaceBackdropKey(backdrop.Version, viewWidth, viewHeight, bounds.X, bounds.Y);
            return PublishBackdrop(key, rgba => backdropView.CopyToRgba(rgba), out name, out publishReason);
        }

        if (backdrop.Content is System.Drawing.Bitmap bitmap)
        {
            var bitmapWidth = bitmap.Width;
            var bitmapHeight = bitmap.Height;
            width = bitmapWidth;
            height = bitmapHeight;
            if (!IsTextureSizeValid(bitmapWidth, bitmapHeight))
            {
                publishReason = SurfaceBackdropPublishReason.SizeInvalid;
                return null;
            }

            // 整张位图（旧裁片）没有裁片键：原点恒 0，同版本同尺寸即同一份内容。
            var key = new SurfaceBackdropKey(backdrop.Version, bitmapWidth, bitmapHeight, 0, 0);
            return PublishBackdrop(key, rgba => ReadBitmapRgba(bitmap, bitmapWidth, bitmapHeight, rgba), out name, out publishReason);
        }

        // 帧说可用，但载荷既不是位图/视图，也不是已发布的段名：这是发布段缺陷，必须报因。
        publishReason = SurfaceBackdropPublishReason.PayloadUnavailable;
        return null;
    }

    /// <summary>
    /// 按 <c>(version,w,h,裁片原点)</c> 发布背景：命中 ⇒ 只回 name（跳过逐像素换色与拷贝）；
    /// 未命中 ⇒ 池化缓冲 + 新建命名段 + 写一次。
    /// <para>
    /// 有界：条数 <see cref="BackdropCacheCapacity"/> + 字节 <see cref="BackdropCacheByteBudget"/>，
    /// 超出按最久未用淘汰。淘汰不设静置时长是安全的——引擎在同一次同步调用里
    /// <c>OpenExisting</c>→读→关，淘汰只可能发生在之后的调用，映射仍被本进程持有期间段名不会失效。
    /// </para>
    /// <para>
    /// 失效原因分两类记账：<c>versionMiss</c>（版本变了 ⇒ 内容真的变了，必须重发）与
    /// <c>cropMiss</c>（版本未变、只是裁片键不同 ⇒ 同版本另一块裁片）。两者混在一起会看不清
    /// “到底是重算还是没缓存住”。
    /// </para>
    /// </summary>
    private static MemoryMappedFile? PublishBackdrop(
        in SurfaceBackdropKey key, Action<byte[]> fill, out string name,
        out SurfaceBackdropPublishReason reason)
    {
        name = string.Empty;
        reason = SurfaceBackdropPublishReason.None;
        var version = key.Version;
        var width = key.WidthPx;
        var height = key.HeightPx;
        int length;
        try
        {
            length = checked(width * height * UiBackend.SurfacePixelFormat.BytesPerPixel);
        }
        catch (OverflowException)
        {
            reason = SurfaceBackdropPublishReason.SizeInvalid;
            return null;
        }

        if (_backdropSections.TryGet(key, out var cached))
        {
            name = cached!.Name;
            Interlocked.Increment(ref _reusedSections);
            LogTexturePublish(width, height);
            return null;
        }

        // 未命中先定性：同版本还有别的条目 ⇒ 是裁片键不同；一个同版本条目都没有 ⇒ 版本变了。
        if (_backdropSections.AnyKey(candidate => candidate.Version == version))
        {
            Interlocked.Increment(ref _cropMisses);
            Interlocked.Increment(ref _totalCropMisses);
        }
        else
        {
            Interlocked.Increment(ref _versionMisses);
            Interlocked.Increment(ref _totalVersionMisses);
        }

        var rgba = RentBackdropBuffer(length);
        try
        {
            fill(rgba);
        }
        catch
        {
            // 像素搬运失败（位图/视图 → RGBA）：与「命名段没建起来」分开归因。
            reason = SurfaceBackdropPublishReason.CopyFailed;
            return null;
        }

        // 建段即计入常驻字节；收编失败（装不下）由池扣账并转为一次性段。
        var section = _backdropSections.CreateDetached(length, out _);
        if (section is null)
        {
            reason = SurfaceBackdropPublishReason.WriteFailed;
            return null;
        }

        try
        {
            using var view = section.Mapping!.CreateViewAccessor(0, length, MemoryMappedFileAccess.Write);
            view.WriteArray(0, rgba, 0, length);
        }
        catch
        {
            // 半成品段：先扣账再释放映射，不留「已计费但不在池内」的孤儿。
            _backdropSections.Abandon(section);
            section.DisposeMapping();
            reason = SurfaceBackdropPublishReason.WriteFailed;
            return null;
        }

        Interlocked.Increment(ref _publishedSections);
        Interlocked.Add(ref _copiedBytes, length);
        Interlocked.Increment(ref _totalBackdropCreated);
        Interlocked.Add(ref _totalBackdropBytes, length);

        name = section.Name;
        if (_backdropSections.TryAdmit(key, section))
        {
            LogTexturePublish(width, height);
            return null;
        }

        // 腾不出槽位（容量+字节预算都满足不了）⇒ 本次用一次性映射（调用方释放）。
        var oneShot = section.Mapping;
        section.Mapping = null;
        LogTexturePublish(width, height);
        return oneShot;
    }

    /// <summary>
    /// 按**面积分桶**池化像素缓冲（上界 8 个桶；超界只淘汰最大的一块，不整池清零）。
    /// <para>桶 = 面积向上取 2 的幂，返回缓冲长度 ≥ <paramref name="length"/>。
    /// 只要求「装得下」：写入侧（<c>ReadBitmapRgba</c> / <c>CopyToRgba</c> / <c>WriteArray(count: length)</c>）
    /// 一律只碰前 <paramref name="length"/> 字节，多出来的尾部不会被读进命名段。</para>
    /// <para>淘汰策略：旧实现「满 8 组整池清零」会让同帧后续卡重新分配（帧内命中率≈0，<c>allocKB</c>/<c>gc2</c> 的直接来源）；
    /// 这里只丢最大的一块，小/中桶的工作集得以跨卡跨帧存活。</para>
    /// </summary>
    private static byte[] RentBackdropBuffer(int length)
    {
        var bucketLength = BackdropBufferBucket(length);
        if (_backdropBuffers.TryGetValue(bucketLength, out var buffer)) return buffer;

        if (_backdropBuffers.Count >= BackdropBufferLimit)
        {
            var largestKey = 0;
            foreach (var pair in _backdropBuffers)
            {
                if (pair.Key > largestKey) largestKey = pair.Key;
            }

            if (largestKey > 0) _backdropBuffers.Remove(largestKey);
        }

        buffer = new byte[bucketLength];
        _backdropBuffers[bucketLength] = buffer;
        return buffer;
    }

    /// <summary>桶字节数 = 面积向上取 2 的幂 × 每像素字节（最小 1 像素）；溢出 <see cref="int"/> ⇒ 原长度（一次性）。</summary>
    private static int BackdropBufferBucket(int length)
    {
        var pixels = (long)length / UiBackend.SurfacePixelFormat.BytesPerPixel;
        var bucketPixels = 1L;
        while (bucketPixels < pixels) bucketPixels <<= 1;

        var bucketLength = bucketPixels * UiBackend.SurfacePixelFormat.BytesPerPixel;
        return bucketLength > int.MaxValue ? length : (int)bucketLength;
    }

    /// <summary>单卡路径：池容量拒绝（回落引擎自建段）的累计次数。</summary>
    private static long _singleCardSectionPoolRejections;

    /// <summary>单卡路径：建段失败（非容量问题）的累计次数。</summary>
    private static long _singleCardSectionCreateFailures;

    private static long _loggedSingleCardPoolRejections;
    private static long _loggedSingleCardCreateFailures;

    /// <summary>单卡路径池容量拒绝累计（与建段失败分开：两者修法相反）。</summary>
    public static long SingleCardSectionPoolRejections =>
        Interlocked.Read(ref _singleCardSectionPoolRejections);

    /// <summary>单卡路径建段失败累计（非容量问题）。</summary>
    public static long SingleCardSectionCreateFailures =>
        Interlocked.Read(ref _singleCardSectionCreateFailures);

    /// <summary>
    /// 形状集合变化时的唯一预算账：这一刻预算多少、由哪些形状/卡数/来源推出、淘汰了多少旧段（形状签名类别）。
    /// 预算本身是派生量（<see cref="SharedSectionPool{TKey}.ByteBudget"/> 只读），所以这条账可复算。
    /// </summary>
    private static void LogPoolBudget(ShapeBudgetChange change)
    {
        var snapshot = _frameSections.ShapeSnapshot();
        var hasBatch = false;
        var hasSingle = false;
        foreach (var shape in snapshot)
        {
            if ((shape.Sources & SectionRegistrationSource.Batch) != 0) hasBatch = true;
            if ((shape.Sources & SectionRegistrationSource.SingleCard) != 0) hasSingle = true;
        }

        var shapes = snapshot
            .Select(shape => new
            {
                frameMiB = shape.ShapeBytes / (1024.0 * 1024.0),
                cards = shape.Cards,
                // 来源按集合报（batch / single-card / batch+single-card），不硬塞成单值枚举。
                sources = shape.Sources.ToString(),
            })
            .ToArray();
        // 形状签名 = **结构事实**：容量档（是否顶到硬顶）+ 哪条登记路径在位（批量 / 单卡）。
        // 测量值（demand/budget 整数、形状条目数、代次、淘汰量）一律不进签名——它们每拍都在动，
        // 进了签名等于每拍必发，闸退化为直通（本份日志 136 行/22s 即该形态）；预算/代次/淘汰量仍由落盘行承载。
        var budgetShape = (change.BudgetBytes >= FrameWorkSet.PoolHardCeilingBytes ? "at-hard" : "under-hard")
                          + "|batch=" + (hasBatch ? "1" : "0")
                          + "|single=" + (hasSingle ? "1" : "0");
        // 形状集合身份已并入上面的结构签名（不枚举条目、不含量值）：条目数属测量值。
        //
        // 已完成：签名不再拼接逐条目 cards/sources。
        // 形状签名类别（SurfaceLogEmission.ShapeBudgets 逐键声明心跳）；不再用「必发」类别每拍一行。
        SurfaceLogEmission.EmitOnShape(
            SurfaceLogEmission.PoolBudgetKey,
            null,
            budgetShape,
            static (source, windowMs, suppressed) => SurfaceCompatLog.Log("surface.log.suppressed", new
            {
                window = "global",
                source,
                windowMs,
                suppressed,
            }),
            _ => SurfaceCompatLog.Log("engine.pool.budget", new
            {
                generation = change.Generation,
                demandMiB = change.DemandBytes / (1024 * 1024),
                budgetMiB = change.BudgetBytes / (1024 * 1024),
                hardMiB = FrameWorkSet.PoolHardCeilingBytes / (1024 * 1024),
                evictedEntries = change.EvictedEntries,
                evictedMiB = change.EvictedBytes / (1024 * 1024),
                shapes,
            }));
    }

    /// <summary>单卡路径帧段预建失败的低频可见化（窗口见 <see cref="SurfaceLogEmission.FrameSectionFallbackMs"/>）。</summary>
    private static void LogFrameSectionFallback(int width, int height, bool createFailed)
    {
        // 类别=窗口合并：载荷是「窗口内累计/增量」，不是状态变化，故不传任何绕过标志。
        SurfaceLogEmission.EmitCoalesced(
            SurfaceLogEmission.FrameSectionFallbackKey,
            SurfaceLogEmission.FrameSectionFallbackMs,
            null,
            static (source, windowMs, suppressed) => SurfaceCompatLog.Log("surface.log.suppressed", new
            {
                window = "global",
                source,
                windowMs,
                suppressed,
            }),
            _ =>
            {
                var poolRejections = Interlocked.Read(ref _singleCardSectionPoolRejections);
                var createFailures = Interlocked.Read(ref _singleCardSectionCreateFailures);
                SurfaceCompatLog.Log("engine.frame-section.fallback", new
                {
                    cause = createFailed ? "create-failed" : "over-capacity",
                    poolRejections = poolRejections - Interlocked.Exchange(ref _loggedSingleCardPoolRejections, poolRejections),
                    createFailures = createFailures - Interlocked.Exchange(ref _loggedSingleCardCreateFailures, createFailures),
                    width,
                    height,
                    budgetMiB = (_frameSections.ByteBudget ?? 0) / (1024 * 1024),
                    generation = _frameSections.Generation,
                });
            });
    }

    /// <summary>命名段创建/复用/搬运字节低频汇总（窗口见 <see cref="SurfaceLogEmission.TexturePublishMs"/>）。</summary>
    private static void LogTexturePublish(int width, int height)
    {
        // 四步编排（判定 → 取折叠数 → 折叠行 → 汇总行）由声明层一次完成；类别=窗口合并（载荷为窗口内取差值后的增量）。
        SurfaceLogEmission.EmitCoalesced(
            SurfaceLogEmission.TexturePublishKey,
            SurfaceLogEmission.TexturePublishMs,
            null,
            static (source, windowMs, suppressed) => SurfaceCompatLog.Log("surface.log.suppressed", new
            {
                window = "global",
                source,
                windowMs,
                suppressed,
            }),
            _ => SurfaceCompatLog.Log("engine.texture.publish", new
            {
                created = Interlocked.Exchange(ref _publishedSections, 0),
                reused = Interlocked.Exchange(ref _reusedSections, 0),
                copiedBytes = Interlocked.Exchange(ref _copiedBytes, 0),
                // 失效原因分开记：versionMiss=版本变了（真该重发）/ cropMiss=同版本换了裁片键（缓存没覆盖住）。
                versionMiss = Interlocked.Exchange(ref _versionMisses, 0),
                cropMiss = Interlocked.Exchange(ref _cropMisses, 0),
                width,
                height,
                cached = _backdropSections.Count,
            }));
    }

    private static bool IsTextureSizeValid(int width, int height)
        => SurfaceFrameContract.IsValidDimension(width) && SurfaceFrameContract.IsValidDimension(height);

    /// <summary>把位图整张读成 RGBA（BGRA → RGBA，直通），写入调用方提供的池化缓冲。</summary>
    private static void ReadBitmapRgba(System.Drawing.Bitmap bitmap, int width, int height, byte[] rgba)
    {
        var data = bitmap.LockBits(
            new System.Drawing.Rectangle(0, 0, width, height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                var target = y * row.Length;
                for (var x = 0; x < row.Length; x += 4)
                {
                    rgba[target + x] = row[x + 2];
                    rgba[target + x + 1] = row[x + 1];
                    rgba[target + x + 2] = row[x];
                    rgba[target + x + 3] = row[x + 3];
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static byte[]? ReadPixels(string name)
    {
        using var mapping = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
        using var view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        view.Read(0, out SurfaceFrameHeader header);
        if (!SurfaceFrameContract.TryReadFrameHeader(header, -1, out var length))
        {
            return null;
        }

        var pixels = new byte[length];
        view.ReadArray(SurfaceFrameContract.HeaderSize, pixels, 0, pixels.Length);
        return pixels;
    }

    private static string ReadPixelsShm(JsonElement root)
    {
        if (!root.TryGetProperty("pixels", out var pixels) || pixels.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        return GetString(pixels, "shm");
    }

    private static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;

    private static int GetInt(JsonElement element, string name, int fallback)
        => element.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : fallback;

    /// <summary>
    /// 读协议 <c>engine</c> 段（引擎健康真源的线格式投影）。
    /// <para>缺该段或没有布尔 <c>usable</c> ⇒ null：框架必须把"没拿到自报"当成未验证，不得推断可用。</para>
    /// </summary>
    private static EngineSelfReport? ReadEngine(JsonElement root)
    {
        if (!root.TryGetProperty("engine", out var engine) || engine.ValueKind != JsonValueKind.Object) return null;
        if (!engine.TryGetProperty("usable", out var usable)
            || usable.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return null;
        }

        return new EngineSelfReport(
            usable.GetBoolean(),
            GetString(engine, "state"),
            GetString(engine, "kind"),
            GetString(engine, "stage"),
            GetString(engine, "scope"),
            GetString(engine, "retryClass"),
            engine.TryGetProperty("fatalToDevice", out var fatal) && fatal.ValueKind == JsonValueKind.True,
            GetInt(engine, "backoffLevel", 0),
            GetInt(engine, "nextRetryMs", 0));
    }

    [ThreadStatic] private static List<SurfaceDegradation>? _pendingDegradations;
    private static long _unmappedDegradationCodes;
    private static long _unclaimedDegradations;

    /// <summary>
    /// 读协议 <c>degradations[]</c> 段（增量字段；缺段 ⇒ 空集）。
    /// <para>只做「线格式 → <see cref="SurfaceDegradationSet"/>」；与 <see cref="ReadEngine"/> 无共享状态，健康判断仍归引擎自报。</para>
    /// <para>码走 <see cref="SurfaceReasonCode.TryParse"/>；未入词表的码不丢、不抛，落 <see cref="SurfaceReason.Unspecified"/> 且原文进 Detail，
    /// 另计 <see cref="UnmappedDegradationCodes"/>，用于读出「词表落后了多少」。</para>
    /// </summary>
    private static SurfaceDegradationSet ReadDegradations(JsonElement owner)
    {
        if (!owner.TryGetProperty("degradations", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return SurfaceDegradationSet.Empty;
        }

        var items = new List<SurfaceDegradation>();
        foreach (var node in list.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object) continue;
            var kind = GetString(node, "kind").Trim();
            if (kind.Length > 0 && !SurfaceReasonCode.TryParse(kind, out _))
            {
                Interlocked.Increment(ref _unmappedDegradationCodes);
            }

            items.Add(SurfaceDegradation.FromParts(
                kind,
                GetString(node, "detail"),
                StageOfFault(GetString(node, "stage")),
                SurfaceDegradationScope.Frame));
        }

        var set = SurfaceDegradationSet.From(items);
        if (set.Count > 0)
        {
            var buffer = _pendingDegradations ??= new List<SurfaceDegradation>(set.Count);
            foreach (var item in set) buffer.Add(item);
        }

        return set;
    }

    /// <summary>
    /// 取走本线程最近一次引擎调用解析出的降级（取后清空）。
    /// <para>成功与失败路径都会入账：失败帧没有 <see cref="EngineSurfaceFrame"/> 可挂，但仍要进快照。</para>
    /// </summary>
    public static SurfaceDegradationSet TakeDegradations()
    {
        var buffer = _pendingDegradations;
        _pendingDegradations = null;
        return buffer is { Count: > 0 } ? SurfaceDegradationSet.From(buffer) : SurfaceDegradationSet.Empty;
    }

    /// <summary>认不出的引擎降级码累计条数（词表滞后的直接读数；只增不清）。</summary>
    public static long UnmappedDegradationCodes => Interlocked.Read(ref _unmappedDegradationCodes);

    /// <summary>本线程「已解析但无人取走、随重置丢弃」的降级累计条数（只增不清；稳态应为 0）。</summary>
    public static long UnclaimedDegradations => Interlocked.Read(ref _unclaimedDegradations);

    /// <summary>
    /// 调用入口重置线程暂存。上一批没被 <see cref="TakeDegradations"/> 取走时**不许静默蒸发**：
    /// 折成一条 <see cref="SurfaceReason.Unspecified"/> 降级留在新暂存里（下一次取走时随帧进快照），并计数。
    /// <para>折成一条而不是原样续存：续存会把旧帧的降级记到新帧头上，且无人取走时条数只增不减；
    /// 折账后暂存上界恒为「本次调用条数 + 至多一条 loss 记录」。</para>
    /// <para>嵌套调用：本类内部不递归调用，组合器对每次引擎调用都紧跟一次取走；
    /// 若将来出现「调用内再进调用」，这里会把外层未取走的降级记成 loss，而不是被内层静默清掉。</para>
    /// </summary>
    private static void ResetPendingDegradations()
    {
        var abandoned = _pendingDegradations;
        _pendingDegradations = null;
        if (abandoned is not { Count: > 0 }) return;

        Interlocked.Add(ref _unclaimedDegradations, abandoned.Count);
        var head = abandoned[0];
        var detail = string.Concat(
            "unclaimed ", abandoned.Count.ToString(CultureInfo.InvariantCulture),
            " (dropped at reset), first=", head.Code.Text,
            head.Subject.Length == 0 ? string.Empty : "@" + head.Subject);
        _pendingDegradations = new List<SurfaceDegradation>(1)
        {
            SurfaceDegradation.Create(
                SurfaceReason.Unspecified, SurfaceDegradationStage.Transport,
                SurfaceDegradationScope.Frame, detail: detail),
        };
    }

    /// <summary>引擎故障阶段 → 框架降级阶段（纯投影，不做健康判断）。</summary>
    private static SurfaceDegradationStage StageOfFault(string stage) => stage switch
    {
        "Publish" => SurfaceDegradationStage.Publish,
        "Transport" => SurfaceDegradationStage.Transport,
        "Preflight" => SurfaceDegradationStage.Compose,
        "Device" or "Shader" or "PostProcess" or "Target" or "Backdrop"
            or "Draw" or "Submit" or "Readback" or "Probe" or "None" => SurfaceDegradationStage.Engine,
        _ => SurfaceDegradationStage.Unknown,
    };

    private static float GetFloat(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.TryGetSingle(out var parsed) ? parsed : 0f;

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var builder = new StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                default:
                    if (ch < 0x20)
                    {
                        builder.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        return builder.ToString();
    }
}

/// <summary>
/// 引擎失败原因串的**线格式语法与唯一解析点**：<c>分类码[|明细]…</c>（生产方 = <c>EngineSurfaceBridge.ComposeFailureReason</c>）。
/// <para><b>为什么必须有它</b>：桥把「状态分类」与「更具体的节奏/故障明细」拼成复合串
/// （<c>frame-not-ready|frame-warming</c>）。此前读侧一律对**整串**做等值比较，
/// 于是 <c>IsTransient("frame-not-ready|frame-warming")</c> 为 false：warming 被吞掉、整条记成拒绝，
/// 帧内短路永不触发、同批卡逐张打引擎（E1）。</para>
/// <para><b>判据口径（按段解析，不是给某个词加特例）</b>：只要**任一段**是瞬态词，本帧就是瞬态。
/// 顺序无关——分类码恒在第一段、明细在后，判据不依赖拼接顺序。
/// 「瞬态词集合」仍是契约层 <see cref="SurfaceFrameStatusVocabulary.IsTransient"/> 的单一事实源，
/// 本类只是把该判据**逐段**应用，不另立第二张表。</para>
/// <para>取消同理：<see cref="IsCanceled"/> 按段判定，避免 <c>…|canceled</c> 这类形态再次被整串等值漏掉。</para>
/// </summary>
public static class SurfaceFrameReasonLine
{
    /// <summary>分段符（桥的拼接点与读侧的唯一约定）。</summary>
    public const char SegmentSeparator = '|';

    /// <summary>任一段是瞬态词 ⇒ 本帧是节奏问题（下一拍再来），不是故障。</summary>
    public static bool IsTransient(string? reason)
    {
        if (string.IsNullOrEmpty(reason)) return false;
        var start = 0;
        while (true)
        {
            var at = reason.IndexOf(SegmentSeparator, start);
            var end = at < 0 ? reason.Length : at;
            if (SurfaceFrameStatusVocabulary.IsTransient(reason.Substring(start, end - start))) return true;
            if (at < 0) return false;
            start = at + 1;
        }
    }

    /// <summary>任一段等于 <paramref name="code"/>（受控词比较；大小写敏感，词表本身小写）。</summary>
    public static bool Matches(string? reason, string code)
    {
        if (string.IsNullOrEmpty(reason) || string.IsNullOrEmpty(code)) return false;
        var start = 0;
        while (true)
        {
            var at = reason.IndexOf(SegmentSeparator, start);
            var end = at < 0 ? reason.Length : at;
            if (end - start == code.Length && reason.AsSpan(start, end - start).SequenceEqual(code))
            {
                return true;
            }

            if (at < 0) return false;
            start = at + 1;
        }
    }

    /// <summary>是否被外部取消（按段判定；取消同属瞬态，但不得触发 CPU 回退）。</summary>
    public static bool IsCanceled(string? reason) => Matches(reason, SurfaceFrameStatusVocabulary.Canceled);
}
