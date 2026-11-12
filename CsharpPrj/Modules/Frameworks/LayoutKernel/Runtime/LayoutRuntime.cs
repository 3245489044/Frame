#nullable enable

using System;
using System.Collections.Concurrent;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Geometry;
using Modules.Frameworks.LayoutKernel.Scheduling;

namespace Modules.Frameworks.LayoutKernel.Runtime;

/// <summary>
/// 反应式布局回路组合根：scope 生命周期、几何信号门控、投影期账本、收敛状态机与两轮重排。
/// <para>只持 scope 字符串与端口；宿主事实（控件/计时器/挂起布局）全部由宿主适配器承担。</para>
/// </summary>
public sealed class LayoutRuntime : IDisposable
{
    private readonly IHostMetrics _metrics;
    private readonly ILayoutSignalSource _signals;
    private readonly ILayoutTickSource? _tick;
    private readonly ILayoutTrace? _trace;
    private readonly Action<string> _schedule;
    private readonly Action<string>? _onScopeDetached;
    private readonly Func<string, bool> _isHostAlive;

    private readonly LayoutGeometryGate _gate = new();
    private readonly LayoutProjectionWindow _window = new();
    private readonly LayoutConvergenceMachine _convergence;
    private readonly LayoutReflowLoop _loop;

    private readonly ConcurrentDictionary<string, byte> _scopes = new(StringComparer.OrdinalIgnoreCase);

    // false = 宿主无几何快照能力（仅就绪分类门控，保持测试态「提醒即调度」语义）。
    private readonly bool _useGeometryGate;

    private bool _disposed;

    public LayoutRuntime(
        IHostMetrics metrics,
        ILayoutSignalSource signals,
        ILayoutTickSource? tick,
        IBoundsSink bounds,
        ILayoutReflowPort? reflow,
        ILayoutClock clock,
        ILayoutTrace? trace,
        Func<string, int, bool>? shouldEmit,
        Func<string, bool> isHostAlive,
        Action<string> schedule,
        Action<string>? onScopeDetached,
        bool useGeometryGate)
    {
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _signals = signals ?? throw new ArgumentNullException(nameof(signals));
        _tick = tick;
        _trace = trace;
        _isHostAlive = isHostAlive ?? throw new ArgumentNullException(nameof(isHostAlive));
        _schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        _onScopeDetached = onScopeDetached;
        _useGeometryGate = useGeometryGate;
        _convergence = new LayoutConvergenceMachine(clock ?? throw new ArgumentNullException(nameof(clock)));
        _loop = new LayoutReflowLoop(
            _convergence, _gate, _window, _metrics,
            bounds ?? throw new ArgumentNullException(nameof(bounds)),
            reflow, _trace, shouldEmit, _isHostAlive,
            RequestReflow, DrainDeferredGeometry, Abandon);
    }

    /// <summary>生产装配启动兜底扫描；测试态无节拍源（_tick == null）不启动。</summary>
    public void StartTicker()
        => _tick?.Start(LayoutConvergencePolicy.GeometrySweepIntervalMs, SweepHostGeometries);

    public void RegisterScope(string scope)
    {
        if (_disposed || string.IsNullOrWhiteSpace(scope))
            return;

        _signals.Attach(scope);
        _scopes[scope] = 0;

        // 挂载就绪信号：重置收敛状态与几何缓存，使此前 Blocked/Abandoned 不阻碍新挂载首布局。
        _convergence.Reset(scope);
        _gate.Reset(scope);
    }

    public void RemoveScope(string scope)
    {
        if (_scopes.TryRemove(scope, out _))
        {
            _signals.Detach(scope);
            LayoutTraceUtil.Log(_trace, "runtime.scope_untracked", ("scope", scope));
        }

        // 销毁路径一并清理收敛状态与几何缓存，避免残留污染重载。
        _convergence.Reset(scope);
        _gate.Reset(scope);
        _window.Reset(scope);

        _onScopeDetached?.Invoke(scope);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _tick?.Stop();

        foreach (var scope in _scopes.Keys)
            RemoveScope(scope);

        _scopes.Clear();
        _convergence.Clear();
        _gate.Clear();
        _window.Clear();
    }

    /// <summary>
    /// 兜底扫描：低频全量扫描已注册 scope，复用同一值差门控——几何真变才调度。
    /// </summary>
    public void SweepHostGeometries()
    {
        if (_disposed)
            return;

        foreach (var scope in _scopes.Keys)
            OnHostGeometryChange(scope, quiet: true);
    }

