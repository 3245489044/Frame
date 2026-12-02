#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.Json;
using System.Threading;
using MathematicalAlgorithms.Surface;
using Modules.Frameworks.FrameLink.Bridge;
using Modules.Hardware.Graphics;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint.Engine;

/// <summary>
/// 批量渲染入口（**新增路径**，不改单卡 <see cref="TryRender"/> 语义）。
/// <para>
/// 一次调用 = 一份 items 命名段（卡间按 <c>itemsOffset</c> 分片）+ 一份 JSON + 一次跨 ALC 调用。
/// 每卡结果独立：某卡失败只回填该卡的 reason，不拖垮同批其余卡。
/// </para>
/// <para>
/// 命名段复用（本文件是唯一归属）：items 段按**条目数**池化、输出帧段按 <c>(w,h,槽位)</c> 预建，
/// 命中时只重写内容、不 <c>CreateNew</c>；两池都有上界，超出淘汰最久未用的空闲段。
/// </para>
/// <para>
/// **收益边界（必须随代码一起读）**：<c>20→1</c> 的调用合并只在「一次调用能装下多卡」时成立；
/// 分层累加器生效时卡 N 的裁片依赖卡 N−1 的面，只能逐卡调用，此时只剩「段复用」收益，调用次数仍是 20。
/// </para>
/// <para>
/// **“零新建”的前提（不是无条件结论）**：只有当**每帧卡数、每卡尺寸、每卡条目总数都不变**时，
/// 两池才全命中、稳态 CreateNew 才是 0。任一项变化都会各触发一次 CreateNew：
/// 卡数变化 ⇒ 新槽位（<c>(w,h,slot)</c> 未命中）；尺寸变化 ⇒ 新 <c>(w,h)</c>；
/// 条目数变化 ⇒ 新 items 键。之后再回稳态仍为 0。若这三项每帧都变，池退化为一帧一建，
/// 此时唯一还剩的保证是“有界、不泄漏”。单卡（分层开）路径用的是同一套池，前提相同。
/// </para>
/// </summary>
public static partial class EngineSurfaceBridge
{
    /// <summary>单批最多卡片数（超出按条目预算拆批，保证每帧 1–3 次调用而非逐卡）。</summary>
    private const int MaxBatchCards = SurfaceFrameContract.MaxBatchCards;

    /// <summary>小段池上界（items 段；条目数级，与像素工作集无关）。</summary>
    private const int SectionPoolCapacity = 96;

    /// <summary>单卡路径的输出帧段槽位（与批量槽位 0..N−1 不重叠，避免两路互相挤段）。</summary>
    private const int SingleFrameSlot = -1;

    private static long _batchCalls;
    private static long _batchCards;
    private static long _batchCardFailures;
    private static long _lastBatchLogMs;
    private static long _loggedBatchCalls;
    private static long _loggedBatchCards;
    private static long _loggedCardFailures;
    private static long _loggedItemsCreated;
    private static long _loggedItemsReused;
    private static long _loggedFrameCreated;
    private static long _loggedFrameReused;
    private static long _loggedPairReassigned;
    private static long _loggedPairPending;
    private static long _loggedPairDuplicates;

    private static long _pairReassigned;
    private static long _pairPending;
    private static long _pairDuplicates;

    /// <summary>池预算拒绝而回落到引擎自建段的累计卡数（可见降级；口径见 <see cref="FrameWorkSet"/>）。</summary>
    private static long _frameSectionFallbacks;

    /// <summary>最近一帧回落到自建段的卡数（按帧聚合的那条日志用它）。</summary>
    private static long _lastFrameSectionFallbacks;

    private static long _loggedFrameSectionFallbacks;

    /// <summary>最近一批的形状（单帧最大字节 / 卡数 / 池需求）：供低频汇总报需求与硬顶。</summary>
    private static long _lastBatchFrameBytes;
    private static long _lastBatchCards;
    private static long _lastPoolDemandBytes;

    /// <summary>回落成因 1：**池容量拒绝**（预算装不下，failure 为空）。修法是扩池或降卡数。</summary>
    private static long _frameSectionPoolRejections;

    /// <summary>回落成因 2：**建段失败**（failure 非空：系统资源/权限等）。修法是查创建错误，不是扩池。</summary>
    private static long _frameSectionCreateFailures;

    private static long _loggedFrameSectionPoolRejections;
    private static long _loggedFrameSectionCreateFailures;

    /// <summary>池容量拒绝的累计卡数（与 <see cref="FrameSectionFallbacks"/> 分开，两者修法相反）。</summary>
    public static long FrameSectionPoolRejections => Interlocked.Read(ref _frameSectionPoolRejections);

    /// <summary>建段失败的累计卡数（非容量问题）。</summary>
    public static long FrameSectionCreateFailures => Interlocked.Read(ref _frameSectionCreateFailures);

