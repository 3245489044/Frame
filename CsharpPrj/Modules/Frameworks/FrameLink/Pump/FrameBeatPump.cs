#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Modules.Frameworks.FrameLink.Beat;
using Modules.Frameworks.FrameLink.Pairing;
using Modules.Frameworks.FrameLink.Reasons;
using Modules.Hardware.Graphics;
using Modules.Hardware.Scheduling;

namespace Modules.Frameworks.FrameLink.Pump;

/// <summary>
/// 帧泵（**载体无关**）：缓存 → 准入 → 提交 → 呈现 → 配对 → 落位 的九相位编排。
/// <para>宿主只提供三样东西：作业形状（<see cref="IFrameBeatJob{TRequest}"/>）、跨边界端口
/// （<see cref="IFrameBeatPort{TRequest,TFrame}"/>）、帧→像素转换（<see cref="IFrameBeatDecoder{TFrame,TResident}"/>）。
/// 缓存容量、冷却/在途/槽额度、瞬态/取消判据、日志出口全部由构造参数注入，本类不内置业务数字与词表。</para>
/// <para>失败返回 null + 逐卡原因（禁静默空位图）；取消记「未完成」，不记失败。</para>
/// </summary>
/// <typeparam name="TJob">渲染作业（实现 <see cref="IFrameBeatJob{TRequest}"/>）。</typeparam>
/// <typeparam name="TRequest">跨边界请求。</typeparam>
/// <typeparam name="TFrame">端口返回的帧。</typeparam>
/// <typeparam name="TResident">常驻像素（可释放；由宿主决定是 Bitmap 还是别的载体类型）。</typeparam>
public sealed class FrameBeatPump<TJob, TRequest, TFrame, TResident>
    where TJob : class, IFrameBeatJob<TRequest>
    where TResident : class, IDisposable
{
    private readonly FrameRetention<string, TResident> _frames;
    private readonly FrameDeliveryLedger _delivery;

    /// <summary>
    /// 单账影子：与 <see cref="_delivery"/> 双写，只读它出差异（S2-a）。
    /// <para>旧账仍是唯一真值；本账没有回写路径。差异为 0 后才切换为唯一写者。</para>
    /// </summary>
    private readonly FrameSubjectLedger _subjects;
    private readonly IFrameBeatDecoder<TFrame, TResident> _decoder;
    private readonly Func<TFrame, string> _frameTokenOf;
    private readonly IFrameBeatPolicy _policy;
    private readonly IFrameBeatObserver _observer;
    private readonly int _submitItemsPerSlot;
    private readonly Func<int, int, int, int>? _slotCapacityOf;
    private readonly string _beatLane;

    /// <summary>
    /// 帧 side 的 producer 身份读取（宿主类型形状；null ⇒ 全部按空处理，退回 token 判等）。
    /// <para>与 <c>FrameTokenOf</c> 分开：token 是「内容是什么」，subject 是「帧属于哪张卡」。</para>
    /// </summary>
    public Func<TFrame, string>? FrameSubjectOf { get; set; }

    private int _renderRequests;
    private int _portMissing;
    // 周期账计数（只增；不进判定）：拍数 / 卡-拍数 / 真正跨边界的端口调用数。
    private long _beatCalls;
    private long _cardBeats;
    private long _portCalls;

    /// <summary>最近一次失败/节奏原因（诊断；逐卡原因以 <see cref="Run"/> 的 out 为准）。</summary>
    public string LastReason { get; private set; } = "not-requested";

    /// <summary>宿主诊断写点：记录一条不属于本拍结账的原因（例：请求光帧与注册光帧不一致）。</summary>
    public void NoteDiagnostic(string reason) => LastReason = reason;

    /// <summary>本线程唯一的帧泵：相位表只登记一次，账本每拍新建（<see cref="IFramePump.Start"/> 声明额度）。</summary>
    [ThreadStatic] private static IFramePump? _beatPump;

    /// <summary>当前正在推进的一拍（本线程内同步执行，相位体经它取数据）。</summary>
    [ThreadStatic] private static Beat? _activeBeat;

    /// <summary>构造帧泵（实例态：缓存与账本随实例，宿主决定进程内唯一还是按域多份）。</summary>
    /// <param name="options">容量/节奏声明（数值由宿主给）。</param>
    /// <param name="decoder">帧→常驻像素。</param>
    /// <param name="frameTokenOf">帧自带 token 读取（异步 FIFO 下的真实内容身份）。</param>
    /// <param name="policy">节奏词表与判据。</param>
    /// <param name="observer">日志/状态出口。</param>
    /// <param name="costOf">常驻像素的字节代价（保留表淘汰用）。</param>
    public FrameBeatPump(
        FrameBeatPumpOptions options,
        IFrameBeatDecoder<TFrame, TResident> decoder,
        Func<TFrame, string> frameTokenOf,
        IFrameBeatPolicy policy,
        IFrameBeatObserver observer,
        Func<TResident, long> costOf)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(frameTokenOf);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(observer);
        ArgumentNullException.ThrowIfNull(costOf);

        _frames = new FrameRetention<string, TResident>(options.Retention, costOf);
        _delivery = new FrameDeliveryLedger(options.Delivery);
        _subjects = new FrameSubjectLedger(options.Delivery);
        _decoder = decoder;
        _frameTokenOf = frameTokenOf;
        _policy = policy;
        _observer = observer;
        _submitItemsPerSlot = Math.Max(1, options.SubmitItemsPerSlot);
        _slotCapacityOf = options.SlotCapacityOf;
        _beatLane = options.BeatLane;
    }

    /// <summary>跨拍累计：实际向端口发起的渲染次数。</summary>
    public int RenderRequests => Volatile.Read(ref _renderRequests);

    /// <summary>本实例累计执行过的帧泵拍数（每次 <see cref="Run"/> 且卡数 &gt; 0 记 1）。</summary>
    public long BeatCalls => Interlocked.Read(ref _beatCalls);

    /// <summary>本实例累计处理过的卡-拍数（每拍每张非空作业记 1；含缓存命中）。</summary>
    public long CardBeats => Interlocked.Read(ref _cardBeats);

    /// <summary>本实例累计真正跨引擎边界的端口调用次数（单卡一次 / 批量一次；含失败调用）。</summary>
    public long PortCalls => Interlocked.Read(ref _portCalls);

    /// <summary>帧缓存命中次数。</summary>
    public int CacheHits => unchecked((int)_frames.Hits);

    /// <summary>活体缓存合计字节。</summary>
    public long CacheBytes => _frames.Bytes;

    /// <summary>退役区合计字节。</summary>
    public long RetiredBytes => _frames.RetiredBytes;

    /// <summary>活体缓存条数。</summary>
    public int CacheCount => _frames.Count;

    /// <summary>因预算被淘汰的帧数（累计）。</summary>
    public long CacheEvictions => _frames.Evictions;

    /// <summary>单张超预算、独占缓存的次数（累计）。</summary>
    public long CacheRejections => _frames.Rejections;

    /// <summary>活体缓存字节峰值。</summary>
    public long PeakCacheBytes => _frames.PeakBytes;

    /// <summary>缓存字节预算（可写；测试/对照用）。</summary>
    public long CacheByteLimit
    {
        get => _frames.ByteBudget;
        set => _frames.ByteBudget = value;
    }

    /// <summary>因「回读帧不属于本卡请求」而拒绝交付的次数。</summary>
    public long PairRejections => _delivery.Mismatched;

    /// <summary>仍在宽限期内、会阻塞同键重提交的在途键数。</summary>
    public int ResubmitInFlight => _delivery.ActiveInFlightCount;

    /// <summary>当前受节奏跟踪的内容键数。</summary>
    public int TransientBudgetCount => _delivery.TrackedKeyCount;

    /// <summary>单账影子的 subject 行数（诊断：应与「窗口 × 角色」同阶，不随 resize 增长）。</summary>
    public int SubjectLedgerCount => _subjects.Count;

    /// <summary>
    /// 读一个请求的**最近一次结论**（只读投影；不存在 ⇒ false）。
    /// <para>供宿主把「回读被拒 / 建面失败 / 未就绪」与原因码区分开，避免只凭 <c>frame-not-ready</c> 猜环节。</para>
    /// </summary>
    public bool TrySubjectState(string domain, string token, out FrameSubjectState state)
        => _subjects.TryState(Beat.CacheKey(domain, token), out state);

    /// <summary>当前在途（已记未就绪、等跨拍重试）的键数。</summary>
    public int PendingRenderCount => _delivery.InFlightCount;

    /// <summary>测试/排障：清空交付账本的运行态（在途/冷却/连续计数/槽窗口），不触碰帧保留。</summary>
    public void ResetTransientBudgets() => _delivery.Reset();

    /// <summary>进入一个新的 compose 帧（由合成器每帧调用一次）：尺寸槽额度按帧重置，而非按逐卡 RunOne 拍。</summary>
    public void BeginFrame() => _delivery.BeginFrame();

    /// <summary>清空帧缓存（换肤/测试）。延迟一代释放。</summary>
    public void ClearCache() => _frames.Clear();

    /// <summary>
    /// 推进一拍：单卡与批量共用同一相位表（单卡 = 只有一张候选）。
    /// <paramref name="port"/> 为 null 或本拍全部卡失败 ⇒ 结果 null + 逐卡原因。
    /// </summary>
    public TResident?[] Run(
        IReadOnlyList<TJob?> jobs, IFrameBeatPort<TRequest, TFrame>? port, object? context, out string[] reasons)
    {
        var detailed = RunDetailed(jobs, port, context, out reasons);
        var results = new TResident?[detailed.Length];
        for (var i = 0; i < detailed.Length; i++) results[i] = detailed[i].Pixels;
        return results;
    }

    /// <summary>推进一拍并带回逐卡回执（像素 + 产出它的帧令牌）：宿主据此区分本拍兑现与上一拍像素。</summary>
    public FrameBeatResult<TResident>[] RunDetailed(
        IReadOnlyList<TJob?> jobs, IFrameBeatPort<TRequest, TFrame>? port, object? context, out string[] reasons)
    {
        var count = jobs?.Count ?? 0;
        var results = new TResident?[count];
        var receipts = new FrameDeliveryReceipt[count];
        reasons = new string[count];
        if (count == 0) return Array.Empty<FrameBeatResult<TResident>>();

        Interlocked.Increment(ref _beatCalls);

        if (port is null)
        {
            NotePortState(missing: true, context);
            for (var i = 0; i < count; i++) reasons[i] = _policy.Codes.PortMissing;
            LastReason = _policy.Codes.PortMissing;
            return PackResults(results, receipts);
        }

        NotePortState(missing: false, context);

        var beat = new Beat(
            jobs!, count, port, results, reasons, receipts, _submitItemsPerSlot, _slotCapacityOf, context);
        var pump = BeatPump();
        _activeBeat = beat;
        try
        {
            pump.Start(new FramePumpOptions
            {
                Profile = HardwareProfile.Unspecified,
                Phases = FrameBeatQuotas.Create(_beatLane, beat.SubmitCeiling),
            });
            // 本拍结账：报告交给**这一拍**的账（按拍交接对象），不留在本线程静态上。
            if (pump.PumpThrough(FramePhase.Present) is { } report)
                FrameBeatAccounts.Current.Publish(report);
        }
        finally
        {
            _activeBeat = null;
        }

        return PackResults(results, receipts);
    }

    private static FrameBeatResult<TResident>[] PackResults(
        TResident?[] results, FrameDeliveryReceipt[] receipts)
    {
        var packed = new FrameBeatResult<TResident>[results.Length];
        for (var i = 0; i < results.Length; i++) packed[i] = new FrameBeatResult<TResident>(results[i], receipts[i]);
        return packed;
    }

    /// <summary>单卡便捷入口（内部仍走同一拍）。</summary>
    public TResident? RunOne(TJob job, IFrameBeatPort<TRequest, TFrame>? port, object? context, out string reason)
        => RunOneDetailed(job, port, context, out reason, out _);

    /// <summary>单卡便捷入口（带像素来源回执）：与 <see cref="RunOne"/> 同一拍、同一相位表。</summary>
    public TResident? RunOneDetailed(
        TJob job, IFrameBeatPort<TRequest, TFrame>? port, object? context, out string reason,
        out FrameDeliveryReceipt receipt)
    {
        var results = RunDetailed(new[] { job }, port, context, out var reasons);
        reason = reasons.Length > 0 ? reasons[0] ?? string.Empty : string.Empty;
        if (results.Length == 0)
        {
            receipt = FrameDeliveryReceipt.None;
            return null;
        }

        receipt = results[0].Receipt;
        return results[0].Pixels;
    }

    /// <summary>端口可用性只按**状态迁移**发证据：进入 missing 发一条、恢复发一条，中间不重复。</summary>
    private void NotePortState(bool missing, object? context)
    {
        var previous = Interlocked.Exchange(ref _portMissing, missing ? 1 : 0);
        if ((previous == 1) == missing) return;
        _observer.PortState(missing, Volatile.Read(ref _renderRequests), context);
    }

    private IFramePump BeatPump()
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

    /// <summary>Input：本拍起点（缓存账心跳 + 交付账本拍号前进）。</summary>
    private void InputPhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var tally = _delivery.Tally;
        _observer.CacheHeartbeat(new FrameBeatCacheStats(
            Volatile.Read(ref _renderRequests),
            CacheHits,
            CacheCount,
            CacheBytes,
            RetiredBytes,
            CacheEvictions,
            CacheRejections,
            PeakCacheBytes,
            PairRejections,
            tally.Delivered,
            tally.NotReady,
            tally.Rejected,
            tally.Cancelled,
            _beatPump?.LastReport?.TotalElapsedMs ?? 0d),
            _activeBeat?.Context);
        _delivery.BeginBeat();
        _subjects.BeginBeat();
    }

    /// <summary>
    /// Derive：本拍每张卡的处置前置（缓存 → 冷却 → 在途），并把可提交的卡收进候选。
    /// <para><b>实现顺序就是缓存优先</b>：缓存命中意味着这一帧已可交付；冷却不得把缓存帧一并压住。</para>
    /// </summary>
    private void DerivePhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;
        for (var i = 0; i < beat.Count; i++)
        {
            if (beat.Jobs[i] is not { } job) continue;

            Interlocked.Increment(ref _cardBeats);
            var budgetKey = Beat.BudgetKey(job);
            var cacheKey = Beat.CacheKey(job.Domain, job.Token);
            var plan = new FramePlan(budgetKey, cacheKey, Requested: true);
            if (_frames.TryGet(cacheKey, out var cached))
            {
                _delivery.ClearBackoff(cacheKey, budgetKey);
                _subjects.Apply(plan, FrameObserved.Of(FrameSubjectVerdict.Cleared));
                beat.Results[i] = cached;
                beat.Receipts[i] = FrameDeliveryReceipt.Cache(job.Token);
                continue;
            }

            var legacyCooldown = _delivery.InCooldown(budgetKey);
            var ledgerCooldown = _subjects.InCooldown(budgetKey);
            ReportDivergence(budgetKey, string.Empty, FrameLedgerFacet.Cooldown, legacyCooldown, ledgerCooldown);
            if (legacyCooldown)
            {
                beat.Reasons[i] = _policy.Codes.Cooldown;
                LastReason = _policy.Codes.Cooldown;
                continue;
            }

            // 在途（T4）：引擎回「未就绪」= 上一份同 token 请求仍在画。宽限期内不占尺寸额度、不重提交。
            var legacyInFlight = _delivery.InFlightBlocks(cacheKey);
            var ledgerInFlight = _subjects.InFlightBlocks(cacheKey);
            ReportDivergence(budgetKey, cacheKey, FrameLedgerFacet.InFlight, legacyInFlight, ledgerInFlight);
            if (legacyInFlight)
            {
                beat.Reasons[i] = _policy.Codes.NotReady;
                LastReason = _policy.Codes.NotReady;
                continue;
            }

            beat.AddCandidate(i, budgetKey);
        }
    }

    /// <summary>
    /// PlanVisibility：按额度桶取本拍额度（<see cref="FrameDeliveryLedger.ReserveSlots"/> 是唯一写点），
    /// 未获额度的卡本拍不跨边界，下一拍按游标优先。
    /// </summary>
    private void PlanVisibilityPhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;
        foreach (var slot in beat.Slots)
        {
            // 同尺寸槽内先按优先级取候选（稳定排序）：玻璃卡排到本拍额度前段，普通卡补足余量。
            // 游标仍按整组轮转，低优先级不会永久饿死；玻璃卡命中缓存后不再进入本相位。
            var candidates = beat.OrderedCandidates(slot.Value);
            var groupSize = candidates.Count;
            var allowed = _delivery.ReserveSlots(slot.Key, groupSize, beat.CapacityOf(slot.Key), out var start);

            var ordinal = 0;
            foreach (var index in candidates)
            {
                var offset = ((ordinal - start) % groupSize + groupSize) % groupSize;
                if (offset < allowed)
                {
                    beat.Admit(index);
                }
                else
                {
                    beat.Reasons[index] = _policy.Codes.SlotPaced;
                    LastReason = _policy.Codes.SlotPaced;
                }

                ordinal++;
            }
        }
    }

    /// <summary>Encode：把获准的卡编成一次请求列表。</summary>
    private void EncodePhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;
        for (var k = 0; k < beat.Admitted.Count; k++)
        {
            var job = beat.Jobs[beat.Admitted[k]]!;
            beat.Requests.Add(job.Request);
        }
    }

    /// <summary>
    /// Submit：跨边界（单卡 = 单请求端口，批量 = 一次批量端口）+ 按 token 认领。
    /// <para>取消按 <see cref="OperationCanceledException"/> 识别：本拍记为未完成，不上抛、不记失败。</para>
    /// </summary>
    private void SubmitPhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;
        if (beat.Requests.Count == 0) return;

        var allowed = budget.ItemsAllowed is { } cap ? Math.Min(cap, beat.Requests.Count) : beat.Requests.Count;
        if (allowed < beat.Requests.Count)
        {
            // 额度耗尽：余下的卡本拍不跨边界（显式原因，不静默丢）。
            for (var k = allowed; k < beat.Admitted.Count; k++)
            {
                beat.Reasons[beat.Admitted[k]] = _policy.Codes.QuotaItems;
            }

            LastReason = _policy.Codes.QuotaItems;
            beat.TruncateAdmitted(allowed);
        }

        if (allowed == 0) return;

        Interlocked.Add(ref _renderRequests, allowed);
        // 实际提交单位是「获批的卡数」：Encode 记的是 admitted（可能被截断），Submit 才是真正跨边界的量。
        account.Add(BudgetChannel.EncodeDraw, allowed);

        if (beat.IsSingle)
        {
            Interlocked.Increment(ref _portCalls);
            try
            {
                beat.Port.TryRender(beat.Requests[0], out var frame, out var reason);
                beat.Frames = new TFrame?[] { frame };
                beat.BatchReasons = new[] { reason ?? string.Empty };
            }
            catch (OperationCanceledException)
            {
                beat.CancelledInSubmit = true;
            }

            return;
        }

        var frames = new TFrame?[allowed];
        var batchReasons = new string[allowed];
        Interlocked.Increment(ref _portCalls);
        try
        {
            beat.Port.TryRenderMany(beat.Requests, frames, batchReasons);
        }
        catch (OperationCanceledException)
        {
            beat.CancelledInSubmit = true;
        }

        beat.Frames = frames;
        beat.BatchReasons = batchReasons;
    }

    /// <summary>
    /// Present：帧 → 常驻像素 → 保留表落位 → 交付账本判定。
    /// <para>帧先按**实际 token** 落位（下一次同 token 可直接命中），再判定能否交给当前卡：
    /// 异步 FIFO 下这一帧可能属于上一拍/上一尺寸/别的控件，宁可不给，不要给错。</para>
    /// </summary>
    private void PresentPhase(in FramePhaseBudget budget, FramePhaseAccount account)
    {
        var beat = _activeBeat!;

        if (beat.CancelledInSubmit)
        {
            for (var k = 0; k < beat.Admitted.Count; k++)
            {
                var index = beat.Admitted[k];
                var job = beat.Jobs[index]!;
                _delivery.NoteCancelled(
                    Beat.CacheKey(job.Domain, job.Token), job.Token, _beatLane, FramePhase.Submit.ToString());
                _subjects.Apply(
                    new FramePlan(beat.BudgetKeyOf(index), Beat.CacheKey(job.Domain, job.Token), Requested: true),
                    FrameObserved.Of(FrameSubjectVerdict.Cancelled));
                beat.Reasons[index] = _policy.Codes.Cancelled;
                LastReason = _policy.Codes.Cancelled;
                _observer.Cancelled(job.ContentToken, beat.Context);
            }

            return;
        }

        for (var k = 0; k < beat.Admitted.Count; k++)
        {
            var index = beat.Admitted[k];
            var job = beat.Jobs[index]!;
            var frame = beat.FrameAt(k);
            var pairReason = beat.ReasonAt(k);
            var plan = new FramePlan(beat.BudgetKeyOf(index), Beat.CacheKey(job.Domain, job.Token), Requested: true);

            // 取消 = 未完成，不是失败：单独留账，且不触发回退。
            if (_policy.IsCanceled(pairReason))
            {
                _delivery.NoteCancelled(
                    Beat.CacheKey(job.Domain, job.Token), job.Token, _beatLane, FramePhase.Submit.ToString());
                _subjects.Apply(plan, FrameObserved.Of(FrameSubjectVerdict.Cancelled));
                beat.Reasons[index] = _policy.Codes.Cancelled;
                LastReason = _policy.Codes.Cancelled;
                _observer.Cancelled(job.ContentToken, beat.Context);
                continue;
            }

            if (frame is null)
            {
                NoteCardFailure(beat, index, job, pairReason);
                continue;
            }

            var resident = _decoder.Decode(frame, out var decodeReason);
            if (resident is null)
            {
                beat.Reasons[index] = string.IsNullOrEmpty(decodeReason)
                    ? _policy.Codes.BitmapConversionFailed
                    : decodeReason;
                LastReason = beat.Reasons[index];
                _observer.Degraded(beat.Reasons[index], job.ContentToken, ResubmitInFlight, beat.Context);
                continue;
            }

            // 帧的真正身份 = 帧自带 token；未回填 ⇒ 沿用请求 token（既有兼容语义）。
            var frameToken = _frameTokenOf(frame);
            var actualToken = string.IsNullOrEmpty(frameToken) ? job.Token : frameToken;

            // 先按实际 token 落位：错位帧也不丢像素（它按自己的 token 进缓存）。
            var stored = _frames.Add(Beat.CacheKey(job.Domain, actualToken), resident);

            var requestKey = Beat.CacheKey(job.Domain, job.Token);
            var frameSubject = FrameSubjectOf is null ? string.Empty : FrameSubjectOf(frame);
            if (!FrameTokenPairing.Claims(job.Token, frameToken, job.SubjectKey, frameSubject))
            {
                _delivery.NoteMismatch(requestKey, job.Token, _beatLane);
                _subjects.Apply(plan, FrameObserved.Of(FrameSubjectVerdict.Mismatched));
                beat.Reasons[index] = _policy.Codes.NotReady;
                LastReason = _policy.Codes.NotReady;
                _observer.Pending(_policy.Codes.NotReady, job.ContentToken, beat.Context);
                continue;
            }

            // 引擎未回填帧 token ⇒ 兼容语义放行；该路径必须可数（否则错帧缺口在诊断里不可见）。
            if (string.IsNullOrEmpty(frameToken)) _delivery.NoteEmptyTokenClaim();

            _delivery.NoteDelivered(requestKey, beat.BudgetKeyOf(index), job.Token, _beatLane);
            _subjects.Apply(plan, FrameObserved.Of(FrameSubjectVerdict.Delivered));
            beat.Results[index] = stored;
            // 回执 = 这一帧的真正身份（owner 认领时它可能不等于本拍请求 token）。
            beat.Receipts[index] = new FrameDeliveryReceipt(job.Token, frameToken, frameSubject);
            LastReason = string.Empty;
        }
    }

    /// <summary>按卡归因失败：节奏类进交付账本（软/硬限决定措辞与冷却），其余记一条降级。</summary>
    private void NoteCardFailure(Beat beat, int index, TJob job, string failure)
    {
        failure = string.IsNullOrEmpty(failure) ? _policy.Codes.EngineFrameMissing : failure;
        beat.Reasons[index] = failure;
        LastReason = failure;

        var cacheKey = Beat.CacheKey(job.Domain, job.Token);
        var budgetKey = beat.BudgetKeyOf(index);
        var plan = new FramePlan(budgetKey, cacheKey, Requested: true);

        // 首拍 Warming：本拍已提交、首帧未完成。只记「未完成」，不登记在途。
        if (_policy.IsWarming(failure))
        {
            _delivery.NotePending(job.Token, _beatLane, failure);
            _subjects.Apply(plan, FrameObserved.Of(FrameSubjectVerdict.Warming));
            _observer.Pending(failure, job.ContentToken, beat.Context);
            return;
        }

        if (_policy.IsTransient(failure))
        {
            var escalation = _delivery.NoteNotReady(cacheKey, budgetKey, job.Token, _beatLane, failure);
            _subjects.Apply(plan, FrameObserved.Of(FrameSubjectVerdict.NotReady, _delivery.FrameId));
            switch (escalation)
            {
                case FrameDeliveryEscalation.Retry:
                    _observer.Pending(failure, job.ContentToken, beat.Context);
                    return;
                case FrameDeliveryEscalation.Degrade:
                    // 升级码必须与读侧同一分段语法（FrameReasonLine 按 '|' 分段）：用 ':' 会让
                    // 下游把「升级后的节奏问题」当成硬故障（2026-11-30 16:36:10.624 实证）。
                    beat.Reasons[index] = _policy.Codes.DegradeEscalation
                                          + FrameReasonLine.SegmentSeparator + failure;
                    _observer.Degraded(beat.Reasons[index], job.ContentToken, ResubmitInFlight, beat.Context);
                    return;
                default:
                    _observer.Degraded(failure, job.ContentToken, ResubmitInFlight, beat.Context);
                    return;
            }
        }

        _delivery.NoteRejected(job.Token, _beatLane, failure);
        _subjects.Apply(plan, FrameObserved.Of(FrameSubjectVerdict.Rejected));
        _observer.Degraded(failure, job.ContentToken, ResubmitInFlight, beat.Context);
    }

    /// <summary>
    /// 影子对拍（S2-a）：同一 subject 同一判据，新旧答案不同才发一条；相同则不产生任何开销。
    /// <para>旧账仍是真值：本方法之后的分支仍按旧账走。</para>
    /// </summary>
    private void ReportDivergence(
        string subject, string inFlight, FrameLedgerFacet facet, bool legacy, bool ledger)
    {
        if (legacy == ledger) return;
        if (_observer is not IFrameLedgerDivergenceSink sink) return;
        sink.Divergence(new FrameLedgerDivergence(subject, inFlight, facet, legacy, ledger), _activeBeat?.Context);
    }

    /// <summary>本拍的一帧状态（单卡与批量同构；只活在一次 <see cref="Run"/> 内）。</summary>
    private sealed class Beat
    {
        private readonly Dictionary<string, int> _groups = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<int>> _slots = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _capacities = new(StringComparer.Ordinal);
        private readonly Func<int, int, int, int>? _slotCapacityOf;
        private readonly List<string> _budgetKeys = new();

        public Beat(
            IReadOnlyList<TJob?> jobs, int count, IFrameBeatPort<TRequest, TFrame> port,
            TResident?[] results, string[] reasons, FrameDeliveryReceipt[] receipts, int submitItemsPerSlot,
            Func<int, int, int, int>? slotCapacityOf, object? context)
        {
            Jobs = jobs;
            Count = count;
            Port = port;
            Results = results;
            Reasons = reasons;
            Receipts = receipts;
            Context = context;
            _slotCapacityOf = slotCapacityOf;
            _budgetKeys.Capacity = count;

            // 预扫：按尺寸槽统计本拍卡数（缓存命中也计入组大小），供轮转取起点使用。
            var ceiling = 0;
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
                if (_groups[slotKey] == 1)
                {
                    var capacity = ResolveCapacity(job, submitItemsPerSlot);
                    _capacities[slotKey] = capacity;
                    ceiling += capacity;
                }
            }

            SubmitCeiling = Math.Max(1, ceiling);
        }

        /// <summary>
        /// 该尺寸槽的本拍容量：端口上报优先（设备侧回读深度是唯一真源），
        /// 端口不可用/返回 ≤0 时回退构造声明。
        /// </summary>
        private int ResolveCapacity(TJob job, int fallback)
        {
            if (_slotCapacityOf is null) return Math.Max(1, fallback);
            var capacity = _slotCapacityOf(job.PixelWidth, job.PixelHeight, job.Dpi);
            return capacity > 0 ? capacity : Math.Max(1, fallback);
        }

        /// <summary>该尺寸槽的本拍容量（PlanVisibility 与额度账同源）。</summary>
        public int CapacityOf(string slotKey)
            => _capacities.TryGetValue(slotKey, out var capacity) ? capacity : 1;

        public IReadOnlyList<TJob?> Jobs { get; }

        public int Count { get; }

        public IFrameBeatPort<TRequest, TFrame> Port { get; }

        public TResident?[] Results { get; }

        public string[] Reasons { get; }

        /// <summary>本拍逐卡回执（像素来源令牌；与 <see cref="Results"/> 同序同源）。</summary>
        public FrameDeliveryReceipt[] Receipts { get; }

        /// <summary>本拍宿主上下文（不透明；本工程只透传给 observer）。</summary>
        public object? Context { get; }

        /// <summary>本拍提交条目额度的上限（= 尺寸槽数 × 每槽额度）。</summary>
        public int SubmitCeiling { get; }

        public bool IsSingle => Count == 1;

        public IReadOnlyDictionary<string, List<int>> Slots => _slots;

        public List<int> Admitted { get; } = new();

        public List<TRequest> Requests { get; } = new();

        public TFrame?[] Frames { get; set; } = Array.Empty<TFrame?>();

        public string[] BatchReasons { get; set; } = Array.Empty<string>();

        public bool CancelledInSubmit { get; set; }

        public TFrame? FrameAt(int index) => index < Frames.Length ? Frames[index] : default;

        public string ReasonAt(int index) => index < BatchReasons.Length ? BatchReasons[index] : string.Empty;

        /// <summary>
        /// 本拍该槽的候选顺序：按作业优先级降序、同优先级保持原卡序（稳定）。
        /// <para>额度仍由 <see cref="FrameDeliveryLedger.ReserveSlots"/> 单点裁决；本方法只决定谁排在额度前段。</para>
        /// </summary>
        public IReadOnlyList<int> OrderedCandidates(IReadOnlyList<int> indices)
        {
            if (indices.Count <= 1) return indices;

            // 无优先级轴 ⇒ 保持原序（不分配）；有玻璃卡时才做一次稳定排序。
            var prioritized = false;
            for (var i = 0; i < indices.Count; i++)
            {
                if (Jobs[indices[i]]!.Priority > 0)
                {
                    prioritized = true;
                    break;
                }
            }

            return prioritized ? indices.OrderByDescending(index => Jobs[index]!.Priority).ToList() : indices;
        }

        public string BudgetKeyOf(int index) => _budgetKeys[index];

        public void AddCandidate(int index, string budgetKey)
        {
            var slotKey = SlotPaceKey(Jobs[index]!);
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

        public static string CacheKey(string domain, string token)
            => string.IsNullOrEmpty(domain) ? token : domain + "|" + token;

        /// <summary>节奏键：域 | 角色 | 内容。</summary>
        public static string BudgetKey(TJob job)
            => CacheKey(
                job.Domain,
                (string.IsNullOrEmpty(job.Role) ? "-" : job.Role) + "|" +
                (string.IsNullOrEmpty(job.ContentToken) ? "no-content" : job.ContentToken));

        /// <summary>
        /// 额度桶键（**唯一口径**）= 尺寸槽（<c>WxH@Dpi</c>）；带 owner 时再加 <c>|subject</c>。
        /// <para>为什么额度必须按尺寸槽：设备侧的离屏目标与回读 FIFO 都是每尺寸槽的资源，
        /// 每槽深度只有 2；预热也要求同一槽在预热上限内拿到下一拍。按角色合并会把一个窗口
        /// 的所有尺寸槽压进「2 条/窗口」的份额，大部分槽永远等不到第二拍（warm-stall）。</para>
        /// <para>为什么 owner 要进键：回读泳道已按「卡」收敛（一卡一条 FIFO），容量 2 是**每卡**的
        /// 深度；若仍按纯尺寸分桶，同尺寸 N 张卡会共享 2 个名额，其余卡每拍被 slot-paced，
        /// 回到「靠时间错开」。带 owner 后每张卡各自成组（组大小 1），每拍都能提交并读回自己那一帧。</para>
        /// <para>节奏/冷却/在途另有 <see cref="BudgetKey"/>（域|角色|内容），两者不得混用。</para>
        /// </summary>
        private static string SlotPaceKey(TJob job)
        {
            var size = job.PixelWidth + "x" + job.PixelHeight + "@" + job.Dpi;
            var subject = job.SubjectKey;
            return CacheKey(job.Domain, string.IsNullOrEmpty(subject) ? size : size + "|" + subject);
        }
    }
}
