using System;
using System.Collections.Generic;

namespace Modules.Hardware.Scheduling;

/// <summary>
/// 帧泵默认实现：固定相位顺序 + 逐相位额度 + 超支降级。
/// <para><b>顺序</b>：Input → Simulate → Derive → PlanVisibility → Materialize → Encode →
/// Upload → Submit → Present（<see cref="Order"/> 是唯一顺序表）。</para>
/// <para><b>额度</b>：每帧新建 <see cref="FrameLedger"/>，九相位额度逐一显式声明；相位体拿到的
/// <see cref="FramePhaseBudget"/> 是「已扣除本拍用量后的剩余值」，用完即停、留到下一帧。</para>
/// <para><b>降级</b>：超支不静默继续——额度耗尽的相位记为 Skipped，<see cref="IFrameDegradePolicy"/>
/// 判定成立时本帧后续 <see cref="FramePhaseQuota.Optional"/> 相位一并跳过；所有事实进
/// <see cref="FrameReport"/>，不跨帧结转。</para>
/// </summary>
public sealed class FramePump : IFramePump
{
    private static readonly FramePhase[] Order =
    {
        FramePhase.Input,
        FramePhase.Simulate,
        FramePhase.Derive,
        FramePhase.PlanVisibility,
        FramePhase.Materialize,
        FramePhase.Encode,
        FramePhase.Upload,
        FramePhase.Submit,
        FramePhase.Present,
    };

    private readonly FramePhaseHandler?[] _handlers = new FramePhaseHandler?[Order.Length];
    private readonly FramePhaseAccount _account = new();
    private readonly List<PhaseQuota> _extraChannels = new(8);

    private FramePumpOptions? _options;
    private FrameLedger? _ledger;
    private int _next;
    private long _frameIndex;
    private RedrawReason _redraw;
    private bool _skipOptional;
    private bool _disposed;

    public event Action<FrameReport>? Completed;

    public FrameReport? LastReport { get; private set; }

    public bool FrameOpen => _ledger != null;

    public RedrawReason PendingRedraw => _redraw;

    public void Start(in FramePumpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);

        if (_ledger != null)
            SealFrame();

        _options = options;
        _extraChannels.Clear();
        foreach (var channel in options.Channels)
        {
            if (IsPrimary(options, channel))
                continue;
            _extraChannels.Add(channel);
        }
    }

    public void SetPhase(FramePhase phase, FramePhaseHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        int index = (int)phase;
        if (index < 0 || index >= _handlers.Length)
            throw new ArgumentOutOfRangeException(nameof(phase), $"未知相位 {phase}");
        _handlers[index] = handler;
    }

    public void BeginFrame()
    {
        ThrowIfDisposed();
        var options = _options ?? throw new InvalidOperationException("帧泵尚未 Start，不能开启帧");

        // 上一帧未推进到 Present（渲染入口被宿主跳过）：按事实结账，不补跑、不跨帧借用额度。
        if (_ledger != null)
            SealFrame();

        _frameIndex++;
        var ledger = FrameLedger.Begin(options.Profile);
        foreach (var quota in options.Phases)
            ledger.DeclarePhase(quota);
        foreach (var channel in _extraChannels)
            ledger.Declare(channel);

        _ledger = ledger;
        _next = 0;
        _skipOptional = false;
    }

    public void RequestRedraw(RedrawReason reason) => _redraw |= reason;

    /// <summary>取走补帧请求（清零）。由宿主空闲判定消费一次。</summary>
    public RedrawReason ConsumeRedraw()
    {
        var reason = _redraw;
        _redraw = RedrawReason.None;
        return reason;
    }

    public FrameReport? PumpThrough(FramePhase through)
    {
        ThrowIfDisposed();
        if (_options == null)
            throw new InvalidOperationException("帧泵尚未 Start，不能推进帧");
        if (_ledger == null)
            BeginFrame();

        int limit = Math.Min((int)through, Order.Length - 1);
        while (_next <= limit && _ledger != null)
        {
            var phase = Order[_next];
            _next++;
            RunPhase(phase);
            if (_next >= Order.Length)
                return SealFrame();
        }

        return null;
    }

    public FrameReport? TryPump() => PumpThrough(FramePhase.Present);

    public FrameReport? SealFrame()
    {
        if (_ledger == null)
            return null;

        var report = _ledger.Seal(_frameIndex);
        _ledger = null;
        _next = 0;
        LastReport = report;
        Completed?.Invoke(report);
        return report;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ledger != null)
            SealFrame();
    }

    private void RunPhase(FramePhase phase)
    {
        var ledger = _ledger!;
        var options = _options!;
        var quota = options.Phases[(int)phase];

        if (_skipOptional && quota.Optional)
        {
            ledger.NotePhase(phase, FramePhaseStatus.Skipped, "degrade:overrun");
            return;
        }

        int? itemsAllowed = quota.Items > 0 ? Math.Max(0, quota.Items - ledger.PhaseItems(phase)) : null;
        double? msRemaining = quota.Milliseconds > 0d
            ? Math.Max(0d, quota.Milliseconds - ledger.PhaseElapsedMs(phase))
            : null;

        if (itemsAllowed == 0 || (msRemaining is { } remaining && remaining <= 0d))
        {
            ledger.NotePhase(phase, FramePhaseStatus.Skipped,
                itemsAllowed == 0 ? "quota:items" : "quota:milliseconds");
            return;
        }

        var handler = _handlers[(int)phase];
        if (handler == null)
        {
            // 未接线不是「无工作」：显式记为 Fused，报告中可见，避免把缺失接线读成 0 耗时。
            ledger.NotePhase(phase, FramePhaseStatus.Fused, "handler:not-registered");
            return;
        }

        _account.Reset();
        var budget = new FramePhaseBudget(phase, itemsAllowed, msRemaining);
        using (ledger.BeginPhase(phase))
            handler(in budget, _account);

        for (int i = 0; i < _account.Count; i++)
        {
            var entry = _account[i];
            ledger.Consume(phase, entry.Channel, entry.Items, 0d);
        }

        ledger.NotePhase(phase, FramePhaseStatus.Ran, null);

        var input = new FrameDegradeInput(
            phase,
            ledger.PhaseElapsedMs(phase),
            quota.Milliseconds,
            ledger.PhaseTotalMs,
            options.Profile.FrameTargetMs);
        if (options.Degrade.ShouldSkipRemaining(in input))
            _skipOptional = true;
    }

    private static bool IsPrimary(FramePumpOptions options, in PhaseQuota channel)
        => options.Phases[(int)channel.Phase].Channel == channel.Channel;

    private static void Validate(in FramePumpOptions options)
    {
        var phases = options.Phases;
        if (phases.Length != Order.Length)
            throw new ArgumentException($"相位额度表必须为 {Order.Length} 项（当前 {phases.Length}）", nameof(options));

        for (int i = 0; i < Order.Length; i++)
        {
            var quota = phases[i];
            if (quota.Phase != Order[i])
                throw new ArgumentException($"相位额度表下标 {i} 应为 {Order[i]}（当前 {quota.Phase}）", nameof(options));
            if (quota.Items < 0 || quota.Milliseconds < 0d)
                throw new ArgumentOutOfRangeException(nameof(options), $"相位 {quota.Phase} 的额度不能为负");
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(FramePump));
    }
}