    /// <summary>累计回落卡数（诊断/验收：稳态期望 0；4K/更多卡时可见）。</summary>
    public static long FrameSectionFallbacks => Interlocked.Read(ref _frameSectionFallbacks);

    /// <summary>按 token 改派到正确卡片的帧数（改前这些帧会被错卡取走）。</summary>
    public static long PairReassigned => Interlocked.Read(ref _pairReassigned);

    /// <summary>本批没有拿到自己那一帧的卡数（瞬态未就绪，由调用方退 CPU，绝不错卡）。</summary>
    public static long PairPending => Interlocked.Read(ref _pairPending);

    /// <summary>批量入口调用次数（诊断/验收：分层关时应 ≈ 帧数）。</summary>
    public static long BatchCalls => Interlocked.Read(ref _batchCalls);

    /// <summary>经批量入口提交的卡片总数。</summary>
    public static long BatchCards => Interlocked.Read(ref _batchCards);

    /// <summary>批量入口内单卡失败数（只降级该卡）。</summary>
    public static long BatchCardFailures => Interlocked.Read(ref _batchCardFailures);

    /// <summary>items 命名段新建次数（稳态期望 0）。</summary>
    public static long ItemsSectionsCreated => _itemsSections.Created;

    /// <summary>items 命名段复用次数。</summary>
    public static long ItemsSectionsReused => _itemsSections.Reused;

    /// <summary>输出帧命名段新建次数（稳态期望 0）。</summary>
    public static long FrameSectionsCreated => _frameSections.Created;

    /// <summary>输出帧命名段复用次数。</summary>
    public static long FrameSectionsReused => _frameSections.Reused;

    /// <summary>
    /// 批量渲染：返回与 <paramref name="requests"/> 同序的帧（失败位为 null），并逐卡给出原因。
    /// <para>调用次数 = ceil(卡数 / 单批预算)；单卡时协议仍是批量形状（为了复用命名段）。</para>
    /// </summary>
    public static EngineSurfaceFrame?[] TryRenderMany(
        Func<string, string>? port, IReadOnlyList<EngineSurfaceRequest> requests, out string[] reasons)
        => TryRenderMany(port, requests, out reasons, out _);

    /// <summary>
    /// 批量渲染，并带出引擎自报可用性（批内取首条非空自报；成功/失败都可带）。
    /// </summary>
    /// <param name="port">批量端口。</param>
    /// <param name="requests">同序多卡请求。</param>
    /// <param name="reasons">逐卡原因。</param>
    /// <param name="report">引擎自报（协议无 <c>engine</c> 段 ⇒ null）。</param>
    public static EngineSurfaceFrame?[] TryRenderMany(
        Func<string, string>? port, IReadOnlyList<EngineSurfaceRequest> requests, out string[] reasons,
        out EngineSelfReport? report)
        => TryRenderMany(port, requests, out reasons, out report, out _);

    /// <summary>
    /// 批量渲染，并带出「是否真正发起了跨边界调用」（端口健康判据的唯一输入）。
    /// <para>整批都因本地校验（条目超限）未跨边界时 <paramref name="invoked"/> = false，调用方不得据此改端口健康。</para>
    /// </summary>
    public static EngineSurfaceFrame?[] TryRenderMany(
        Func<string, string>? port, IReadOnlyList<EngineSurfaceRequest> requests, out string[] reasons,
        out EngineSelfReport? report, out bool invoked)
    {
        invoked = false;
        var count = requests?.Count ?? 0;
        var frames = new EngineSurfaceFrame?[count];
        reasons = new string[count];
        report = null;
        // 一批 = 一次交接：先清线程暂存，避免上一批（或单卡调用）的降级混进来。
        // 上一批若没人取走，重置会把它折成一条 loss 记录，不静默蒸发。
        ResetPendingDegradations();
        if (count == 0) return frames;

        Interlocked.Increment(ref _batchCalls);
        Interlocked.Add(ref _batchCards, count);

        if (port is null)
        {
            for (var i = 0; i < count; i++) reasons[i] = SurfaceReasonCode.Of(SurfaceReason.PortMissing);
            return frames;
        }

        var reports = new EngineSelfReport?[count];
        var start = 0;
        while (start < count)
        {
            var chunk = ChunkLength(requests!, start, count, reasons, out var oversized);
            if (oversized)
            {
                start++;
                continue;
            }

            RenderChunk(port, requests!, start, chunk, frames, reasons, reports, ref invoked);
            start += chunk;
        }

        for (var i = 0; i < count; i++)
        {
            if (reports[i] is not { } candidate) continue;
            report = candidate;
            break;
        }

        LogBatch(count);
        return frames;
    }

    /// <summary>
    /// items 段池（键 = 条目总数）：条目数不变即命中，稳态零 CreateNew。
    /// <para>段名沿用 DrawShmPrefix + 进程 + 序号，与本文件的一次性段共用序号源，不会撞名。</para>
    /// </summary>
    private static readonly SharedSectionPool<int> _itemsSections = new(
        () => SurfaceFrameContract.DrawShmPrefix + Environment.ProcessId + "_" + Interlocked.Increment(ref _sequence),
        SectionPoolCapacity);

