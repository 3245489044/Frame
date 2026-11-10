#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Share.Conversation.Rendering.Surface;
using MathematicalAlgorithms.Surface;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.Cpu;
using Share.SurfacePaint.Engine;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;


/// <summary>
/// 窗口帧组合器（**唯一帧生产者**）：聚拢事实 → 整窗帧（页面场 + 每卡完整面 + 诊断）。
/// <para>同一帧只用一个后端；材质只从 <c>SurfacePlanBundle</c> 取；失败 ⇒ 整帧 Blocked。</para>
/// </summary>
public sealed class SurfaceFrameComposer
{
    private readonly IReadOnlyDictionary<SurfaceBackendKind, ISurfaceRenderBackend> _backends;
    private readonly ISurfaceEventLog _log;
    private long _generation;

    /// <summary>
    /// 每卡上次的裁片签名，仅用于判断本帧是否变化。
    /// **不含 version** —— version 是逐帧自增的单调计数，放进签名会让"每帧全量重打"永远成立。
    /// 签名变化不再逐卡落盘：正常变化折入帧末 summary，只有异常（裁片降级/无面/叠入失败）才逐卡落盘。
    /// </summary>
    private readonly Dictionary<(string Window, string Card), (int X, int Y, int W, int H, int LowerCount, string Degraded)>
        _lastLayerLog = new();

    /// <summary>上一帧合成的可见化字段签名（用于"字段变化必打"，其余按 1s 采样）。</summary>
    private (string Quality, string Glass, string GlassReason, bool Blur, bool EngineReady, string Backend, bool Ambient, int Degradations)?
        _lastComposedSignature;

    private long _lastComposedLogMs;

    private static long _layerLinesEmitted;
    private static long _layerLinesFolded;
    private static long _composedLinesEmitted;
    private static long _composedLinesFolded;

    // ---- S2-2 前置闸：输入未变时跳过整帧合成（默认关；SURFACE_COMPOSE_SKIP_UNCHANGED=1/true/on 才生效）----
    // 只在「上一次完整合成已产出的同口径廉价键」完全一致时跳过；任一量判不了 ⇒ 照旧算。
    private static readonly bool ComposeSkipEnabled = ReadComposeSkipSwitch();

    private static long _composeCalls;
    private static long _composeSkips;

    // ---- 引擎批量通道（默认开；SURFACE_ENGINE_BATCH=0/false/off 关闭）----
    // 仅「本帧无分层累加器」时生效：此时 20 卡共用同一背景、卡间无像素依赖，可合并成 1 次跨边界调用。
    // 分层生效（累加器非空）⇒ 卡 N 的裁片依赖卡 N−1 的面 ⇒ 必须逐卡；批量入口仍存在但每次只装 1 卡，
    // 只剩「命名段复用」收益，调用次数回落到 20（不是通用 20→1 优化）。
    private static readonly bool EngineBatchEnabled = ReadEngineBatchSwitch();
    private static long _batchFrames;
    private static long _batchBatchCards;

    /// <summary>本进程走批量通道的帧数（验收：分层关时应 ≈ 合成帧数）。</summary>
    public static long BatchFrames => Interlocked.Read(ref _batchFrames);

    /// <summary>本进程经批量通道提交的卡片数。</summary>
    public static long BatchBatchCards => Interlocked.Read(ref _batchBatchCards);

    /// <summary>本进程实际执行完整合成的次数（被前置闸跳过的帧不计）。</summary>
    public static long ComposeCalls => Interlocked.Read(ref _composeCalls);

    /// <summary>本进程被前置闸判定「输入未变」而跳过的合成次数。</summary>
    public static long ComposeSkips => Interlocked.Read(ref _composeSkips);

    private static readonly IReadOnlyDictionary<string, SurfaceCardFace> EmptyCards =
        new Dictionary<string, SurfaceCardFace>(StringComparer.Ordinal);

    /// <summary>上一次完整合成的廉价键/指纹/证据（仅前置闸开启时维护；刷新路径按窗口串行，无并发写）。</summary>
    private string? _lastComposeGateKey;
    private string? _lastComposeFingerprint;
    private int _lastComposedCards;
    private long _lastSkipLogMs;

