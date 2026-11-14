#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Geometry;
using Modules.Frameworks.LayoutKernel.Scheduling;

namespace Modules.Frameworks.LayoutKernel.Runtime;

/// <summary>
/// 单次重排回路：宿主就绪门控 → 基准决议（幂等）→ scope 重算 → 差异投影，
/// 一次投影窗口内最多 <see cref="LayoutConvergencePolicy.MaxReflowRounds"/> 轮。
/// <para>批量挂起/恢复由 <see cref="IBoundsSink.BeginBatch"/>/<see cref="IBoundsSink.EndBatch"/> 承担，
/// 配对由本回路在 finally 保证。</para>
/// </summary>
public sealed class LayoutReflowLoop
{
    private readonly LayoutConvergenceMachine _convergence;
    private readonly LayoutGeometryGate _gate;
    private readonly LayoutProjectionWindow _window;
    private readonly IHostMetrics _metrics;
    private readonly IBoundsSink _bounds;
    private readonly ILayoutReflowPort? _reflow;
    private readonly ILayoutTrace? _trace;
    private readonly Func<string, int, bool>? _shouldEmit;
    private readonly Func<string, bool> _isHostAlive;
    private readonly Action<string> _requestReflow;
    private readonly Action _drainDeferred;
    private readonly Action<string, string, string, bool> _abandon;

    public LayoutReflowLoop(
        LayoutConvergenceMachine convergence,
        LayoutGeometryGate gate,
        LayoutProjectionWindow window,
        IHostMetrics metrics,
        IBoundsSink bounds,
        ILayoutReflowPort? reflow,
        ILayoutTrace? trace,
        Func<string, int, bool>? shouldEmit,
        Func<string, bool> isHostAlive,
        Action<string> requestReflow,
        Action drainDeferred,
        Action<string, string, string, bool> abandon)
    {
        _convergence = convergence ?? throw new ArgumentNullException(nameof(convergence));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _bounds = bounds ?? throw new ArgumentNullException(nameof(bounds));
        _reflow = reflow;
        _trace = trace;
        _shouldEmit = shouldEmit;
        _isHostAlive = isHostAlive ?? throw new ArgumentNullException(nameof(isHostAlive));
        _requestReflow = requestReflow ?? throw new ArgumentNullException(nameof(requestReflow));
        _drainDeferred = drainDeferred ?? throw new ArgumentNullException(nameof(drainDeferred));
        _abandon = abandon ?? throw new ArgumentNullException(nameof(abandon));
    }

