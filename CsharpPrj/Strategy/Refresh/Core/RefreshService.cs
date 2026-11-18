using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Strategy.Refresh.Model;
using Strategy.Refresh.Ports;

namespace Strategy.Refresh.Core
{
    /// <summary>
    /// 刷新编排面（L1，**唯一入口**）：三车道调度 + 渲染产物 + 版本/指纹仲裁 + 写落地 + 反馈状态。
    /// <para>页面 Pull / 宿主 Push / 手动刷新统一经 <see cref="ExecuteAsync"/>；不再暴露 RenderAsync / CommitAsync 等旁路入口。</para>
    /// </summary>
    public sealed class RefreshService : IDisposable
    {
        /// <summary>通道推送出口（宿主注入）：scopes=null 表示全量；返回 false = 未送达。</summary>
        public delegate Task<bool> ChannelPush(IReadOnlyCollection<string>? scopes, CancellationToken ct);

        private readonly RefreshScheduler _scheduler;
        private readonly RefreshArbiter _arbiter;
        private readonly IRefreshStore _store;
        private readonly IFingerprint _fingerprint;
        private readonly RefreshSchedulerOptions _options;
        private readonly RefreshBeatOwnership _beats = new();
        private readonly Action<string, object?>? _diagnostics;
        private long _unchangedDeliveries;

        /// <summary>
        /// 高频早退轨迹的汇总窗口：<see cref="RefreshOutcome.Unchanged"/> 类早退（version-same / beat-suppressed）
        /// 由页面轮询驱动，产生频率与业务无关；逐事件落盘等于用日志描述「什么都没发生」。
        /// </summary>
        private const int TrajectoryFoldMs = 300_000;

        private readonly object _trajectoryGate = new();

        /// <summary>按 reason 分账的早退轨迹：(上次放行时刻, 待回填条数)。低频原因不经过此表。</summary>
        private readonly Dictionary<string, (long LastMs, int Pending)> _trajectoryFold = new(StringComparer.Ordinal);

        /// <summary>
        /// 日志载荷单点：<see cref="long.MinValue"/> 是本模块「尚未交付」的哨兵，落日志须显示 <c>"-"</c>
        /// 而不是 <c>-9223372036854775808</c>（哨兵外泄不可判读）。
        /// </summary>
        internal static object VersionForLog(long version)
            => version == long.MinValue ? "-" : version;

        public RefreshService(
            ChannelPush push,
            IRefreshSink sink,
            IInFlightSource? inFlightSource = null,
            IRefreshStore? store = null,
            IFingerprint? fingerprint = null,
            IStallPolicy? stallPolicy = null,
            RefreshSchedulerOptions? options = null,
            IRefreshClock? clock = null,
            Action<string, object?>? diagnostics = null)
        {
            ArgumentNullException.ThrowIfNull(push);
            ArgumentNullException.ThrowIfNull(sink);

            _diagnostics = diagnostics;
            _options = options ?? new RefreshSchedulerOptions();
            _fingerprint = fingerprint ?? Fnv1aFingerprint.Default;
            _store = store ?? new InMemoryRefreshStore(_options);
            _arbiter = new RefreshArbiter(_store, sink);
            _scheduler = new RefreshScheduler(
                _options,
                (scopes, token) => push(scopes, token),
                inFlightSource,
                _store,
                stallPolicy,
                // P0-3：调度器诊断与早退轨迹走同一通道（单源）；映射为受控 reason = scheduler-state。
                onDiagnostics: diagnostics is null
                    ? null
                    : d => diagnostics("刷新轨迹", new
                    {
                        slot = d.SlotKey,
                        trigger = d.LastTrigger.ToString(),
                        reason = "scheduler-state",
                        outcome = d.LastOutcome.ToString(),
                        version = VersionForLog(d.LastVersion),
                        noChange = d.ConsecutiveNoChange,
                        deliveryFailures = d.ConsecutiveDeliveryFailures,
                        retrySuspended = d.RetrySuspended,
                        failure = d.Failure?.ToDiagnostic(),
                    }),
                timerFactory: ToTimerFactory(clock));

            // 定时器拍异常必须可见：OnTick 是 fire-and-forget，未观察异常只会在 GC 时进
            // UnobservedTaskException（默认静默、不终止进程），「跑了但炸了」会看起来像「没动」。
            // 透传宿主诊断通道，键 refresh.tick.fault（与「被闸挡住」的计数 SkippedTicks 分开）。
            _scheduler.TickFaulted += error => diagnostics?.Invoke(
                "refresh.tick.fault",
                new { error = error.GetType().Name, message = error.Message });

            // P0-4：登记面单一真源 —— 源清单只存在 Registry，变化事件由 Registry 直连调度器标脏，
            // 调度器不再保存第二份「已登记源」。
            Registry = new RefreshRegistry((scope, priority) => _scheduler.MarkDirty(scope, priority));
        }

