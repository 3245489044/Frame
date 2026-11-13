#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using MathematicalAlgorithms.Surface;
using Share.SurfacePaint.Compat;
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

    /// <summary>命名段池上界（items 段与输出帧段各一张表）。</summary>
    private const int SectionPoolCapacity = 96;

    /// <summary>输出帧段常驻内存上界：超出即淘汰最久未用（禁让命名段池变成泄漏）。</summary>
    private const long FrameSectionByteBudget = 32L * 1024 * 1024;

    /// <summary>单卡路径的输出帧段槽位（与批量槽位 0..N−1 不重叠，避免两路互相挤段）。</summary>
    private const int SingleFrameSlot = -1;

    private static long _batchCalls;
    private static long _batchCards;
    private static long _batchCardFailures;
    private static long _itemsSectionsCreated;
    private static long _itemsSectionsReused;
    private static long _frameSectionsCreated;
    private static long _frameSectionsReused;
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
    public static long ItemsSectionsCreated => Interlocked.Read(ref _itemsSectionsCreated);

    /// <summary>items 命名段复用次数。</summary>
    public static long ItemsSectionsReused => Interlocked.Read(ref _itemsSectionsReused);

    /// <summary>输出帧命名段新建次数（稳态期望 0）。</summary>
    public static long FrameSectionsCreated => Interlocked.Read(ref _frameSectionsCreated);

    /// <summary>输出帧命名段复用次数。</summary>
    public static long FrameSectionsReused => Interlocked.Read(ref _frameSectionsReused);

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
    {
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

            RenderChunk(port, requests!, start, chunk, frames, reasons, reports);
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

    /// <summary>一个命名段（items 或输出帧）；<see cref="InUse"/> 保证同一段不会被两批同时写。</summary>
    private sealed class SharedSection
    {
        internal string Name = string.Empty;
        internal MemoryMappedFile? Mapping;
        internal int Length;
        internal bool InUse;
        internal long LastUseMs;
    }

    private static readonly object _sectionGate = new();
    private static readonly Dictionary<int, SharedSection> _itemsSections = new();
    private static readonly Dictionary<(int W, int H, int Slot), SharedSection> _frameSections = new();
    private static long _frameSectionBytes;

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
        EngineSelfReport?[] reports)
    {
        var itemTotal = 0;
        var volumeTotal = 0;
        for (var i = 0; i < count; i++)
        {
            itemTotal += requests[start + i].Items?.Count ?? 0;
            volumeTotal += requests[start + i].Volumes?.Count ?? 0;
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
                var textureMapping = WriteTextureIfAny(request, out var textureShm, out var textureWidth, out var textureHeight);
                if (textureMapping is not null) textureMappings.Add(textureMapping);

                // 输出帧段：按 (w,h,批内槽位) 预建；建不出来就让引擎自建（退回单卡语义）。
                frameSections[i] = AcquireFrameSection(request.Width, request.Height, i, out var outputShm);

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
                            ReleaseSection(_volumeSections, volumeCount, volumeSections[i]!);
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

                if (i > 0) builder.Append(',');
                builder.Append("{\"width\":").Append(request.Width);
                builder.Append(",\"height\":").Append(request.Height);
                builder.Append(",\"dpi\":").Append(request.Dpi);
                builder.Append(",\"frameToken\":\"").Append(Escape(token)).Append('"');
                builder.Append(",\"lightToken\":\"").Append(Escape(request.LightToken)).Append('"');
                builder.Append(",\"quality\":\"").Append(Escape(request.Quality)).Append('"');
                builder.Append(",\"itemsShm\":\"").Append(Escape(itemsShm)).Append('"');
                builder.Append(",\"itemsOffset\":").Append(ItemOffsetOf(requests, start, i));
                builder.Append(",\"itemCount\":").Append(items.Count);
                if (!string.IsNullOrEmpty(outputShm))
                {
                    builder.Append(",\"outShm\":\"").Append(Escape(outputShm)).Append('"');
                }

                AppendBackdropField(builder, request, textureShm, textureWidth, textureHeight);
                AppendVolumeBandField(
                    builder, volumeShm, volumeCount, frameSequence, volumeBandToken, volumeUnavailable);
                AppendLightField(builder, request.Light);
                builder.Append('}');
            }

            builder.Append("]}");

            string? response;
            try
            {
                response = port(builder.ToString());
            }
            catch (Exception ex)
            {
                var reason = SurfaceReasonCode.Of(SurfaceReason.PortCallException) + ":" + ex.GetType().Name;
                for (var i = 0; i < count; i++) reasons[start + i] = reason;
                Interlocked.Add(ref _batchCardFailures, count);
                return;
            }

            ParseBatchResponse(response, requests, start, count, frameSections, tokens, frames, reasons, reports);
        }
        catch (Exception ex)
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
            if (itemsSection is not null) ReleaseSection(_itemsSections, itemTotal, itemsSection);
            for (var i = 0; i < count; i++)
            {
                var section = frameSections[i];
                if (section is not null)
                {
                    ReleaseSection(
                        _frameSections, (requests[start + i].Width, requests[start + i].Height, i), section,
                        framePool: true);
                }

                var volumeSection = volumeSections[i];
                if (volumeSection is not null)
                {
                    ReleaseSection(
                        _volumeSections, requests[start + i].Volumes?.Count ?? 0, volumeSection);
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
                ParseCard(card, requests[start + index], sections[index], frames, reasons, cardIndex, reports, index);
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
            reasons[start + index] = "batch-card-missing";
            Interlocked.Increment(ref _batchCardFailures);
        }

        // 配对语义单源 = SurfaceFramePairing（与帧泵单卡/批量共用同一实现），本处只做进程级计数。
        var pair = SurfaceFramePairing.PairBatch(tokens, frames, reasons, start, count);
        if (pair.Reassigned > 0) Interlocked.Add(ref _pairReassigned, pair.Reassigned);
        if (pair.Duplicates > 0) Interlocked.Add(ref _pairDuplicates, pair.Duplicates);
        if (pair.FilledFromFailure > 0) Interlocked.Add(ref _batchCardFailures, -pair.FilledFromFailure);
        if (pair.Pending > 0) Interlocked.Add(ref _pairPending, pair.Pending);
    }

    private static void ParseCard(
        JsonElement card, EngineSurfaceRequest request, SharedSection? section,
        EngineSurfaceFrame?[] frames, string[] reasons, int index,
        EngineSelfReport?[] reports, int reportIndex)
    {
        reports[reportIndex] = ReadEngine(card);
        var degradations = ReadDegradations(card);
        var ok = !card.TryGetProperty("ok", out var okElement) || okElement.ValueKind != JsonValueKind.False;
        var degraded = GetString(card, "degraded");
        var responseReason = GetString(card, "reason");
        var pixelsShm = ReadPixelsShm(card);
        if (!ok || !string.IsNullOrEmpty(degraded) || string.IsNullOrEmpty(pixelsShm))
        {
            // 与单卡同一归因口径：分类码 + 明细都保留。
            reasons[index] = string.IsNullOrEmpty(degraded)
                ? (string.IsNullOrEmpty(responseReason)
                    ? SurfaceReasonCode.Of(SurfaceReason.NoPixels)
                    : responseReason)
                : (string.IsNullOrEmpty(responseReason) || responseReason == degraded
                    ? degraded
                    : degraded + "|" + responseReason);
            Interlocked.Increment(ref _batchCardFailures);
            return;
        }

        byte[]? rgba;
        if (section is not null && string.Equals(pixelsShm, section.Name, StringComparison.Ordinal))
        {
            // 引擎写进了我们预建的段：省掉一次 OpenExisting + 视图创建。
            rgba = ReadPixelsFromSection(section);
        }
        else
        {
            rgba = ReadPixels(pixelsShm);
        }

        if (rgba is null || rgba.Length == 0)
        {
            reasons[index] = SurfaceReasonCode.Of(SurfaceReason.PixelsUnreadable);
            Interlocked.Increment(ref _batchCardFailures);
            return;
        }

        frames[index] = new EngineSurfaceFrame(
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
    }

    private static SharedSection? AcquireItemsSection(int itemCount)
    {
        lock (_sectionGate)
        {
            if (_itemsSections.TryGetValue(itemCount, out var pooled) && !pooled.InUse)
            {
                pooled.InUse = true;
                pooled.LastUseMs = Environment.TickCount64;
                Interlocked.Increment(ref _itemsSectionsReused);
                return pooled;
            }
        }

        var length = SurfaceFrameContract.HeaderSize + itemCount * SurfaceFrameContract.ItemSize;
        var section = CreateSection(SurfaceFrameContract.DrawShmPrefix, length, out var created);
        if (section is null) return null;
        if (created) Interlocked.Increment(ref _itemsSectionsCreated);
        return section;
    }

    private static SharedSection? AcquireFrameSection(int width, int height, int slot, out string name)
    {
        name = string.Empty;
        if (width <= 0 || height <= 0
            || width > SurfaceFrameContract.MaxDimension || height > SurfaceFrameContract.MaxDimension)
        {
            return null;
        }

        var key = (width, height, slot);
        var length = SurfaceFrameContract.HeaderSize + width * height * UiBackend.SurfacePixelFormat.BytesPerPixel;
        lock (_sectionGate)
        {
            if (_frameSections.TryGetValue(key, out var pooled) && !pooled.InUse)
            {
                pooled.InUse = true;
                pooled.LastUseMs = Environment.TickCount64;
                Interlocked.Increment(ref _frameSectionsReused);
                name = pooled.Name;
                return pooled;
            }

            // 常驻预算：先淘汰最久未用，装不下就让引擎自建（退回单卡语义，不影响正确性）。
            while (_frameSectionBytes + length > FrameSectionByteBudget
                   && TryEvict(_frameSections, framePool: true))
            {
            }

            if (_frameSectionBytes + length > FrameSectionByteBudget) return null;

            var createdSection = CreateSection(SurfaceFrameContract.FrameShmPrefix + "out_", length, out var created);
            if (createdSection is null) return null;
            if (created) Interlocked.Increment(ref _frameSectionsCreated);
            _frameSectionBytes += length;
            name = createdSection.Name;
            return createdSection;
        }
    }

    private static SharedSection? CreateSection(string prefix, int length, out bool created)
        => CreateSection(prefix, length, out created, out _);

    private static SharedSection? CreateSection(string prefix, int length, out bool created, out string error)
    {
        created = false;
        error = string.Empty;
        try
        {
            var name = prefix + Environment.ProcessId + "_" + Interlocked.Increment(ref _sequence);
            var section = new SharedSection
            {
                Name = name,
                Mapping = MemoryMappedFile.CreateNew(name, length),
                Length = length,
                InUse = true,
                LastUseMs = Environment.TickCount64,
            };
            created = true;
            return section;
        }
        catch (Exception ex)
        {
            // 不吞错误：段创建失败要把类型与 Win32 码带出去，供调用方分类（不许退化成一句不可写）。
            error = ex.GetType().Name + ":hr=0x"
                    + ex.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)
                    + ":win32=0x" + Marshal.GetLastWin32Error().ToString("X8", System.Globalization.CultureInfo.InvariantCulture)
                    + ":" + ex.Message;
            return null;
        }
    }

    private static void ReleaseSection<TKey>(
        Dictionary<TKey, SharedSection> pool, TKey key, SharedSection section, bool framePool = false)
        where TKey : notnull
    {
        lock (_sectionGate)
        {
            section.InUse = false;
            section.LastUseMs = Environment.TickCount64;

            if (pool.TryGetValue(key, out var existing) && !ReferenceEquals(existing, section))
            {
                // 同键已有常驻段（并发批次造成）：本段是一次性的，直接释放。
                section.Mapping?.Dispose();
                section.Mapping = null;
                if (framePool) _frameSectionBytes -= section.Length;
                return;
            }

            if (!pool.ContainsKey(key) && pool.Count >= SectionPoolCapacity && !TryEvict(pool, framePool))
            {
                section.Mapping?.Dispose();
                section.Mapping = null;
                if (framePool) _frameSectionBytes -= section.Length;
                return;
            }

            pool[key] = section;
        }
    }

    private static bool TryEvict<TKey>(Dictionary<TKey, SharedSection> pool, bool framePool = false)
        where TKey : notnull
    {
        var oldestKey = default(TKey);
        var oldestUse = long.MaxValue;
        var found = false;
        foreach (var pair in pool)
        {
            if (pair.Value.InUse || pair.Value.LastUseMs >= oldestUse) continue;
            oldestUse = pair.Value.LastUseMs;
            oldestKey = pair.Key;
            found = true;
        }

        if (!found || oldestKey is null) return false;
        if (!pool.Remove(oldestKey, out var evicted)) return false;
        evicted.Mapping?.Dispose();
        if (framePool) _frameSectionBytes -= evicted.Length;
        return true;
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
                Dpi = 96,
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
                Dpi = 96,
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
            if (header.Magic != SurfaceFrameContract.FrameMagic
                || header.Version != SurfaceFrameContract.Version
                || header.Length <= 0
                || header.Length > section.Length)
            {
                return null;
            }

            var pixels = new byte[header.Length];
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
        var itemsCreated = Interlocked.Read(ref _itemsSectionsCreated);
        var itemsReused = Interlocked.Read(ref _itemsSectionsReused);
        var frameCreated = Interlocked.Read(ref _frameSectionsCreated);
        var frameReused = Interlocked.Read(ref _frameSectionsReused);
        var pairReassigned = Interlocked.Read(ref _pairReassigned);
        var pairPending = Interlocked.Read(ref _pairPending);
        var pairDuplicates = Interlocked.Read(ref _pairDuplicates);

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
        });
    }
}