    /// <summary>
    /// true = 本次执行让基准/几何前进了一步（缓存推进、基准回流、宿主几何漂移三者之一）；
    /// false = 执行完毕但几何无任何变化（含 Blocked/Retrying 与两轮收敛）。
    /// </summary>
    public bool Run(string scope)
    {
        if (_convergence.IsAbandoned(scope))
            return false;

        var readiness = _metrics.Classify(scope);
        switch (readiness)
        {
            case HostReadiness.Blocked:
                _convergence.SetState(scope, LayoutConvergenceState.Blocked);
                LayoutTraceUtil.Log(_trace, "runtime.reflow_probe",
                    ("scope", scope),
                    ("readiness", readiness.ToString()),
                    ("hostClient", "blocked"),
                    ("basisBefore", "n/a"),
                    ("basisAfter", "n/a"),
                    ("executed", "blocked"),
                    ("updated", 0));
                LayoutTraceUtil.Log(_trace, "runtime.convergence_blocked",
                    ("scope", scope),
                    ("note", "宿主未挂载/Form，等待挂载信号，不重排不空转"));
                return false;

            case HostReadiness.Retrying:
                switch (_convergence.TryAdvance(scope))
                {
                    case RetryAdvance.Deferred:
                        LayoutTraceUtil.Log(_trace, "runtime.reflow_probe",
                            ("scope", scope),
                            ("readiness", readiness.ToString()),
                            ("hostClient", "retrying"),
                            ("basisBefore", "n/a"),
                            ("basisAfter", "n/a"),
                            ("executed", "deferred"),
                            ("updated", 0));
                        return false;

                    case RetryAdvance.Exhausted:
                        // 退避预算耗尽 → 统一放弃入口（budgetKind=reflow；不误退订宿主）。
                        _abandon(scope,
                            "宿主/基准连续未就绪，退避预算耗尽，明确放弃（有效几何或重新挂载可自愈）",
                            "reflow", false);
                        return false;

                    default:
                        _convergence.SetState(scope, LayoutConvergenceState.Retrying);
                        LayoutTraceUtil.Log(_trace, "runtime.convergence_retrying",
                            ("scope", scope),
                            ("attempt", _convergence.AttemptOf(scope)));
                        break;
                }

                break;
        }

        if (_reflow == null)
        {
            // 未注入重流能力：仅「已就绪」可视为收敛（复位退避预算）；
            // Retrying 已在上方推进退避，不得被覆写为 Converged。
            if (readiness == HostReadiness.Ready)
                _convergence.SetState(scope, LayoutConvergenceState.Converged);
            return false;
        }

        // 先声明「本拍尚未收敛」：此后无论正常收敛、预算用尽仍未收敛、还是投影抛异常，
        // 都不会留下上一拍的「已最新」旧事实（ERR-05：禁同拍既报失败又报成功）。
        _convergence.SetState(scope, LayoutConvergenceState.Unconverged);

        // 诊断：记录基准决议前后的宿主几何（区分「基准没更新」与「更新了但重排用旧值」）。
        GeometrySnapshot? basisBeforeResolve = TryReadHostGeometry(scope);
        _reflow.ResolveBasis(scope);
        GeometrySnapshot? basisUsed = TryReadHostGeometry(scope);

        if (_isHostAlive(scope)
            && (_shouldEmit?.Invoke($"fde:LayoutSubsystem_first_reflow_geometry|{scope}", 60000) ?? false))
        {
            LayoutTraceUtil.Log(_trace, "runtime.first_reflow_geometry",
                ("scope", scope),
                ("basis", basisUsed?.ToString() ?? "invalid"));
        }

        // 投影窗口唯一：一次重排最多两轮（基准回流 / 宿主几何漂移各需一轮消费），
        // 但批量挂起/恢复与几何回声抑制只做一次。
        int updated = 0;
        int rounds = 0;
        bool basisFeedback = false;
        bool geometryMoved = false;
        bool settled = false;
        GeometrySnapshot? committed = basisUsed;
        bool suspended = _isHostAlive(scope);

        _window.Enter();
        try
        {
            if (suspended)
                _bounds.BeginBatch();

            try
            {
                for (; rounds < LayoutConvergencePolicy.MaxReflowRounds; rounds++)
                {
                    // 第 2 轮以「上一轮投影后的最新宿主几何」为基准：回流写回/漂移只在本工作项内消费。
                    if (rounds > 0)
                        _reflow.ResolveBasis(scope);

                    var roundBasis = TryReadHostGeometry(scope) ?? basisUsed;

                    _reflow.Recalculate(scope);

                    var roundUpdated = _reflow.Project(scope);
                    updated += roundUpdated;
                    if (roundUpdated == 0)
                        TraceZeroYieldProjection(scope, rounds, basisFeedback);

                    // 投影期的两类「基准已变」事实：物理基准回流（改基准）与宿主几何漂移（改物理基准）。
                    basisFeedback = _reflow.RequiresReflowAfterProjection;
                    var settledRound = TryReadHostGeometry(scope);
                    geometryMoved = roundBasis is { IsValid: true } used
                        && settledRound is { IsValid: true } after && after.Changed(in used);
                    committed = geometryMoved ? roundBasis : settledRound;

                    if (!basisFeedback && !geometryMoved)
                    {
                        settled = true;
                        break;
                    }

                    if (rounds + 1 >= LayoutConvergencePolicy.MaxReflowRounds)
                    {
                        // 两轮用尽仍未收敛：提交最后一轮采用的基准并显式告警，不再自我排下一轮。
                        LayoutTraceUtil.Log(_trace, "runtime.reflow_unconverged",
                            ("scope", scope),
                            ("rounds", rounds + 1),
                            ("basisFeedback", basisFeedback),
                            ("geometryMoved", geometryMoved),
                            ("used", roundBasis?.ToString() ?? "invalid"),
                            ("settled", settledRound?.ToString() ?? "invalid"),
                            ("updated", updated));
                        break;
                    }

                    LayoutTraceUtil.Log(_trace, "runtime.round_deferred",
                        ("scope", scope),
                        ("used", roundBasis?.ToString() ?? "invalid"),
                        ("settled", settledRound?.ToString() ?? "invalid"),
                        ("updated", updated));
                }
            }
            finally
            {
                // 必须与 BeginBatch 成对：投影抛异常时若跳过 EndBatch，宿主将永久挂起布局。
                if (suspended)
                    _bounds.EndBatch();
            }
        }
        finally
        {
            _window.Exit();
        }

        // 缓存只在重排成功后推进，且只推进一次：提交「最后一轮重算实际采用（或已结算）」的几何。
        bool cacheAdvanced = _gate.Advance(scope, committed);

        // 收敛报告后置（唯一上报点）：两轮重算 → 投影全部结束后再断言。
        _reflow.FlushReport(scope);

        // 其它 scope 在本次投影窗口内被抑制的几何变化同样不得丢失。
        _drainDeferred();

        // 抑制期补发：判据是「抑制期内真实几何变化计数 > 0」，必须绕过值差门控。
        int suppressedChanges = _window.TakeSuppressedChanges();
        if (suppressedChanges > 0)
        {
            foreach (var suppressedScope in _window.SuppressedScopes)
            {
                if (!_window.TryTakeSuppressed(suppressedScope))
                    continue;

                if (!_isHostAlive(suppressedScope))
                    continue;

                LayoutTraceUtil.Log(_trace, "runtime.geometry_refired",
                    ("scope", suppressedScope),
                    ("suppressedChanges", suppressedChanges));
                _requestReflow(suppressedScope);
            }
        }

        if (basisUsed is { IsValid: true } usedBasis && committed is { IsValid: true } settledBasis
            && (usedBasis.Width != settledBasis.Width || usedBasis.Height != settledBasis.Height
                || usedBasis.OriginX != settledBasis.OriginX || usedBasis.OriginY != settledBasis.OriginY
                || usedBasis.DeviceDpi != settledBasis.DeviceDpi))
        {
            LayoutTraceUtil.Log(_trace, "runtime.basis_drift",
                ("scope", scope),
                ("used", usedBasis.ToString()),
                ("settled", settledBasis.ToString()),
                ("updated", updated));
        }

        LayoutTraceUtil.Log(_trace, "runtime.reflow_probe",
            ("scope", scope),
            ("readiness", readiness.ToString()),
            ("basisBefore", basisBeforeResolve?.ToString() ?? "invalid"),
            ("basisAfter", committed?.ToString() ?? "invalid"),
            ("executed", "ran"),
            ("updated", updated));

        // 「已最新」只在本轮真的收敛时置位：预算用尽仍有未消费的回流/漂移 ⇒ 状态保持 Unconverged，
        // 与同拍落盘的 runtime.reflow_unconverged 一致（ERR-05：禁同拍既报失败又报成功）。
        if (settled)
        {
            _convergence.SetState(scope, LayoutConvergenceState.Converged);
            if (updated == 0)
                LayoutTraceUtil.Log(_trace, "runtime.reflow_converged", ("scope", scope));
            else
                LayoutTraceUtil.Log(_trace, "runtime.reflow_done", ("scope", scope), ("updated", updated));
        }

        // 可数进展判据：缓存推进 / 基准回流 / 宿主几何漂移 —— 三者之一才算「前进了一步」。
        return cacheAdvanced || geometryMoved || basisFeedback;
    }