    private static bool ReadComposeSkipSwitch()
    {
        var raw = Environment.GetEnvironmentVariable("SURFACE_COMPOSE_SKIP_UNCHANGED");
        return raw is not null
               && (raw.Equals("1", StringComparison.OrdinalIgnoreCase)
                   || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
                   || raw.Equals("on", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>批量通道开关：默认**开**（缺失批端口 ⇒ 逐卡；单卡失败 ⇒ CPU 回退；仅无分层帧生效）。</summary>
    private static bool ReadEngineBatchSwitch()
    {
        var raw = Environment.GetEnvironmentVariable("SURFACE_ENGINE_BATCH");
        if (string.IsNullOrEmpty(raw)) return true;
        return !(raw.Equals("0", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("off", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>本进程累计实际落盘的 `surface.backdrop.layer` 行数（削减验收用；日志自身不能当证据）。</summary>
    public static long LayerLinesEmitted => Interlocked.Read(ref _layerLinesEmitted);

    /// <summary>本进程累计被聚合掉的 `surface.backdrop.layer` 行数（未调用 Logger 的次数）。</summary>
    public static long LayerLinesFolded => Interlocked.Read(ref _layerLinesFolded);

    /// <summary>本进程累计实际落盘的 `surface.frame.composed` 行数。</summary>
    public static long ComposedLinesEmitted => Interlocked.Read(ref _composedLinesEmitted);

    /// <summary>本进程累计被采样折叠的 `surface.frame.composed` 行数。</summary>
    public static long ComposedLinesFolded => Interlocked.Read(ref _composedLinesFolded);

    /// <summary>构造组合器（默认装配 CPU + 可选引擎后端）。</summary>
    /// <param name="engine">引擎帧端口（可空 ⇒ 只有 CPU 后端）。</param>
    /// <param name="log">事件日志端口（可空 ⇒ 静默）。</param>
    public SurfaceFrameComposer(ISurfaceEnginePort? engine, ISurfaceEventLog? log = null)
        : this(new CpuSurfaceBackend(), engine is null ? null : new EngineSurfaceBackend(engine, log), log)
    {
    }

    /// <summary>构造组合器（显式后端；测试/替换用）。</summary>
    /// <param name="cpu">CPU 后端（必填）。</param>
    /// <param name="engine">引擎后端（可空）。</param>
    /// <param name="log">事件日志端口。</param>
    public SurfaceFrameComposer(ISurfaceRenderBackend cpu, ISurfaceRenderBackend? engine, ISurfaceEventLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        _log = log ?? NullSurfaceEventLog.Instance;
        var backends = new Dictionary<SurfaceBackendKind, ISurfaceRenderBackend>
        {
            [SurfaceBackendKind.Cpu] = cpu,
        };
        if (engine is not null) backends[SurfaceBackendKind.Engine] = engine;
        _backends = backends;
    }

    /// <summary>组合一帧（可在后台线程执行；不触碰 Control）。</summary>
    /// <param name="input">窗口级输入（由 UI 线程采集）。</param>
    /// <param name="gather">本轮聚拢事实。</param>
    /// <param name="ct">取消令牌。</param>
    public SurfaceFrameSnapshot Compose(
        SurfaceFrameInput input, SurfaceGatherFrame gather, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(gather);

        // S2-2 前置闸（入口最前）：输入的全部廉价量都与上一次完整合成一致 ⇒ 直接复用上一次指纹，
        // 不再付 Compose 的渲染/合成成本。判不了（页场/光态不同源/键构造失败）⇒ 落到下方照旧算。
        if (TrySkipUnchanged(input, gather, out var skipped))
        {
            return skipped;
        }

        Interlocked.Increment(ref _composeCalls);

        var facts = gather.Facts ?? SurfaceRenderFactsReader.Read(input.Backdrop);
        var diagnostics = new List<string>(input.Degradations);
        foreach (var issue in gather.Plan.Degradations) diagnostics.Add(issue.Code);
        foreach (var degradation in facts.Degradations) diagnostics.Add(degradation);

        var backend = Pick(gather.Composition, gather.Budget, out var engineMissing);
        if (engineMissing) diagnostics.Add("backend-missing");

        // 页场是可选装饰：门户未开启/后端不可用 ⇒ 不生产、不阻断卡片。
        Bitmap? pageField = null;
        if (SurfaceAmbientScene.Enabled)
        {
            pageField = backend.RenderPageField(gather.Decor, input.Viewport, gather.Light, facts, gather.Budget);
            if (pageField is null) diagnostics.Add("page-field-unavailable");
        }

        var faces = new Dictionary<string, SurfaceCardFace>(StringComparer.Ordinal);

        // 层序用真值：SurfaceDecorEntry.Depth（父链深度），而非恒为 0 的 DepthHint；
        // 同深度按面积降序（大的在下）、再按 Key 求全序 —— 保证「裁片只含更早叠入的层」，不可能取到自身。
        var ordered = input.Cards
            .OrderBy(card => DepthOf(gather, card))
            .ThenByDescending(card => (long)card.BoundsDip.Width * card.BoundsDip.Height)
            .ThenBy(card => card.Key, StringComparer.Ordinal)
            .ToList();

        // B 路线（分层捕获）：一次 Compose 一个累加器；无玻璃档/关开关/无背景/非引擎后端 ⇒ 不建（零成本）。
        var composite = CreateComposite(input, facts, backend.Kind, diagnostics);
        var layered = composite is not null;
        var lowerKeys = new List<string>(ordered.Count);
        var layerEmitted = 0;
        var layerFolded = 0;
        var layerVersion = 0L;
        // 批量通道的挂起卡（仅「无分层累加器」时非空）：这 20 卡共用同一背景、彼此无像素依赖，
        // 可合并成 1 次跨边界调用；分层生效时保持逐卡（卡 N 的裁片依赖卡 N−1 的面）。
        var pendingBatch = EngineBatchEnabled
                           && composite is null
                           && backend.Kind == SurfaceBackendKind.Engine
                           && ordered.Count > 1
            ? new List<PendingCard>(ordered.Count)
            : null;
        try
        {
            foreach (var card in ordered)
            {
                ct.ThrowIfCancellationRequested();

                var entry = gather.Decor.For(card.Key) ?? SurfaceDecorEntry.Missing(card.Key, card.MaterialSlot);
                if (entry.MissingDeclaration) diagnostics.Add("decor-undeclared:" + card.Key);

                // 嵌套/叶子：不产面（继承父面）——治层叠的唯一规则。
                if (entry.Inherits)
                {
                    faces[card.Key] = SurfaceCardFace.Inherit(card, entry);
                    continue;
                }

                // 光按卡片矩形**回采样**（锚点是屏幕固定 DIP）：窗口级光态已在窗口中心塌缩成单点，
                // 直接复用会让所有卡片拿到同一份 Angle/Intensity/Specular。
                var cardLight = ResolveCardLight(gather.Light, input.Viewport, card);
                var material = gather.Plan.FindMaterial(entry.MaterialSlot);

                // 渲染前裁「下层已叠入」的区域作本卡 backdrop；任何失败 ⇒ 退回窗口级背景（现状行为）。
                var lease = CropLayered(composite, card, material, input, diagnostics, out var cropDegraded);
                var lowerBefore = 0;
                var crop = Array.Empty<int>();
                var layerVersionOfCard = 0L;
                var layerChanged = false;
                if (layered)
                {
                    lowerBefore = lowerKeys.Count;
                    crop = lease is null
                        ? Array.Empty<int>()
                        : new[] { lease.CropBounds.X, lease.CropBounds.Y, lease.CropBounds.Width, lease.CropBounds.Height };
                    layerVersionOfCard = lease?.Frame.Version ?? 0L;
                    layerVersion = layerVersionOfCard;
                    var signature = (X: crop.Length > 0 ? crop[0] : 0,
                                     Y: crop.Length > 0 ? crop[1] : 0,
                                     W: crop.Length > 0 ? crop[2] : 0,
                                     H: crop.Length > 0 ? crop[3] : 0,
                                     LowerCount: lowerKeys.Count,
                                     Degraded: cropDegraded);

                    // 正常变化不逐卡落盘：折叠进帧末 summary；异常卡在渲染后单独落盘以定位具体卡。
                    layerChanged = !_lastLayerLog.TryGetValue((input.WindowId, card.Key), out var previous)
                                   || !previous.Equals(signature);
                    if (layerChanged) _lastLayerLog[(input.WindowId, card.Key)] = signature;
                }

                var request = new SurfaceBackendRequest(
                    card, entry, gather.Plan, cardLight, facts, input.Viewport, gather.Budget,
                    lease?.Frame ?? input.Backdrop);

                // 无分层 ⇒ 卡间无依赖：把渲染推迟到循环末尾的一次批量调用（裁片必为 null）。
                if (pendingBatch is not null)
                {
                    pendingBatch.Add(new PendingCard(card, entry, cardLight, material, request));
                    continue;
                }

                Bitmap? face = null;
                string reason = string.Empty;
                var rendered = false;
                var renderedKind = backend.Kind;

                try
                {
                    rendered = backend.TryRender(request, out face, out reason);
                    renderedKind = backend.Kind;

                    // 单卡失败只降级该卡：先用 CPU 后端重试，仍失败则留空面并记账；禁把整窗判 Blocked。
                    if ((!rendered || face is null) && backend.Kind != SurfaceBackendKind.Cpu)
                    {
                        var cpu = _backends[SurfaceBackendKind.Cpu];
                        // CPU 载体按「整张背景铺满卡片矩形」绘制（不解释 Origin/Coverage）：
                        // 裁片只对引擎的 UV 契约成立，回退时必须换回窗口级背景，否则会拉伸错位。
                        var cpuRequest = lease is null ? request : request with { Backdrop = input.Backdrop };
                        if (cpu.TryRender(cpuRequest, out var cpuFace, out var cpuReason) && cpuFace is not null)
                        {
                            face = cpuFace;
                            rendered = true;
                            renderedKind = SurfaceBackendKind.Cpu;
                            diagnostics.Add("card-face-fallback:" + card.Key);
                        }
                        else
                        {
                            reason = string.IsNullOrEmpty(cpuReason) ? reason : cpuReason;
                        }
                    }
                }
                finally
                {
                    // 后端同步读取裁片（Bitmap → RGBA → shm）后才可释放。
                    lease?.Dispose();
                }

                if (!rendered || face is null)
                {
                    diagnostics.Add("card-face-missing:" + card.Key + ":" + reason);
                }

                var cardFace = BuildCardFace(card, entry, cardLight, material, face, renderedKind);
                faces[card.Key] = cardFace;

                // 渲染后叠入（无面 ⇒ 该层留缺口，其余层照常）。
                var putSucceeded = false;
                if (composite is not null)
                {
                    if (face is null)
                    {
                        diagnostics.Add("layered-backdrop-hole:" + card.Key);
                    }
                    else if (PutLayered(composite, cardFace, diagnostics))
                    {
                        putSucceeded = true;
                        lowerKeys.Add(card.Key);
                    }
                }

                if (layered)
                {
                    // 正常变化只进帧末 summary；异常（裁片降级 / 无面 / 叠入失败）**不看签名是否变化**
                    // 都逐卡落盘：异常帧必须能定位到具体卡，哪怕它已连续多帧保持同一签名。
                    var abnormal = cropDegraded.Length > 0 || face is null || (composite is not null && !putSucceeded);
                    if (abnormal)
                    {
                        layerEmitted++;
                        Interlocked.Increment(ref _layerLinesEmitted);
                        var lower = new string[lowerBefore];
                        for (var i = 0; i < lowerBefore; i++) lower[i] = lowerKeys[i];
                        _log.Write("surface.backdrop.layer", new
                        {
                            window = input.WindowId,
                            card = card.Key,
                            depth = entry.Depth,
                            crop,
                            version = layerVersionOfCard,
                            lower,
                            lowerNonEmpty = lowerBefore,
                            degraded = cropDegraded,
                        });
                    }
                    else
                    {
                        layerFolded++;
                        Interlocked.Increment(ref _layerLinesFolded);
                    }
                }
            }

            // 一次性批量产面：失败按卡归因并逐卡 CPU 回退（不整批失败）。
            if (pendingBatch is { Count: > 0 })
            {
                FlushBatch(pendingBatch, backend, faces, diagnostics);
            }
        }
        finally
        {
            composite?.Dispose();
        }

        var generation = Interlocked.Increment(ref _generation);
        var snapshot = new SurfaceFrameSnapshot(
            input.WindowId,
            generation,
            input.Viewport,
            gather.Light,
            facts,
            pageField,
            faces,
            DegradationsDistinct(diagnostics),
            FrameFingerprint(input, gather, pageField, faces),
            Environment.TickCount64)
        {
            Pointer = gather.Pointer,
            AmbientEnabled = SurfaceAmbientScene.Enabled,
            QualityProfile = gather.Budget.Quality.ToString().ToLowerInvariant(),
            EngineReady = _backends.TryGetValue(SurfaceBackendKind.Engine, out var engineBackend)
                          && engineBackend.Status.IsReady,
        };

        // 帧末一条 summary：逐卡行退出热路径后，本帧的变化/折叠/累积效果全部由这一条承载。
        // `emitted` = 本帧实际落盘的逐卡行（仅异常卡），`unchanged` = 被折叠的卡数（同值 + 正常变化）。
        if (layered)
        {
            _log.Write("surface.backdrop.layer.summary", new
            {
                window = input.WindowId,
                frame = generation,
                version = layerVersion,
                cards = ordered.Count,
                emitted = layerEmitted,
                unchanged = layerFolded,
                lowerNonEmpty = lowerKeys.Count,
            });
        }

        // A2 采样：首 3 帧必打；可见化字段（glass/quality/blur/backend/engineReady/ambient/degradations）
        // 任一变化必打；其余按 1s 兜底。B2/B3/B4 依赖 glass/quality/blur，三者始终在同一行里，抽样不影响判定。
        var composedSignature = (Quality: snapshot.QualityProfile,
                                 Glass: (gather.Facts?.Glass.Spec.Tier ?? GlassTier.Unsupported).ToString(),
                                 GlassReason: gather.Facts?.Glass.Spec.Reason ?? "facts-missing",
                                 Blur: gather.Facts?.Glass.Spec.SupportsBlur ?? false,
                                 EngineReady: snapshot.EngineReady,
                                 Backend: backend.Kind.ToString().ToLowerInvariant(),
                                 Ambient: snapshot.AmbientEnabled,
                                 Degradations: snapshot.Degradations.Count);
        var nowComposedMs = Environment.TickCount64;
        var mustLogComposed = generation <= 3 || !Nullable.Equals(_lastComposedSignature, composedSignature);
        if (mustLogComposed || nowComposedMs - _lastComposedLogMs >= 1000)
        {
            _lastComposedSignature = composedSignature;
            _lastComposedLogMs = nowComposedMs;
            Interlocked.Increment(ref _composedLinesEmitted);
            _log.Write("surface.frame.composed", new
            {
                window = snapshot.WindowId,
                generation,
                cards = faces.Count,
                backend = backend.Kind.ToString().ToLowerInvariant(),
                ambient = snapshot.AmbientEnabled,
                quality = snapshot.QualityProfile,
                engineReady = snapshot.EngineReady,
                degradations = snapshot.Degradations.Count,
                // 玻璃选层可见化：帧合成是像素决策点，必须能直接看出是否被钳到 Opaque。
                glass = (gather.Facts?.Glass.Spec.Tier ?? GlassTier.Unsupported).ToString(),
                glassReason = gather.Facts?.Glass.Spec.Reason ?? "facts-missing",
                blur = gather.Facts?.Glass.Spec.SupportsBlur ?? false,
                // 采样折叠的帧数由 generation 的跳变体现（generation 单调）；不新增字段以免破坏既有 template→行匹配。
            });
        }
        else
        {
            Interlocked.Increment(ref _composedLinesFolded);
        }

        // 前置闸状态只在开关开启时维护（默认关 ⇒ 零额外成本）；键构造失败 ⇒ 置空，下一拍照旧算。
        if (ComposeSkipEnabled)
        {
            _lastComposeFingerprint = snapshot.Fingerprint;
            _lastComposedCards = faces.Count;
            _lastComposeGateKey = TryBuildGateKey(input, gather);
        }

        return snapshot;
    }

    /// <summary>兼容入口（无聚拢事实；显式降级为 CPU 路径）。</summary>
    /// <param name="input">窗口级输入。</param>
    /// <param name="ct">取消令牌。</param>
    public SurfaceFrameSnapshot Compose(SurfaceFrameInput input, CancellationToken ct = default)
        => Compose(input, SurfaceGatherFrame.Empty(input.Viewport) with
        {
            Light = input.Light,
            Pointer = input.Pointer,
        }, ct);

    /// <summary>
    /// 前置闸：仅当本轮输入的全部廉价量都与上一次完整合成一致时跳过。
    /// <para>「判不了」一律返回 false（照旧算）：页场按帧重绘、光态与注册表不同源、键构造失败都不允许当成未变化。</para>
    /// </summary>
    private bool TrySkipUnchanged(
        SurfaceFrameInput input, SurfaceGatherFrame gather, out SurfaceFrameSnapshot snapshot)
    {
        snapshot = SurfaceFrameSnapshot.Empty;
        if (!ComposeSkipEnabled) return false;

        var fingerprint = _lastComposeFingerprint;
        if (_lastComposeGateKey is null || fingerprint is null) return false;
        if (_lastComposedSignature is not { } evidence) return false;

        // 页场（ambient）参与像素但廉价量无法证明等价 ⇒ 照旧算。
        if (SurfaceAmbientScene.Enabled) return false;

        // 卡级光会回采样注册表 Current：与本轮光态不同源时，等价性判不了 ⇒ 照旧算。
        var published = SurfaceLightRegistry.Current;
        if (published is not null
            && (gather.Light is not { } windowLight || windowLight.LightSignature != published.StableSignature))
        {
            return false;
        }

        var key = TryBuildGateKey(input, gather);
        if (key is null || !string.Equals(key, _lastComposeGateKey, StringComparison.Ordinal)) return false;

        var generation = Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _composeSkips);
        WriteSkipDiagnostic(input.WindowId, generation);

        // 指纹沿用上一次完整合成 ⇒ 渲染方按 Unchanged 丢弃，不会交付空帧；本快照不持有任何位图。
        snapshot = SurfaceFrameSnapshot.Empty with
        {
            WindowId = input.WindowId,
            Generation = generation,
            Viewport = input.Viewport,
            Light = gather.Light,
            Facts = gather.Facts,
            Cards = EmptyCards,
            Degradations = new[] { "compose-skipped" },
            Fingerprint = fingerprint,
            CreatedAtMs = Environment.TickCount64,
            Pointer = gather.Pointer,
            AmbientEnabled = evidence.Ambient,
            QualityProfile = evidence.Quality,
            EngineReady = evidence.EngineReady,
        };
        return true;
    }

    /// <summary>
    /// 构造「参与输出」的廉价键：覆盖 <see cref="FrameFingerprint"/> 的全部要素，另加背景版本/指针/窗口尺寸/预算/事实。
    /// <para>任一要素取不到 ⇒ null（调用方照旧算），不把未知当未变化。</para>
    /// </summary>
    private string? TryBuildGateKey(SurfaceFrameInput input, SurfaceGatherFrame gather)
    {
        try
        {
            var facts = gather.Facts ?? SurfaceRenderFactsReader.Read(input.Backdrop);
            var engineReady = _backends.TryGetValue(SurfaceBackendKind.Engine, out var engine)
                              && engine.Status.IsReady;

            var builder = new StringBuilder(512);
            builder.Append(input.WindowId).Append('|')
                .Append(input.Viewport.Width).Append('x').Append(input.Viewport.Height)
                .Append('@').Append(input.Viewport.Dpi)
                .Append('/').Append(Fmt(input.Viewport.HostDpi))
                .Append('@').Append(Fmt(input.Viewport.HostOriginXDip)).Append(',').Append(Fmt(input.Viewport.HostOriginYDip))
                .Append('/').Append(Fmt(input.Viewport.Scale))
                .Append('|').Append(gather.Light is { } windowLight ? windowLight.CacheToken : "no-light")
                .Append('|').Append(gather.Plan.ProfileId)
                .Append('|').Append(gather.Plan.Degradations.Count)
                .Append('|').Append(gather.Budget.Quality)
                .Append('|').Append(gather.Composition.Mode)
                .Append('|').Append(input.Backdrop is { } backdrop ? backdrop.Version : -1L)
                .Append('|').Append(Fmt(gather.Pointer.X)).Append(',').Append(Fmt(gather.Pointer.Y))
                .Append(',').Append(gather.Pointer.Inside)
                .Append('|').Append(SurfaceLightRegistry.StableRevision)
                .Append('|').Append(SurfaceLightRegistry.PointerRevision)
                .Append('|').Append(SurfaceLightRegistry.Current is { } current
                    ? current.StableSignature.ToString(CultureInfo.InvariantCulture)
                    : "none")
                // 帧证据口径（与 composed 行一致）+ 渲染口径（facts 可能由 backdrop 现算）都进键。
                .Append('|').Append(gather.Facts?.Glass.Spec.Tier ?? GlassTier.Unsupported)
                .Append('|').Append(gather.Facts?.Glass.Spec.Reason ?? "facts-missing")
                .Append('|').Append(gather.Facts?.Glass.Spec.SupportsBlur ?? false)
                .Append('|').Append(facts.Glass.Spec.Tier)
                .Append('|').Append(facts.Glass.Spec.Reason)
                .Append('|').Append(facts.Glass.Spec.SupportsBlur)
                .Append('|').Append(engineReady);

            foreach (var card in input.Cards)
            {
                var entry = gather.Decor.For(card.Key) ?? SurfaceDecorEntry.Missing(card.Key, card.MaterialSlot);
                builder.Append('|').Append(card.Key);
                if (entry.Inherits)
                {
                    builder.Append(":inherit");
                    continue;
                }

                var cardLight = ResolveCardLight(gather.Light, input.Viewport, card);
                var material = gather.Plan.FindMaterial(entry.MaterialSlot);
                builder.Append(':').Append(FaceFingerprint(card, entry, cardLight, material));
            }

            return builder.ToString();
        }
        catch
        {
            // 判不了 ⇒ null（调用点照旧算），绝不把异常当成「未变化」。
            return null;
        }
    }

    /// <summary>
    /// 低频（≥5s）记录跳过原因键，回答「这一帧为什么没渲染」。
    /// <para>写 AppData 旁路日志：surface.* 模板文件由其他线持有，新增 id 会破模板门禁。</para>
    /// </summary>
    private void WriteSkipDiagnostic(string window, long generation)
    {
        var nowMs = Environment.TickCount64;
        if (nowMs - _lastSkipLogMs < 5000) return;
        _lastSkipLogMs = nowMs;
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GameEditor",
                "SurfaceCompose");
            Directory.CreateDirectory(directory);
            File.AppendAllText(
                Path.Combine(directory, "skip.log"),
                $"{DateTime.Now:O} window={window} generation={generation} skipped={ComposeSkips} "
                + $"cards={_lastComposedCards} keys=light,layout,backdrop,pointer,viewport,facts,budget"
                + Environment.NewLine);
        }
        catch
        {
            // 诊断落盘失败不得反噬合成路径。
        }
    }

    private static string Fmt(double value) => value.ToString("F3", CultureInfo.InvariantCulture);

    /// <summary>批量通道的挂起卡（渲染上下文；仅无分层帧使用，裁片恒为 null）。</summary>
    private readonly record struct PendingCard(
        SurfaceCardGeometry Card,
        SurfaceDecorEntry Entry,
        SurfaceLightState? CardLight,
        ResolvedMaterial? Material,
        SurfaceBackendRequest Request);

    /// <summary>产单卡面（单卡与批量共用同一构造，避免指纹/所有权口径漂移）。</summary>
    private static SurfaceCardFace BuildCardFace(
        SurfaceCardGeometry card, SurfaceDecorEntry entry, SurfaceLightState? cardLight,
        ResolvedMaterial? material, Bitmap? face, SurfaceBackendKind renderedKind)
        => new(
            card.Key,
            card.BoundsDip,
            material?.MaterialId ?? entry.MaterialSlot,
            material is null ? entry.MaterialSlot : SurfacePaintSession.FingerprintOf(material),
            entry.Role,
            entry.Depth,
            face,
            Owned: face is not null && renderedKind == SurfaceBackendKind.Cpu,
            Inherited: false,
            Fingerprint: FaceFingerprint(card, entry, cardLight, material));

    /// <summary>
    /// 批量产面：一次跨边界调用 + 逐卡归因 + 逐卡 CPU 回退。
    /// <para>前置条件：调用方已确认本帧无分层累加器（卡间无像素依赖），因此不需要裁片、叠入与层日志。</para>
    /// </summary>
    private void FlushBatch(
        List<PendingCard> pending, ISurfaceRenderBackend backend,
        Dictionary<string, SurfaceCardFace> faces, List<string> diagnostics)
    {
        var count = pending.Count;
        var requests = new SurfaceBackendRequest[count];
        for (var i = 0; i < count; i++) requests[i] = pending[i].Request;

        var bitmaps = new Bitmap?[count];
        var reasons = new string[count];
        backend.TryRenderMany(requests, bitmaps, reasons);

        for (var i = 0; i < count; i++)
        {
            var item = pending[i];
            var face = bitmaps[i];
            var reason = reasons[i] ?? string.Empty;
            var rendered = face is not null;
            var renderedKind = backend.Kind;

            // 单卡失败只降级该卡：先 CPU 重试，仍失败则留空面并记账；禁把整窗判 Blocked。
            if (!rendered && backend.Kind != SurfaceBackendKind.Cpu)
            {
                var cpu = _backends[SurfaceBackendKind.Cpu];
                if (cpu.TryRender(item.Request, out var cpuFace, out var cpuReason) && cpuFace is not null)
                {
                    face = cpuFace;
                    rendered = true;
                    renderedKind = SurfaceBackendKind.Cpu;
                    diagnostics.Add("card-face-fallback:" + item.Card.Key);
                }
                else
                {
                    reason = string.IsNullOrEmpty(cpuReason) ? reason : cpuReason;
                }
            }

            if (!rendered || face is null)
            {
                // 必须能定位到「第几张卡、什么原因」。
                diagnostics.Add("card-face-missing:" + item.Card.Key + ":" + reason);
            }

            faces[item.Card.Key] = BuildCardFace(item.Card, item.Entry, item.CardLight, item.Material, face, renderedKind);
        }

        Interlocked.Increment(ref _batchFrames);
        Interlocked.Add(ref _batchBatchCards, count);
    }

    /// <summary>层序真值：装饰条目父链深度优先，采集期 <c>DepthHint</c> 兜底（两者一致时无差异）。</summary>
    private static int DepthOf(SurfaceGatherFrame gather, SurfaceCardGeometry card)
        => gather.Decor.For(card.Key)?.Depth ?? card.DepthHint;

    /// <summary>按需创建分层累加器；无可达玻璃档/开关关闭/无背景/非引擎后端 ⇒ null（不记账，纯增量路径）。</summary>
    private static SurfaceLayerComposite? CreateComposite(
        SurfaceFrameInput input, SurfaceRenderFacts facts, SurfaceBackendKind backendKind,
        List<string> diagnostics)
    {
        if (!SurfaceLayerComposite.Enabled || facts.Glass.Tier < GlassTier.T0) return null;

        // 裁片的 Origin/UV 契约只在引擎路径被解释；CPU 载体按「整张背景铺满卡片」绘制。
        if (backendKind != SurfaceBackendKind.Engine) return null;

        if (input.Backdrop is not { Available: true })
        {
            diagnostics.Add("layered-backdrop-absent");
            return null;
        }

        try
        {
            var composite = SurfaceLayerComposite.Create(input.Backdrop, input.Viewport, out var reason);
            if (composite is null) diagnostics.Add("layered-backdrop-degraded:create:" + reason);
            return composite;
        }
        catch (Exception ex)
        {
            // B 路径失败不得抛到调用方：整条退回窗口级背景。
            diagnostics.Add("layered-backdrop-exception:" + ex.GetType().Name);
            return null;
        }
    }

    /// <summary>裁本卡背后的下层合成区域；失败 ⇒ 记账并返回 null（调用方退回 <c>input.Backdrop</c>）。</summary>
    private static SurfaceBackdropLease? CropLayered(
        SurfaceLayerComposite? composite,
        SurfaceCardGeometry card,
        ResolvedMaterial? material,
        SurfaceFrameInput input,
        List<string> diagnostics,
        out string degraded)
    {
        degraded = string.Empty;
        if (composite is null) return null;

        var scale = input.Viewport.Scale;
        var pad = SurfaceLayerComposite.ShadowPaddingPixels(material, scale);
        var blur = (int)Math.Ceiling(SurfaceLayerComposite.BlurMarginDip * scale);
        try
        {
            var lease = composite.Crop(card, pad, blur, out var reason);
            if (lease is null)
            {
                degraded = reason;
                diagnostics.Add("layered-backdrop-degraded:" + card.Key + ":" + reason);
            }

            return lease;
        }
        catch (Exception ex)
        {
            degraded = "exception:" + ex.GetType().Name;
            diagnostics.Add("layered-backdrop-degraded:" + card.Key + ":" + degraded);
            return null;
        }
    }

    /// <summary>把已渲染卡面叠进累加器；失败只影响该层（记账，不抛出）。</summary>
    private static bool PutLayered(
        SurfaceLayerComposite composite, SurfaceCardFace face, List<string> diagnostics)
    {
        try
        {
            if (composite.Put(face, out var reason)) return true;
            diagnostics.Add("layered-backdrop-hole:" + face.Key + ":" + reason);
        }
        catch (Exception ex)
        {
            diagnostics.Add("layered-backdrop-hole:" + face.Key + ":exception:" + ex.GetType().Name);
        }

        return false;
    }

    private ISurfaceRenderBackend Pick(
        SurfaceCompositionCapability composition, SurfaceFrameBudget budget, out bool engineMissing)
    {
        engineMissing = composition.Mode == SurfaceCompositionMode.EngineComposition;
        if (engineMissing
            && budget.Quality != SurfaceFrameQuality.Minimal
            && _backends.TryGetValue(SurfaceBackendKind.Engine, out var engine)
            && engine.Status.IsReady)
        {
            engineMissing = false;
            return engine;
        }

        return _backends[SurfaceBackendKind.Cpu];
    }

    /// <summary>
    /// 卡级光态（**唯一按卡采样点**）：窗口级光态已按窗口覆盖区塌缩成一个采样点，
    /// 这里用卡片矩形回采同一帧光场，让矩阵单元随卡片位置生效；指针成员从窗口级集合继承。
    /// </summary>
    private static SurfaceLightState? ResolveCardLight(
        SurfaceLightState? windowLight, SurfaceViewport viewport, SurfaceCardGeometry card)
    {
        if (windowLight is not { } state) return null;

        var originX = viewport.HostOriginXDip + card.BoundsDip.X;
        var originY = viewport.HostOriginYDip + card.BoundsDip.Y;
        var width = card.BoundsDip.Width;
        var height = card.BoundsDip.Height;

        // 只在「同一帧」回采样：签名不一致（光场已换帧）⇒ 退回窗口级重投影，避免跨帧混光。
        if (state.HasValue
            && SurfaceLightRegistry.Current is { } frame
            && (state.LightSignature == frame.Signature || state.LightSignature == frame.StableSignature))
        {
            var probe = new SurfaceLightProbe(
                (float)originX, (float)originY, width, height, ZOrder: 0, Dpi: viewport.HostDpi);
            var sample = SurfaceLightPort.Sample(frame, probe);
            if (sample.HasValue)
            {
                var resampled = SurfaceLightState.From(sample);
                // 成员集合以窗口级为准：环境光之外还有指针光，卡级只投影局部坐标，不重建成员。
                if (state.Emitters is { Count: > 0 }) resampled = resampled with { Emitters = state.Emitters };
                if (state.PointerWeight > 0f)
                {
                    resampled = resampled with
                    {
                        Specular = Math.Clamp(
                            sample.Specular * (1f + SurfaceLightPointer.SpecBoost * state.PointerWeight), 0f, 1f),
                    };
                }

                return resampled.ForCard(originX, originY, width, height);
            }
        }

        return state.ForCard(originX, originY, width, height);
    }

    private static string FaceFingerprint(
        SurfaceCardGeometry card, SurfaceDecorEntry entry, SurfaceLightState? light, ResolvedMaterial? material)
    {
        var builder = new StringBuilder(96);
        builder.Append(card.Key).Append('|')
            .Append(card.BoundsDip.Width).Append('x').Append(card.BoundsDip.Height)
            .Append('|').Append(entry.MaterialSlot)
            .Append('|').Append(entry.Role).Append('|').Append(entry.Depth)
            // 材质参数摘要必须进入指纹：仅用槽名会让「同槽改参数」被判 Unchanged 而不刷新。
            .Append('|').Append(material is null ? "no-material" : SurfacePaintSession.FingerprintOf(material))
            .Append('|').Append(light is { } value ? value.CacheToken : "no-light");
        return SurfaceFrameContract.Fingerprint(builder.ToString());
    }

    private static string FrameFingerprint(
        SurfaceFrameInput input,
        SurfaceGatherFrame gather,
        Bitmap? pageField,
        IReadOnlyDictionary<string, SurfaceCardFace> faces)
    {
        var builder = new StringBuilder(256);
        builder.Append(input.WindowId).Append('|')
            .Append(input.Viewport.Width).Append('x').Append(input.Viewport.Height)
            .Append('@').Append(input.Viewport.Dpi)
            .Append('|').Append(gather.Light is { } light ? light.CacheToken : "no-light")
            .Append('|').Append(gather.Plan.ProfileId)
            .Append('|').Append(pageField?.Width ?? 0).Append('x').Append(pageField?.Height ?? 0);

        foreach (var pair in faces.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            builder.Append('|').Append(pair.Key).Append(':').Append(pair.Value.Fingerprint);
        }

        return SurfaceFrameContract.Fingerprint(builder.ToString());
    }

    private static IReadOnlyList<string> DegradationsDistinct(List<string> values)
    {
        if (values.Count == 0) return Array.Empty<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(values.Count);
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (seen.Add(value)) result.Add(value);
        }

        return result;
    }
}