        public RefreshRegistry Registry { get; }

        public IRefreshStore Store => _store;

        public IFingerprint Fingerprint => _fingerprint;

        public bool IsRunning => _scheduler.IsRunning;

        public long PushCount => _scheduler.PushCount;

        public long UnchangedDeliveries => Interlocked.Read(ref _unchangedDeliveries);

        /// <summary>被「一拍一票」拦下的重复拍数（同一 slot + 同一 traceId 的第二次请求；已在渲染前早退）。</summary>
        public long SuppressedDuplicateBeats => _beats.SuppressedCount;

        public long SuppressedHeartbeats => _scheduler.SuppressedHeartbeats;

        public bool RegisterSource(RefreshDescriptor descriptor, IRefreshSource source)
        {
            // 登记 / 换实例停旧源 / 事件接线全部由 Registry 单源完成；运行中登记 ⇒ 立即启动新源。
            var added = Registry.RegisterSource(descriptor, source);
            if (added && IsRunning) source.Start();
            return added;
        }

        public bool UnregisterSource(IRefreshSource source) => Registry.UnregisterSource(source);

        public bool RegisterRenderer(IRefreshRenderer renderer) => Registry.RegisterRenderer(renderer);

        /// <summary>绑定：起表 + 启动已登记源（源清单唯一来自 Registry）。</summary>
        public void Attach()
        {
            foreach (var source in Registry.Sources()) source.Start();
            _scheduler.Start();
        }

        public void Detach() => _scheduler.Stop();

        public void Start() => _scheduler.Start();

        public void Stop() => _scheduler.Stop();

        public void EnableIdlePolling(int intervalMs = RefreshContract.FallbackPollMs, string? scopeKey = null)
            => _scheduler.EnableIdlePolling(intervalMs, scopeKey);

        public void MarkDirty() => _scheduler.MarkDirty();

        public void MarkDirty(string? scopeKey) => _scheduler.MarkDirty(scopeKey);

        public void MarkDirty(string? scopeKey, RefreshPriority priority) => _scheduler.MarkDirty(scopeKey, priority);

        public Task<bool> TickAsync() => _scheduler.TickAsync();

        /// <summary>等在飞一拍结束（帧边界；被重入闸挡回的调用方据此立即重试，见 E-05）。</summary>
        public Task WaitForTickIdleAsync() => _scheduler.WaitForTickIdleAsync();

        public Task<bool> PushOnceAsync(CancellationToken ct = default) => _scheduler.PushOnceAsync(ct);