    /// <summary>读取 scope 宿主当前几何快照（只读；不推进缓存）。</summary>
    private GeometrySnapshot? TryReadHostGeometry(string scope)
        => _metrics.TryGetSnapshot(scope, out var snapshot) ? snapshot : null;

    /// <summary>
    /// 0 产出投影取证：只对 zeroChanged 的一轮打一行，用于确认第二次投影来自回路第 2 轮。
    /// </summary>
    private void TraceZeroYieldProjection(string scope, int rounds, bool basisFeedback)
    {
        if (!(_shouldEmit?.Invoke($"fde:LayoutSubsystem_zero_yield_projection|{scope}", 5000) ?? false))
            return;

        LayoutTraceUtil.Log(_trace, "runtime.zero_yield",
            ("scope", scope),
            ("caller", "Reflow"),
            ("round", rounds + 1),
            ("basisFeedback", basisFeedback));
    }
}

/// <summary>追踪字段构造（内核只发「键 + 字段」，事件名由宿主适配器映射）。</summary>
internal static class LayoutTraceUtil
{
    public static void Log(ILayoutTrace? trace, string key, params (string Key, object? Value)[] fields)
    {
        if (trace == null)
            return;

        var map = new Dictionary<string, object?>(fields.Length);
        foreach (var (name, value) in fields)
            map[name] = value;
        trace.Log(key, map);
    }
}