    public void OnHostGeometryChange(string scope, bool quiet = false)
    {
        if (_disposed)
            return;

        if (!_isHostAlive(scope))
        {
            RemoveScope(scope);
            return;
        }

        // 终态隔离的 scope 不再因「未就绪」信号空转；但有效几何变化必须能自愈。
        bool abandoned = _convergence.IsAbandoned(scope);

        // 防反馈：投影执行中本轮不直接入队，但绝不静默丢弃——记入 deferred，投影结束后重判。
        if (_window.IsProjecting)
        {
            _window.Defer(scope);

            if (quiet && TryReadSnapshot(scope, out var quietSuppressed))
            {
                var quietCached = _gate.TryGetCommitted(scope, out var prevQuiet) ? prevQuiet : default;
                if (quietSuppressed.Changed(in quietCached))
                    _window.MarkSuppressed(scope);
            }

            if (!quiet && TryReadSnapshot(scope, out var suppressed))
            {
                // 取证必须是「与已提交缓存比较」的结果，不能写死 true：投影期绝大多数事件是回声。
                var suppressedCached = _gate.TryGetCommitted(scope, out var prevSuppressed) ? prevSuppressed : default;
                bool suppressedChanged = suppressed.Changed(in suppressedCached);
                LayoutTraceUtil.Log(_trace, "runtime.geometry_probe",
                    ("scope", scope),
                    ("hostClient", $"{suppressed.Width}x{suppressed.Height}"),
                    ("cachedBefore", suppressedCached.IsValid ? suppressedCached.ToString() : "<none>"),
                    ("cachedAfter", suppressed.ToString()),
                    ("changed", suppressedChanged),
                    ("quiet", quiet),
                    ("suppressed", true),
                    ("scheduled", false));
                if (suppressedChanged)
                {
                    _window.MarkSuppressed(scope);
                    LayoutTraceUtil.Log(_trace, "runtime.geometry_suppressed",
                        ("scope", scope),
                        ("geometry", suppressed.ToString()),
                        ("deferred", true));
                }
            }
            return;
        }

        if (_useGeometryGate)
        {
            // 值差门控：几何信号只作「提醒」，「几何真变」才调度重排。
            // 未就绪（快照无效）→ 不调度、不消耗退避预算。
            if (!TryReadSnapshot(scope, out var current))
                return;

            var last = _gate.TryGetCommitted(scope, out var prev) ? prev : default;
            var geometryChanged = current.Changed(in last);
            if (geometryChanged || !quiet)
            {
                LayoutTraceUtil.Log(_trace, "runtime.geometry_probe",
                    ("scope", scope),
                    ("hostClient", $"{current.Width}x{current.Height}"),
                    ("cachedBefore", last.IsValid ? last.ToString() : "<none>"),
                    ("cachedAfter", current.ToString()),
                    ("changed", geometryChanged),
                    ("quiet", quiet),
                    ("suppressed", false),
                    ("scheduled", geometryChanged));
            }
            if (!geometryChanged)
            {
                // 主回路（非 quiet）记录未变化；兜底扫描（quiet）静默返回，避免空转日志刷屏。
                if (!quiet)
                    LayoutTraceUtil.Log(_trace, "runtime.geometry_unchanged",
                        ("scope", scope), ("geometry", current.ToString()));
                return;
            }

            if (abandoned)
                ReviveFromAbandoned(scope, "host-geometry-changed");
        }
        else if (abandoned)
        {
            if (_metrics.Classify(scope) != HostReadiness.Ready)
                return;
            ReviveFromAbandoned(scope, "host-geometry-changed");
        }

        _schedule(scope);
    }

    public void RequestReflow(string scope)
    {
        if (_disposed || string.IsNullOrWhiteSpace(scope))
            return;
        if (IsAbandoned(scope) && !TryReviveIfHostReady(scope, "request-reflow"))
            return;

        _schedule(scope);
    }

    public void ReflowNow(string scope)
    {
        if (_disposed || string.IsNullOrWhiteSpace(scope))
            return;
        if (IsAbandoned(scope) && !TryReviveIfHostReady(scope, "reflow-now"))
            return;

        Reflow(scope);
    }

    public bool Reflow(string scope)
    {
        if (_disposed || string.IsNullOrWhiteSpace(scope))
            return false;
        if (IsAbandoned(scope))
            return false; // 终态隔离兜底：即便被直接调用也不重排

        return _loop.Run(scope);
    }