        /// <summary>
        /// 执行一次完整刷新周期：渲染产物 → 版本/指纹裁决 → 单飞交付 → 推进/记录反馈状态。
        /// <para>异常 / 空指纹 / 渲染失败一律收敛为 <see cref="RefreshOutcome.Failed"/>，不向调用方抛出。</para>
        /// <para>唯一例外是<b>外部取消</b>：<c>ct</c> 已取消时收敛为 <see cref="RefreshOutcome.Cancelled"/>
        /// （未完成）——留账、不计失败身份、不清失败账、不抛。取消是外部意图，不是判据判错。</para>
        /// </summary>
        public async Task<RefreshCycleResult> ExecuteAsync(
            RefreshRequest request,
            RefreshTrigger trigger,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            // 直接调用（非调度器链路）也带上车道；调度器已置入时 Enter 不覆盖（真实车道优先）。
            using var cycle = RefreshCycleContext.Enter(trigger);
            var started = _options.UtcNow();
            var slot = request.SlotKey;

            // 一拍一票（唯一拍所有权）：页面回投的同一 (slot, traceId) 只允许渲染一次。
            // 重复投递（消息重入 / 页面重复回投）⇒ 渲染前早退为 Unchanged，不产生第二次全量重投影。
            // 仅约束 PagePull：Change/Manual/Heartbeat 各有独立驱动语义，不得因拍号复用被吞。
            if (trigger == RefreshTrigger.PagePull && !_beats.TryBegin(slot, request.TraceId))
            {
                var beatState = _store.GetState(slot);
                // P0-3：早退必须留轨迹（否则「一次刷新零写回」不可归因）；高频原因按 5min 汇总（条数不丢）。
                ReportFoldedTrajectory("beat-suppressed", suppressed => new
                {
                    slot, trigger = trigger.ToString(), reason = "beat-suppressed",
                    version = VersionForLog(beatState.LastDeliveredVersion), suppressed,
                });
                return Result(slot, beatState.LastDeliveredVersion, trigger, RefreshOutcome.Unchanged,
                    AcceptDecision.Skip, false, false, false, beatState.LastFingerprint, started, null, null);
            }

            // 版本单源早退（渲染前）：页面回投的 baseVersion 与本槽已交付版本相同 ⇒ 页面已持有该内容，
            // 本拍只做「确认」不做重投影（消掉每拍必然 NextVersion ⇒ 必然 RenderAsync 的白跑）。
            if (request.BaseVersion is long baseVersion)
            {
                var versionState = _store.GetState(slot);
                if (baseVersion == versionState.LastDeliveredVersion)
                {
                    _store.RecordOutcome(slot, versionState.LastDeliveredVersion, RefreshOutcome.Unchanged,
                        versionState.LastFingerprint, null, started);
                    // P0-3：版本相同早退同样留轨迹（reason 受控三值之一）；高频原因按 5min 汇总。
                    ReportFoldedTrajectory("version-same", suppressed => new
                    {
                        slot, trigger = trigger.ToString(), reason = "version-same",
                        version = VersionForLog(versionState.LastDeliveredVersion), suppressed,
                    });
                    return Result(slot, versionState.LastDeliveredVersion, trigger, RefreshOutcome.Unchanged,
                        AcceptDecision.Skip, false, false, false, versionState.LastFingerprint, started, null, null);
                }
            }

            if (trigger is RefreshTrigger.Change or RefreshTrigger.Manual)
                _store.ResetProgress(slot, started);

            long version;
            try
            {
                version = _store.NextVersion(slot);
            }
            catch (Exception ex)
            {
                var failure = ReportException(slot, trigger, "version-alloc", ex);
                return Result(slot, 0, trigger, RefreshOutcome.Failed, AcceptDecision.Apply,
                    false, false, false, string.Empty, started, null, ex, failure);
            }

            RefreshArtifact artifact;
            try
            {
                artifact = await Registry.Renderer(slot).RenderAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
            {
                // 外部取消：不是判据判错。记「未完成」并留账（版本 + 结论 + 原因），
                // 不计失败身份（RecordFailure 不调）、不清失败账、不抛。
                _store.RecordOutcome(slot, version, RefreshOutcome.Cancelled, string.Empty, null, _options.UtcNow());
                _diagnostics?.Invoke("刷新轨迹", new
                {
                    slot, trigger = trigger.ToString(), reason = "canceled",
                });
                return Result(slot, version, trigger, RefreshOutcome.Cancelled, AcceptDecision.Apply,
                    false, false, false, string.Empty, started, null, ex, null);
            }
            catch (OperationCanceledException ex)
            {
                // 内部取消（车道/相位预算）≠ 外部取消，也 ≠ 渲染异常：单列失败身份，
                // 避免所有内部取消都被压成同一个 render-threw，导致阶段/异常类型全部不可读。
                // 仍记 Failed（不改变调度重试语义），但失败码可区分「取消」与「渲染抛错」。
                var failure = ReportException(slot, trigger, "render-canceled", ex);
                _store.RecordOutcome(slot, version, RefreshOutcome.Failed, string.Empty, null, _options.UtcNow());
                _store.RecordFailure(slot, version, failure, _options.UtcNow());
                return Result(slot, version, trigger, RefreshOutcome.Failed, AcceptDecision.Apply,
                    false, false, false, string.Empty, started, null, ex, failure);
            }
            catch (Exception ex)
            {
                var failure = ReportException(slot, trigger, "render-threw", ex);
                _store.RecordOutcome(slot, version, RefreshOutcome.Failed, string.Empty, null, _options.UtcNow());
                _store.RecordFailure(slot, version, failure, _options.UtcNow());
                return Result(slot, version, trigger, RefreshOutcome.Failed, AcceptDecision.Apply,
                    false, false, false, string.Empty, started, null, ex, failure);
            }

            if (artifact is null)
            {
                var failure = ReportFailure(
                    slot, trigger, "render-null", "Render", RefreshRetryClass.Deterministic,
                    detail: "渲染器返回 null 产物");
                _store.RecordOutcome(slot, version, RefreshOutcome.Failed, string.Empty, null, _options.UtcNow());
                _store.RecordFailure(slot, version, failure, _options.UtcNow());
                return Result(slot, version, trigger, RefreshOutcome.Failed, AcceptDecision.Apply,
                    false, false, false, string.Empty, started, null,
                    new InvalidOperationException("渲染器返回 null 产物"), failure);
            }

            var fingerprint = artifact.Fingerprint ?? string.Empty;
            if (fingerprint.Length == 0)
            {
                var failure = ReportFailure(
                    slot, trigger, "render-fingerprint-empty", "Render", RefreshRetryClass.Deterministic,
                    detail: "渲染产物指纹为空（按 Failed 处理）");
                _store.RecordOutcome(slot, version, RefreshOutcome.Failed, string.Empty, artifact.ProgressToken, _options.UtcNow());
                _store.RecordFailure(slot, version, failure, _options.UtcNow());
                return Result(slot, version, trigger, RefreshOutcome.Failed, AcceptDecision.Apply,
                    false, false, false, string.Empty, started, null,
                    new InvalidOperationException("渲染产物指纹为空（按 Failed 处理）"), failure);
            }

            if (artifact.Outcome != RefreshOutcome.Changed || artifact.Payload is null)
            {
                // 失败身份随产物一起穿过调度层：不得在这里退化成「只有结论、没有原因」。
                var failure = artifact.Outcome == RefreshOutcome.Failed ? artifact.Failure : null;
                if (artifact.Outcome == RefreshOutcome.Failed)
                {
                    failure ??= ReportFailure(
                        slot, trigger, fingerprint, "Render", RefreshRetryClass.Indeterminate);
                    _store.RecordFailure(slot, version, failure, _options.UtcNow());
                    _diagnostics?.Invoke("刷新轨迹", new
                    {
                        slot,
                        trigger = trigger.ToString(),
                        reason = "render-failed",
                        failure = failure.ToDiagnostic(),
                    });
                }

                _store.RecordOutcome(slot, version, artifact.Outcome, fingerprint, artifact.ProgressToken, _options.UtcNow());
                return Result(slot, version, trigger, artifact.Outcome, AcceptDecision.Apply,
                    false, false, false, fingerprint, started, artifact.Payload, null, failure);
            }

            RefreshArbitrationResult arbitration;
            try
            {
                arbitration = await _arbiter.CommitAsync(
                    new RefreshTicket(slot, version, request.TraceId),
                    fingerprint,
                    () => artifact.Payload!,
                    ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
            {
                // 交付阶段的外部取消：同样记「未完成」，不记失败身份、不清失败账。
                _store.RecordOutcome(slot, version, RefreshOutcome.Cancelled, fingerprint, artifact.ProgressToken, _options.UtcNow());
                _diagnostics?.Invoke("刷新轨迹", new
                {
                    slot, trigger = trigger.ToString(), reason = "canceled",
                });
                return Result(slot, version, trigger, RefreshOutcome.Cancelled, AcceptDecision.Apply,
                    false, false, false, fingerprint, started, artifact.Payload, ex, null);
            }
            catch (Exception ex)
            {
                var failure = ReportException(slot, trigger, "deliver-threw", ex);
                _store.RecordOutcome(slot, version, RefreshOutcome.Failed, fingerprint, artifact.ProgressToken, _options.UtcNow());
                _store.RecordFailure(slot, version, failure, _options.UtcNow());
                return Result(slot, version, trigger, RefreshOutcome.Failed, AcceptDecision.Apply,
                    false, false, false, fingerprint, started, artifact.Payload, ex, failure);
            }

            var outcome = MapOutcome(arbitration);
            if (arbitration.Delivery.Delivered && !arbitration.Delivery.ContentChanged)
                Interlocked.Increment(ref _unchangedDeliveries);
            // 合并不再跳过记录：每个调用方都用自己的版本记录自己的结论（版本守卫防乱序回写）。
            _store.RecordOutcome(slot, version, outcome, fingerprint, artifact.ProgressToken, _options.UtcNow());

            // 落地未送达同样是失败：保留送达侧异常身份，供调度层判断可重试性。
            RefreshFailure? deliveryFailure = null;
            if (outcome == RefreshOutcome.Failed)
            {
                deliveryFailure = arbitration.Delivery.Error is { } deliveryError
                    ? ReportException(slot, trigger, "deliver-failed", deliveryError)
                    : ReportFailure(slot, trigger, "deliver-failed", "Publish", RefreshRetryClass.Indeterminate);
                _store.RecordFailure(slot, version, deliveryFailure, _options.UtcNow());
            }

            return Result(slot, version, trigger, outcome, arbitration.Decision,
                arbitration.Delivery.Delivered, arbitration.Delivery.ContentChanged, arbitration.Merged,
                fingerprint, started, artifact.Payload, arbitration.Delivery.Error, deliveryFailure);
        }

        /// <summary>
        /// 高频早退轨迹的汇总出口：首见必发，其后每 <see cref="TrajectoryFoldMs"/> 一行并回填 <c>suppressed</c>。
        /// <para>TH-23：否定结果必须有独立载体 —— 「版本相同 / 拍重复」不能被压成完全不可见，
        /// 也不能用日志逐事件描述「什么都没发生」；条数随汇总行带出，发生量不丢。</para>
        /// </summary>
        /// <param name="reason">受控 reason（version-same / beat-suppressed）。</param>
        /// <param name="build">载荷构造；入参 = 距上次放行被折叠的条数（首发为 0）。</param>
        private void ReportFoldedTrajectory(string reason, Func<long, object?> build)
        {
            var diagnostics = _diagnostics;
            if (diagnostics is null) return;

            long suppressed;
            lock (_trajectoryGate)
            {
                _trajectoryFold.TryGetValue(reason, out var bucket);
                var now = Environment.TickCount64;
                var pending = bucket.Pending + 1;
                if (bucket.LastMs != 0 && now - bucket.LastMs < TrajectoryFoldMs)
                {
                    _trajectoryFold[reason] = (bucket.LastMs, pending);
                    return;
                }

                suppressed = pending - 1;
                _trajectoryFold[reason] = (now, 0);
            }

            diagnostics("刷新轨迹", build(suppressed));
        }

        /// <summary>P0-3：失败必留轨迹（含阶段 / 原因码 / 主体 / 重试分类），禁静默早退。</summary>
        private RefreshFailure ReportException(string slot, RefreshTrigger trigger, string kind, Exception ex)
        {
            var failure = RefreshFailure.FromException(ex, kind, "Refresh", "Slot", slot);
            RefreshCycleContext.ReportFailure(failure);
            _diagnostics?.Invoke("刷新轨迹", new
            {
                slot,
                trigger = trigger.ToString(),
                reason = "exception",
                error = ex.GetType().Name,
                failure = failure.ToDiagnostic(),
            });
            return failure;
        }

        /// <summary>构造并上报一条非异常失败（空产物 / 空指纹 / 未送达）。</summary>
        private RefreshFailure ReportFailure(
            string slot,
            RefreshTrigger trigger,
            string kind,
            string stage,
            RefreshRetryClass retryClass,
            string subject = "",
            string detail = "")
        {
            var failure = new RefreshFailure(kind, stage, "Slot", subject.Length == 0 ? slot : subject,
                retryClass, FatalToDevice: false, State: string.Empty, Detail: detail);
            RefreshCycleContext.ReportFailure(failure);
            return failure;
        }

        private static RefreshOutcome MapOutcome(RefreshArbitrationResult arbitration)
        {
            if (arbitration.Decision == AcceptDecision.Stale) return RefreshOutcome.Skipped;
            if (arbitration.Decision == AcceptDecision.Skip) return RefreshOutcome.Unchanged;
            if (!arbitration.Delivery.Delivered) return RefreshOutcome.Failed;
            return arbitration.Delivery.ContentChanged ? RefreshOutcome.Changed : RefreshOutcome.Unchanged;
        }

        private RefreshCycleResult Result(
            string slot,
            long version,
            RefreshTrigger trigger,
            RefreshOutcome outcome,
            AcceptDecision decision,
            bool delivered,
            bool changed,
            bool merged,
            string fingerprint,
            DateTimeOffset started,
            object? payload,
            Exception? error,
            RefreshFailure? failure = null)
            => new(
                slot, version, trigger, outcome, decision, delivered, changed, merged,
                fingerprint, _options.UtcNow() - started, payload, error, failure);

        private static Func<TimeSpan, TimerCallback, IDisposable>? ToTimerFactory(IRefreshClock? clock)
            => clock is null
                ? null
                : (interval, callback) => clock.Schedule(interval, () => callback(null));

        public void Dispose()
        {
            foreach (var source in Registry.Sources()) Registry.UnregisterSource(source);
            _scheduler.Dispose();
        }
    }
}