    /// <summary>
    /// 输出帧段池（键 = (宽,高,批内槽位)）。条数与字节预算都取自 <see cref="FrameWorkSet"/>（与引擎侧保留表同源）；
    /// 池装不下时该卡让引擎自建段，并计入按帧聚合的 <c>frame-section-over-capacity</c>（可见降级）。
    /// </summary>
    private static readonly SharedSectionPool<(int W, int H, int Slot)> _frameSections = new(
        () => SurfaceFrameContract.FrameShmPrefix + "out_" + Environment.ProcessId + "_" + Interlocked.Increment(ref _sequence),
        FrameWorkSet.RetainedEntriesByCards(MaxBatchCards), FrameWorkSet.PoolHardCeilingBytes);

    private static int ChunkLength(
        IReadOnlyList<EngineSurfaceRequest> requests, int start, int count, string[] reasons, out bool oversized)
    {
        oversized = false;
        var items = 0;
        var length = 0;
        while (start + length < count && length < MaxBatchCards)
        {
            var itemCount = requests[start + length].Items?.Count ?? 0;
            if (itemCount > SurfaceFrameContract.MaxItems)
            {
                if (length == 0)
                {
                    reasons[start] = SurfaceReasonCode.Of(SurfaceReason.ItemOverflow);
                    oversized = true;
                    return 0;
                }

                break;
            }

            if (length > 0 && items + itemCount > SurfaceFrameContract.MaxItems) break;
            items += itemCount;
            length++;
        }

        return length;
    }