    /// <summary>预算耗尽重排判定（调度器注入）：仅 Retrying 可重试。</summary>
    public bool ShouldRetry(string scope) => _convergence.ShouldRetry(scope);

    /// <summary>终态隔离（调度器预算耗尽触发）：退订宿主 + 置 Abandoned，等待挂载/有效重排请求自愈。</summary>
    public void Quarantine(string scope)
        => Abandon(scope, "调度器预算耗尽（连续重排未物理收敛），终态隔离，等待挂载/有效重排请求自愈",
            budgetKind: "drain", detach: true);

    /// <summary>取证：已提交几何缓存（null = 从未成功推进）。</summary>
    public GeometrySnapshot? GetCachedGeometry(string scope) => _gate.GetCommitted(scope);

    /// <summary>取证：待消费的投影期抑制信号数。</summary>
    public int DeferredScopeCount => _window.DeferredCount;

    /// <summary>取证：缓存成功推进次数（Blocked 重排后必须保持 0）。</summary>
    public long CacheAdvanceCount => _gate.AdvanceCount;

    /// <summary>诊断：scope 当前收敛状态（未跟踪视为已收敛）。</summary>
    public LayoutConvergenceState GetConvergenceState(string scope) => _convergence.GetState(scope);

    /// <summary>测试缝：模拟一次宿主几何信号（走与 Resize/Move 完全相同的门控）。</summary>
    public void RaiseGeometrySignalForTest(string scope)
    {
        if (_isHostAlive(scope))
            OnHostGeometryChange(scope, quiet: true);
    }

    /// <summary>进程级投影窗口判据（刷新侧据此区分「布局自写回声」与「外部真实变更」）。</summary>
    public static bool IsProjecting => LayoutProjectionWindow.IsProjectingProcessWide;

    private bool TryReadSnapshot(string scope, out GeometrySnapshot snapshot)
        => _metrics.TryGetSnapshot(scope, out snapshot);

    /// <summary>
    /// 消费投影期被抑制的几何信号：投影结束后用最新宿主快照 vs 已提交缓存重判，
    /// 真正变化的 scope 立即重新入队；自写回则自然短路。
    /// </summary>
    private void DrainDeferredGeometry()
    {
        if (!_window.HasDeferred)
            return;

        foreach (var scope in _window.DeferredScopes)
        {
            if (!_window.TryTakeDeferred(scope))
                continue;

            if (!_isHostAlive(scope))
                continue;

            LayoutTraceUtil.Log(_trace, "runtime.geometry_drained", ("scope", scope));
            OnHostGeometryChange(scope, quiet: true);
        }
    }

    /// <summary>
    /// 已放弃 scope 的自愈：宿主可解析且就绪 → 解除隔离并允许重新入队；
    /// 若 scope 已被隔离退订，则重新注册恢复订阅。
    /// </summary>
    private bool TryReviveIfHostReady(string scope, string reason)
    {
        if (!_isHostAlive(scope))
            return false;

        bool ready = _useGeometryGate
            ? TryReadSnapshot(scope, out _)
            : _metrics.Classify(scope) == HostReadiness.Ready;
        if (!ready)
            return false;

        if (!_scopes.ContainsKey(scope))
            RegisterScope(scope); // 恢复几何订阅（Quarantine 曾退订）

        ReviveFromAbandoned(scope, reason);
        return true;
    }

    private void ReviveFromAbandoned(string scope, string reason)
    {
        _convergence.Revive(scope);
        LayoutTraceUtil.Log(_trace, "runtime.convergence_revived",
            ("scope", scope), ("reason", reason));
    }

    private bool IsAbandoned(string scope) => _convergence.IsAbandoned(scope);

    /// <summary>
    /// 统一放弃入口：两类预算只在 budgetKind 上区分，是否退订宿主由 detach 显式声明。
    /// </summary>
    private void Abandon(string scope, string reason, string budgetKind, bool detach)
    {
        if (_disposed || string.IsNullOrWhiteSpace(scope))
            return;
        if (IsAbandoned(scope))
            return; // 幂等：同一 scope 只落一次放弃

        if (detach)
        {
            if (_scopes.TryRemove(scope, out _))
                _signals.Detach(scope);
            _onScopeDetached?.Invoke(scope);
        }

        _convergence.SetState(scope, LayoutConvergenceState.Abandoned);
        LayoutTraceUtil.Log(_trace, "runtime.convergence_abandoned",
            ("scope", scope),
            ("note", reason),
            ("budgetKind", budgetKind),
            ("attempt", _convergence.AttemptOf(scope)));
    }
}