    private static void RenderChunk(
        Func<string, string> port, IReadOnlyList<EngineSurfaceRequest> requests,
        int start, int count, EngineSurfaceFrame?[] frames, string[] reasons,
        EngineSelfReport?[] reports, ref bool invoked)
    {
        var itemTotal = 0;
        var volumeTotal = 0;
        var sectionFallbacks = 0;
        var sectionPoolRejections = 0;
        var sectionCreateFailures = 0;
        var maxFrameBytes = 0L;
        for (var i = 0; i < count; i++)
        {
            itemTotal += requests[start + i].Items?.Count ?? 0;
            volumeTotal += requests[start + i].Volumes?.Count ?? 0;
            maxFrameBytes = Math.Max(maxFrameBytes, FrameWorkSet.FrameBytes(
                requests[start + i].Width, requests[start + i].Height, SurfaceFrameContract.HeaderSize));
        }

        // 预算不是「写进去的值」，而是「登记形状集合后派生出来的值」：
        // 同一形状取 max(cards)，Σ 形状字节×卡数 再与硬顶取 min。
        // 批级登记用 count 是**保守上界**（最坏情况：本批每张卡都是最大尺寸）。注意该上界使
        // demand 恒接近硬顶（实测 demandMiB = 30.088 × 26 = 782），因此它同时决定淘汰节奏；
        // 调整该口径前必须先读 ResidentBytes 实测，否则会把预算压到常驻以下造成逐帧重建。
        if (count > 0)
        {
            var change = _frameSections.RegisterShape(
                maxFrameBytes, count, FrameWorkSet.PoolHardCeilingBytes,
                SectionRegistrationSource.Batch,
                Environment.TickCount64);
            if (change.Changed) LogPoolBudget(change);
            Volatile.Write(ref _lastPoolDemandBytes, change.DemandBytes);
            Volatile.Write(ref _lastBatchFrameBytes, maxFrameBytes);
            Volatile.Write(ref _lastBatchCards, count);
        }

        var frameSequence = NextFrameSequence();
        SharedSection? itemsSection = null;
        var textureMappings = new List<MemoryMappedFile>(count);
        var volumeMappings = new List<MemoryMappedFile>(count);
        var frameSections = new SharedSection?[count];
        var volumeSections = new SharedSection?[count];
        try
        {
            var itemsShm = string.Empty;
            // 有体积时即使 0 条目也要发 items 段（同帧序号的唯一可比载体，见单卡路径同处注释）。
            if (itemTotal > 0 || volumeTotal > 0)
            {
                var itemsError = SurfaceReasonCode.Of(SurfaceReason.PixelsUnreadable);
                itemsSection = AcquireItemsSection(itemTotal);
                if (itemsSection is null || !TryWriteItems(itemsSection, requests, start, count, frameSequence, out itemsError))
                {
                    for (var i = 0; i < count; i++) reasons[start + i] = itemsError;
                    return;
                }

                itemsShm = itemsSection.Name;
            }

            var builder = new StringBuilder(320 + count * 384);
            builder.Append("{\"v\":").Append(SurfaceFrameContract.Version).Append(",\"batch\":true,\"cards\":[");
            // 逐卡 token 先算一次：既进请求，也作为回读配对键（禁事后按响应顺序认领）。
            var tokens = new string[count];
            for (var i = 0; i < count; i++)
            {
                var request = requests[start + i];
                var items = request.Items ?? Array.Empty<SurfaceDrawItem>();
                var token = FrameTokenOf(request, items);
                tokens[i] = token;

                // 背景段：按 (version,w,h) 复用（命中 ⇒ 只回名字，不新建、不换色）。
                var textureMapping = WriteTextureIfAny(request, out var textureShm, out var textureWidth, out var textureHeight,
                    out var backdropPublish);
                if (textureMapping is not null) textureMappings.Add(textureMapping);

                // 输出帧段：按 (w,h,批内槽位) 预建；建不出来就让引擎自建（退回单卡语义）。
                frameSections[i] = AcquireFrameSection(
                    request.Width, request.Height, i, SectionRegistrationSource.Batch, out var outputShm,
                    out var sectionOverCapacity, out var sectionCreateFailed);
                if (sectionOverCapacity) { sectionFallbacks++; sectionPoolRejections++; }
                if (sectionCreateFailed) { sectionFallbacks++; sectionCreateFailures++; }

                // 体积带：逐卡一条，回指整批共用的帧序号；写不出来就让该卡显式降级（available:false）。
                var volumeCount = request.Volumes?.Count ?? 0;
                var volumeShm = string.Empty;
                var volumeUnavailable = string.Empty;
                var volumeError = string.Empty;
                ulong volumeBandToken = 0UL;
                if (volumeCount > SurfaceVolumeBandContract.MaxVolumes)
                {
                    volumeUnavailable = SurfaceVolumeBandCodes.Overflow + ":" + volumeCount;
                }
                else if (request.Volumes is not null)
                {
                    volumeSections[i] = AcquireVolumeSection(volumeCount, out volumeError);
                    if (volumeSections[i] is null
                        || !TryWriteVolumeBand(
                            volumeSections[i]!, request.Volumes!, frameSequence, out volumeBandToken, out volumeError))
                    {
                        if (volumeSections[i] is not null)
                        {
                            _volumeSections.Return(volumeCount, volumeSections[i]!);
                            volumeSections[i] = null;
                        }

                        var oneShot = WriteVolumeBandOneShot(
                            request.Volumes!, frameSequence, out volumeShm, out volumeBandToken, out var oneShotError);
                        if (oneShot is not null)
                        {
                            volumeMappings.Add(oneShot);
                        }
                        else if (!string.IsNullOrEmpty(oneShotError))
                        {
                            volumeError = oneShotError;
                        }
                    }
                    else
                    {
                        volumeShm = volumeSections[i]!.Name;
                    }

                    // 分类码 + 实际错误（异常类型/HRESULT/Win32）原样进 reason：该卡降级，其余照画。
                    if (string.IsNullOrEmpty(volumeShm))
                    {
                        volumeUnavailable = string.IsNullOrEmpty(volumeError)
                            ? SurfaceVolumeBandCodes.Write
                            : volumeError;
                    }
                }

                var envelope = new SurfaceFrameEnvelope(
                    token, request.LightToken, request.Quality,
                    request.Width, request.Height, request.Dpi,
                    ItemOffsetOf(requests, start, i), items.Count,
                    SurfaceFrameBand.Of(itemsShm), SurfaceFrameBand.Of(outputShm),
                    request.GlassBlurSigmaDip)
                {
                    Subject = request.Subject,
                };
                if (i > 0) builder.Append(',');
                builder.Append('{');
                AppendCardEnvelope(builder, envelope, batchCard: true);

                AppendBackdropField(builder, request, textureShm, textureWidth, textureHeight, backdropPublish);
                AppendVolumeBandField(
                    builder, volumeShm, volumeCount, frameSequence, volumeBandToken, volumeUnavailable);
                AppendBudgetField(builder, request.Budget);
                AppendLightField(builder, request.Light);
                builder.Append('}');
            }

            builder.Append("]}");

            // 按帧聚合（一条/帧，带本帧回落卡数），不逐卡写日志；累计值进低频汇总。
            if (sectionFallbacks > 0)
            {
                Interlocked.Add(ref _frameSectionFallbacks, sectionFallbacks);
                Volatile.Write(ref _lastFrameSectionFallbacks, sectionFallbacks);
            }
            if (sectionPoolRejections > 0) Interlocked.Add(ref _frameSectionPoolRejections, sectionPoolRejections);
            if (sectionCreateFailures > 0) Interlocked.Add(ref _frameSectionCreateFailures, sectionCreateFailures);

            string? response;
            var submitStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                invoked = true;
                response = port(builder.ToString());
            }
            catch (OperationCanceledException)
            {
                // 取消不是传输故障：原样上抛（帧泵按「未完成」记账）。
                throw;
            }
            catch (Exception ex)
            {
                var reason = SurfaceReasonCode.Of(SurfaceReason.PortCallException) + ":" + ex.GetType().Name;
                for (var i = 0; i < count; i++) reasons[start + i] = reason;
                Interlocked.Add(ref _batchCardFailures, count);
                return;
            }
            finally
            {
                SurfaceFrameStageAccount.RecordSubmit(
                    count > 0 ? requests[start].WindowId : string.Empty,
                    (System.Diagnostics.Stopwatch.GetTimestamp() - submitStarted) * 1000d
                    / System.Diagnostics.Stopwatch.Frequency);
            }

            ParseBatchResponse(response, requests, start, count, frameSections, tokens, frames, reasons, reports);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 此处只剩批级失败（items 段写入 / 协议整体不可解析等），逐卡异常已在 ParseBatchResponse 内就地归因。
            var reason = SurfaceReasonCode.Of(SurfaceReason.ResponseParseError) + ":" + ex.GetType().Name;
            var failed = 0;
            for (var i = 0; i < count; i++)
            {
                if (!string.IsNullOrEmpty(reasons[start + i])) continue;
                reasons[start + i] = reason;
                failed++;
            }

            if (failed > 0) Interlocked.Add(ref _batchCardFailures, failed);
        }
        finally
        {
            if (itemsSection is not null) _itemsSections.Return(itemTotal, itemsSection);
            for (var i = 0; i < count; i++)
            {
                var section = frameSections[i];
                if (section is not null)
                {
                    _frameSections.Return(
                        (requests[start + i].Width, requests[start + i].Height, i), section);
                }

                var volumeSection = volumeSections[i];
                if (volumeSection is not null)
                {
                    _volumeSections.Return(
                        requests[start + i].Volumes?.Count ?? 0, volumeSection);
                }
            }

            foreach (var mapping in textureMappings) mapping.Dispose();
            foreach (var mapping in volumeMappings) mapping.Dispose();
        }
    }

    private static int ItemOffsetOf(IReadOnlyList<EngineSurfaceRequest> requests, int start, int index)
    {
        var offset = 0;
        for (var i = 0; i < index; i++) offset += requests[start + i].Items?.Count ?? 0;
        return offset;
    }

    private static void ParseBatchResponse(
        string? response, IReadOnlyList<EngineSurfaceRequest> requests, int start, int count,
        SharedSection?[] sections, string[] tokens, EngineSurfaceFrame?[] frames, string[] reasons,
        EngineSelfReport?[] reports)
    {
        if (!SurfaceFrameStageAccount.Enabled)
        {
            ParseBatchResponseCore(response, requests, start, count, sections, tokens, frames, reasons, reports);
            return;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            ParseBatchResponseCore(response, requests, start, count, sections, tokens, frames, reasons, reports);
        }
        finally
        {
            SurfaceFrameStageAccount.RecordReadback(
                count > 0 ? requests[start].WindowId : string.Empty,
                (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000d
                / System.Diagnostics.Stopwatch.Frequency);
        }
    }

    private static void ParseBatchResponseCore(
        string? response, IReadOnlyList<EngineSurfaceRequest> requests, int start, int count,
        SharedSection?[] sections, string[] tokens, EngineSurfaceFrame?[] frames, string[] reasons,
        EngineSelfReport?[] reports)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            for (var i = 0; i < count; i++) reasons[start + i] = SurfaceReasonCode.Of(SurfaceReason.PortEmpty);
            Interlocked.Add(ref _batchCardFailures, count);
            return;
        }

        using var document = JsonDocument.Parse(response);
        if (!document.RootElement.TryGetProperty("cards", out var cards)
            || cards.ValueKind != JsonValueKind.Array)
        {
            for (var i = 0; i < count; i++) reasons[start + i] = SurfaceReasonCode.Of(SurfaceReason.ResponseParseError);
            Interlocked.Add(ref _batchCardFailures, count);
            return;
        }

        var index = 0;
        foreach (var card in cards.EnumerateArray())
        {
            if (index >= count) break;
            var cardIndex = start + index;
            try
            {
                // reports 与 frames/reasons 一样按整批索引写入：index 是块内序号，cardIndex 才是全局槽位。
                // 传 index 会在多分块时让后一块的报告覆盖前一块（reports[start..] 被写进 reports[0..]）。
                ParseCard(card, requests[start + index], sections[index], frames, reasons, cardIndex, reports, cardIndex);
            }
            catch (Exception ex)
            {
                // 逐卡异常边界（契约：失败按卡归因）：读回/解码一张卡抛异常（如 OpenExisting 的
                // FileNotFoundException）只把该卡记失败，不得让整批其余卡被同一 reason 连坐。
                // 该卡 frames 保持 null ⇒ 调用方按既有语义逐卡 CPU 回退。
                reasons[cardIndex] = SurfaceReasonCode.Of(SurfaceReason.ResponseParseError) + ":" + ex.GetType().Name;
                Interlocked.Increment(ref _batchCardFailures);
            }

            index++;
        }

        // 响应少卡：缺的那几张显式记账（不整批失败，也不静默当成功）。
        for (; index < count; index++)
        {
            reasons[start + index] = SurfaceFramePairing.BatchCardMissingReason;
            Interlocked.Increment(ref _batchCardFailures);
        }

        // 配对语义单源 = SurfaceFramePairing（与帧泵单卡/批量共用同一实现），本处只做进程级计数。
        // owner（subject）在册时按 owner 认领；全空时走原来的 token 判等，避免任何额外分配。
        string[]? subjects = null;
        for (var i = 0; i < count; i++)
        {
            var subject = requests[start + i].Subject;
            if (string.IsNullOrEmpty(subject)) continue;
            subjects ??= new string[count];
            subjects[i] = subject;
        }

        var pair = subjects is null
            ? SurfaceFramePairing.PairBatch(tokens, frames, reasons, start, count)
            : SurfaceFramePairing.PairBatch(tokens, subjects, frames, reasons, start, count);
        if (pair.Reassigned > 0) Interlocked.Add(ref _pairReassigned, pair.Reassigned);
        if (pair.Duplicates > 0) Interlocked.Add(ref _pairDuplicates, pair.Duplicates);
        if (pair.FilledFromFailure > 0) Interlocked.Add(ref _batchCardFailures, -pair.FilledFromFailure);
        if (pair.Pending > 0) Interlocked.Add(ref _pairPending, pair.Pending);
    }

    /// <summary>
    /// 像素读取**唯一实现**：段名与预建段同名 ⇒ 直接读段（省一次 OpenExisting + 视图创建），否则按名打开。
    /// <para>单卡与批量此前各写一遍同一三元条件；读侧缺值只有一个表示 = <c>null</c>，由调用方各自记账。</para>
    /// </summary>
    private static byte[]? ReadPixelsOf(string pixelsShm, SharedSection? section)
        => section is not null && string.Equals(pixelsShm, section.Name, StringComparison.Ordinal)
            ? ReadPixelsFromSection(section)
            : ReadPixels(pixelsShm);

    private static void ParseCard(
        JsonElement cardElement, EngineSurfaceRequest request, SharedSection? section,
        EngineSurfaceFrame?[] frames, string[] reasons, int index,
        EngineSelfReport?[] reports, int reportIndex)
    {
        // 响应头判据与单卡同一实现（FrameResponseReader）：两处各写一遍会让同一响应在两条路径得出不同结论。
        var card = FrameResponseReader.ReadCard(cardElement);
        reports[reportIndex] = ToSelfReport(card.Engine);
        var degradations = ToDegradations(card.Degradations);
        if (!card.Accepted)
        {
            // 与单卡同一归因口径：分类码 + 明细都保留。
            reasons[index] = card.FailureReason;
            Interlocked.Increment(ref _batchCardFailures);
            return;
        }

        byte[]? rgba = ReadPixelsOf(card.PixelsShm, section);

        if (rgba is null)
        {
            // 读侧缺值只有一个表示：null（长度 0 已由契约头校验判死，不再做第二道判据）。
            reasons[index] = SurfaceReasonCode.Of(SurfaceReason.PixelsUnreadable);
            Interlocked.Increment(ref _batchCardFailures);
            return;
        }

        frames[index] = ComposeFrame(card, request, rgba, degradations);
        SurfaceFrameStageAccount.RecordCopyBytes(request.WindowId, rgba.Length);
    }

    private static SharedSection? AcquireItemsSection(int itemCount)
    {
        if (_itemsSections.TryRent(itemCount, out var pooled)) return pooled;
        var length = SurfaceFrameContract.HeaderSize + itemCount * SurfaceFrameContract.ItemSize;
        return _itemsSections.TryCreateLeased(length, out _);
    }

    private static SharedSection? AcquireFrameSection(
        int width, int height, int slot, SectionRegistrationSource source,
        out string name, out bool overCapacity, out bool createFailed)
    {
        name = string.Empty;
        overCapacity = false;
        createFailed = false;
        if (!SurfaceFrameContract.IsValidDimension(width) || !SurfaceFrameContract.IsValidDimension(height))
        {
            return null;
        }

        // 每个实际出现的形状都登记一次（同形状取 max(cards)；批内混合尺寸时小形状也不会被误淘汰）。
        var shapeBytes = FrameWorkSet.FrameBytes(width, height, SurfaceFrameContract.HeaderSize);
        var shapeChange = _frameSections.RegisterShape(
            shapeBytes, 1, FrameWorkSet.PoolHardCeilingBytes, source, Environment.TickCount64);
        if (shapeChange.Changed) LogPoolBudget(shapeChange);

        var key = (width, height, slot);
        if (_frameSections.TryRent(key, out var pooled))
        {
            name = pooled!.Name;
            return pooled;
        }

        // 常驻预算：池内先淘汰最久未用，装不下就让引擎自建（退回单卡语义，不影响正确性）。
        // 预算拒绝是**可见降级**：调用方按帧聚合成一条 frame-section-over-capacity（带本帧回落卡数），不逐卡刷。
        var length = SurfaceFrameContract.HeaderSize + width * height * UiBackend.SurfacePixelFormat.BytesPerPixel;
        // 给新段打形状：形状退出登记集合后，池在归还/取用时会释放它，不再长期常驻。
        var created = _frameSections.TryCreateLeased(length, length, out var failure);
        if (created is null)
        {
            // 成因必须分开记账：容量拒绝（failure 空）该扩池/降卡数；建段失败（failure 非空）该查创建错误。
            overCapacity = string.IsNullOrEmpty(failure);
            createFailed = !overCapacity;
            return null;
        }

        name = created.Name;
        return created;
    }

    private static bool TryWriteItems(
        SharedSection section, IReadOnlyList<EngineSurfaceRequest> requests,
        int start, int count, ulong frameSequence, out string error)
    {
        error = string.Empty;
        var total = 0;
        for (var i = 0; i < count; i++) total += requests[start + i].Items?.Count ?? 0;
        if (section.Mapping is null || section.Length < SurfaceFrameContract.HeaderSize + total * SurfaceFrameContract.ItemSize)
        {
            error = SurfaceReasonCode.Of(SurfaceReason.ItemOverflow);
            return false;
        }

        try
        {
            using var view = section.Mapping.CreateViewAccessor(0, section.Length, MemoryMappedFileAccess.Write);
            var header = new SurfaceDrawHeader
            {
                Magic = SurfaceFrameContract.DrawMagic,
                Version = SurfaceFrameContract.Version,
                ItemSize = SurfaceFrameContract.ItemSize,
                Count = total,
                Dpi = UiScale.ContractDpi,
                // 整批共用一段 ⇒ 共用一个帧序号；每卡的体积带必须回指它。
                TokenA = frameSequence,
            };
            view.Write(0, ref header);
            if (total == 0) return true;

            var buffer = ArrayPool<SurfaceDrawItem>.Shared.Rent(total);
            try
            {
                var offset = 0;
                for (var i = 0; i < count; i++)
                {
                    var items = requests[start + i].Items;
                    if (items is not { Count: > 0 }) continue;
                    for (var k = 0; k < items.Count; k++) buffer[offset + k] = items[k];
                    offset += items.Count;
                }

                view.WriteArray(SurfaceFrameContract.HeaderSize, buffer, 0, total);
                return true;
            }
            finally
            {
                ArrayPool<SurfaceDrawItem>.Shared.Return(buffer);
            }
        }
        catch (Exception ex)
        {
            error = SurfaceReasonCode.Of(SurfaceReason.PixelsUnreadable) + ":" + ex.GetType().Name;
            return false;
        }
    }

    /// <summary>单卡路径复用 items 段：只写一张卡的条目（按条目数池化，与批量入口同一张表）。</summary>
    private static bool TryWriteSingleItems(
        SharedSection section, IReadOnlyList<SurfaceDrawItem> items, ulong frameSequence, out string error)
    {
        error = string.Empty;
        var total = items.Count;
        if (section.Mapping is null
            || section.Length < SurfaceFrameContract.HeaderSize + total * SurfaceFrameContract.ItemSize)
        {
            error = SurfaceReasonCode.Of(SurfaceReason.ItemOverflow);
            return false;
        }

        try
        {
            using var view = section.Mapping.CreateViewAccessor(0, section.Length, MemoryMappedFileAccess.Write);
            var header = new SurfaceDrawHeader
            {
                Magic = SurfaceFrameContract.DrawMagic,
                Version = SurfaceFrameContract.Version,
                ItemSize = SurfaceFrameContract.ItemSize,
                Count = total,
                Dpi = UiScale.ContractDpi,
                TokenA = frameSequence,
            };
            view.Write(0, ref header);
            if (total == 0) return true;

            var buffer = ArrayPool<SurfaceDrawItem>.Shared.Rent(total);
            try
            {
                for (var i = 0; i < total; i++) buffer[i] = items[i];
                view.WriteArray(SurfaceFrameContract.HeaderSize, buffer, 0, total);
                return true;
            }
            finally
            {
                ArrayPool<SurfaceDrawItem>.Shared.Return(buffer);
            }
        }
        catch (Exception ex)
        {
            error = SurfaceReasonCode.Of(SurfaceReason.PixelsUnreadable) + ":" + ex.GetType().Name;
            return false;
        }
    }

    /// <summary>从自建输出段读像素（段由本进程持有，无需 OpenExisting）。</summary>
    private static byte[]? ReadPixelsFromSection(SharedSection section)
    {
        if (section.Mapping is null) return null;
        try
        {
            using var view = section.Mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            view.Read(0, out SurfaceFrameHeader header);
            // 池化段有上界 ⇒ 容量判据随读路径保留（外部段无容量事实，走 -1 不判）。
            if (!SurfaceFrameContract.TryReadFrameHeader(header, section.Length, out var length))
            {
                return null;
            }

            var pixels = new byte[length];
            view.ReadArray(SurfaceFrameContract.HeaderSize, pixels, 0, pixels.Length);
            return pixels;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>批量低频汇总（≥1s 一条）：调用/卡数/段新建与复用/单卡失败。计数只增不清。</summary>
    private static void LogBatch(int cards)
    {
        var now = Environment.TickCount64;
        var last = Volatile.Read(ref _lastBatchLogMs);
        if (now - last < 1000) return;
        if (Interlocked.CompareExchange(ref _lastBatchLogMs, now, last) != last) return;

        var calls = Interlocked.Read(ref _batchCalls);
        var totalCards = Interlocked.Read(ref _batchCards);
        var failures = Interlocked.Read(ref _batchCardFailures);
        var itemsCreated = _itemsSections.Created;
        var itemsReused = _itemsSections.Reused;
        var frameCreated = _frameSections.Created;
        var frameReused = _frameSections.Reused;
        var pairReassigned = Interlocked.Read(ref _pairReassigned);
        var pairPending = Interlocked.Read(ref _pairPending);
        var pairDuplicates = Interlocked.Read(ref _pairDuplicates);
        var sectionFallbacks = Interlocked.Read(ref _frameSectionFallbacks);
        var sectionPoolRejections = Interlocked.Read(ref _frameSectionPoolRejections);
        var sectionCreateFailures = Interlocked.Read(ref _frameSectionCreateFailures);

        SurfaceCompatLog.Log("engine.batch", new
        {
            calls = calls - Interlocked.Exchange(ref _loggedBatchCalls, calls),
            cards = totalCards - Interlocked.Exchange(ref _loggedBatchCards, totalCards),
            lastCards = cards,
            itemsCreated = itemsCreated - Interlocked.Exchange(ref _loggedItemsCreated, itemsCreated),
            itemsReused = itemsReused - Interlocked.Exchange(ref _loggedItemsReused, itemsReused),
            frameCreated = frameCreated - Interlocked.Exchange(ref _loggedFrameCreated, frameCreated),
            frameReused = frameReused - Interlocked.Exchange(ref _loggedFrameReused, frameReused),
            cardFailures = failures - Interlocked.Exchange(ref _loggedCardFailures, failures),
            // 回读配对读数：改派（改前错卡的帧数）/本批还没拿到自己帧的卡/同内容重复。
            pairReassigned = pairReassigned - Interlocked.Exchange(ref _loggedPairReassigned, pairReassigned),
            pairPending = pairPending - Interlocked.Exchange(ref _loggedPairPending, pairPending),
            pairDuplicates = pairDuplicates - Interlocked.Exchange(ref _loggedPairDuplicates, pairDuplicates),
            // 池预算溢出（可见降级）：本秒累计 + 最近一帧回落卡数；稳态两者都应为 0。
            sectionFallbacks = sectionFallbacks - Interlocked.Exchange(ref _loggedFrameSectionFallbacks, sectionFallbacks),
            lastSectionFallbacks = Volatile.Read(ref _lastFrameSectionFallbacks),
            // 回落按成因拆开：池容量拒绝 vs 建段失败（修法相反，不能混在 sectionFallbacks 里）。
            sectionPoolRejections = sectionPoolRejections - Interlocked.Exchange(ref _loggedFrameSectionPoolRejections, sectionPoolRejections),
            sectionCreateFailures = sectionCreateFailures - Interlocked.Exchange(ref _loggedFrameSectionCreateFailures, sectionCreateFailures),
            // 需求 vs 硬顶 vs 实际占用：4K 15 卡应读到 demand≈474.6、budget≈474.6、used≈474.6；
            // 4K 32 卡应读到 demand≈1012.5、budget≈935.75，且 sectionPoolRejections 增长。
            poolDemandMiB = Volatile.Read(ref _lastPoolDemandBytes) / (1024 * 1024),
            poolBudgetMiB = (_frameSections.ByteBudget ?? 0) / (1024 * 1024),
            poolGeneration = _frameSections.Generation,
            poolHardCeilingMiB = FrameWorkSet.PoolHardCeilingBytes / (1024 * 1024),
            poolUsedMiB = _frameSections.ResidentBytes / (1024 * 1024),
            namedDemandMiB = FrameWorkSet.NamedDemandBytes(
                Volatile.Read(ref _lastBatchFrameBytes), (int)Volatile.Read(ref _lastBatchCards)) / (1024 * 1024),
            namedHardCeilingMiB = FrameWorkSet.NamedHardCeilingBytes / (1024 * 1024),
        });
    }
}
