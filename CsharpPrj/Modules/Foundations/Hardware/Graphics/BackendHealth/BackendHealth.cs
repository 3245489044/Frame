#nullable enable

namespace Modules.Hardware.Graphics.BackendHealth;

/// <summary>
/// 引擎是否可用的唯一状态（"能渲染 / 恢复中 / 永久降级"）。
/// <para>没有 Stopped：帧循环可达的状态图里不允许存在"不可退出格"。确定性故障用 <see cref="Degraded"/> 表达，
/// 它的唯一出口是外部事件 <c>SurfaceFrameDeviceHost.RequestRecovery</c>（设备级释放）；
/// 「形状是否变化」由宿主判定，本状态机不自判形状、不持有形状键。</para>
/// <para>2026-11-13 P2（A1）：自 Engine 的 Surface 诊断面上提，成员与序号不变，仅类型身份迁移；
/// Engine 侧用别名保持调用点不变。</para>
/// </summary>
public enum BackendHealthState
{
    /// <summary>尚未成功渲染过（进程启动后的第一帧之前）。</summary>
    Warm = 0,

    /// <summary>可渲染。</summary>
    Ready,

    /// <summary>恢复中：按 <see cref="BackendHealthSnapshot.NextEligibleAtMs"/> 退避，到期后按故障 Stage 跑最小探针。</summary>
    Recovering,

    /// <summary>确定性故障：引擎路径停用（交给 CPU），只允许经设备级恢复请求出口打破。</summary>
    Degraded,
}

/// <summary>
/// 健康快照（唯一真源的一次投影）：框架侧只应读这个值回答"引擎是否可用"，不得自行计次。
/// </summary>
public readonly record struct BackendHealthSnapshot(
    BackendHealthState State,
    BackendFault Fault,
    BackendFault LastFrameFault,
    long SinceMs,
    long NextEligibleAtMs,
    int Generation,
    int BackoffLevel,
    int BackoffMs,
    int RecoveryAttempts,
    int ConsecutiveFrameFaults,
    int Rebuilds,
    int ProbeSuccesses,
    int ProbeFailures,
    int Faults)
{
    /// <summary>引擎当前能否渲染（框架侧判定后端可用性的唯一判据）。</summary>
    public bool Usable => State is BackendHealthState.Warm or BackendHealthState.Ready;

    /// <summary>状态码（日志/线格式）。</summary>
    public string StateCode => State switch
    {
        BackendHealthState.Warm => "warm",
        BackendHealthState.Ready => "ready",
        BackendHealthState.Recovering => "recovering",
        BackendHealthState.Degraded => "degraded",
        _ => "unknown",
    };
}

/// <summary>探针结论。</summary>
public enum BackendProbeVerdict
{
    /// <summary>覆盖了故障 Stage ⇒ 允许回到 Ready。</summary>
    Passed,

    /// <summary>没覆盖故障 Stage ⇒ 不得宣告健康（继续退避或升级降级）。</summary>
    Uncovered,
}

/// <summary>
/// 引擎健康状态机（宿主内唯一实例）：状态、故障值、退避档、尝试次数、设备代全部在这里。
/// <para>设计约束：</para>
/// <para>1. 只由失败现场产出的 <see cref="BackendFault"/> 驱动，不按次数盲熔断、不看异常消息。</para>
/// <para>2. 指数退避只被"成功"清零，失败链路上单调升级（避免真实帧失败固定 5s 极限环）。</para>
/// <para>3. 每个状态都有出口：Recovering→Ready（探针覆盖）/ Ready；Recovering→Degraded（同因超限）；
/// Degraded→Warm（帧形状变化或显式恢复请求）。</para>
/// <para>2026-11-13 P2（A1+A2）：自 Engine 的 Surface 诊断面原样上提，退避阶梯字面量随之上移
/// （Engine 侧不再保留第二组）。</para>
/// </summary>
public sealed class BackendHealth
{
    /// <summary>帧级（非设备致命）故障连续达到该次数才进入恢复（避免一次偶发丢帧就重建设备）。</summary>
    public const int FrameFaultThreshold = 3;

    /// <summary>同一故障身份的最大恢复尝试次数：超过即判 Degraded（不再无限重建）。</summary>
    public const int MaxRecoveryAttempts = 4;

    private static readonly int[] BackoffLadderMs = { 5_000, 10_000, 30_000, 60_000 };

    private BackendHealthState _state = BackendHealthState.Warm;
    private BackendFault _fault;
    private BackendFault _lastFrameFault;
    private long _sinceMs;
    private long _nextEligibleAtMs;
    private int _generation;
    private int _backoffIndex = -1;
    private int _recoveryAttempts;
    private int _consecutiveFrameFaults;
    private int _rebuilds;
    private int _probeSuccesses;
    private int _probeFailures;
    private int _faults;
    private string _faultSignature = string.Empty;

    /// <summary>当前状态。</summary>
    public BackendHealthState State => _state;

    /// <summary>恢复探针必须覆盖的 Stage。</summary>
    public BackendFaultStage RequiredProbeStage => _fault.Stage;

    /// <summary>当前退避间隔（毫秒；可用态为 0，与 <see cref="BackoffLevel"/> 同源）。</summary>
    public int BackoffMs => BackoffLevel == 0 ? 0 : BackoffLadderMs[Math.Clamp(_backoffIndex, 0, BackoffLadderMs.Length - 1)];

    /// <summary>当前退避档位（1 起；可用态为 0）。</summary>
    public int BackoffLevel => _state is BackendHealthState.Ready or BackendHealthState.Warm ? 0 : _backoffIndex + 1;

    /// <summary>一次健康的投影。</summary>
    public BackendHealthSnapshot Snapshot() => new(
        _state, _fault, _lastFrameFault, _sinceMs, _nextEligibleAtMs, _generation,
        BackoffLevel, BackoffMs, _recoveryAttempts, _consecutiveFrameFaults,
        _rebuilds, _probeSuccesses, _probeFailures, _faults);

    /// <summary>真实帧成功：唯一会把退避/计数归零的事件。</summary>
    public void NoteFrameRendered()
    {
        _state = BackendHealthState.Ready;
        _fault = BackendFault.None;
        _faultSignature = string.Empty;
        _nextEligibleAtMs = 0;
        _backoffIndex = -1;
        _recoveryAttempts = 0;
        _consecutiveFrameFaults = 0;
    }

    /// <summary>失败现场赋值后的故障进入状态机。</summary>
    public void OnFault(BackendFault fault, long now)
    {
        if (fault.IsNone) return;

        _faults++;
        _lastFrameFault = fault;
        _consecutiveFrameFaults++;

        // 确定性：无外部事件时重试次数恒为 0 ⇒ 直接降级，不进恢复循环。
        if (fault.RetryClass == BackendRetryClass.Deterministic)
        {
            EnterDegraded(fault, now);
            return;
        }

        var sameFault = _state == BackendHealthState.Recovering
                        && string.Equals(_faultSignature, fault.Signature, StringComparison.Ordinal);
        var shouldRecover = fault.FatalToDevice
                            || _state == BackendHealthState.Recovering
                            || _consecutiveFrameFaults >= FrameFaultThreshold;
        if (!shouldRecover) return;

        _fault = fault;
        if (!sameFault)
        {
            _recoveryAttempts = 0;
            _faultSignature = fault.Signature;
        }

        _recoveryAttempts++;
        AdvanceBackoff();
        if (_recoveryAttempts > MaxRecoveryAttempts)
        {
            EnterDegraded(fault, now);
            return;
        }

        _state = BackendHealthState.Recovering;
        _sinceMs = now;
        _nextEligibleAtMs = now + BackoffMs;
    }

    /// <summary>恢复期到点：允许跑一次按 Stage 定制的探针。</summary>
    public bool TryBeginProbe(long now, out BackendFaultStage stage)
    {
        stage = _fault.Stage;

        if (_state != BackendHealthState.Recovering) return false;
        if (now < _nextEligibleAtMs) return false;

        // 该 Stage 没有可自愈的最小用例（契约/传输）⇒ 不能靠帧循环"试出来"，直接降级。
        if (BackendProbePlan.For(stage).Count == 0)
        {
            EnterDegraded(_fault.WithDetail("probe-unavailable:" + _fault.Detail), now);
            return false;
        }

        _rebuilds++;
        return true;
    }

    /// <summary>探针通过：只有覆盖了故障 Stage 才允许宣告健康。</summary>
    public BackendProbeVerdict NoteProbePassed(long now, BackendProbeCoverage coverage)
    {
        if (_state != BackendHealthState.Recovering) return BackendProbeVerdict.Passed;
        if (!BackendProbePlan.Covers(coverage, _fault.Stage))
        {
            _recoveryAttempts++;
            AdvanceBackoff();
            if (_recoveryAttempts > MaxRecoveryAttempts)
            {
                EnterDegraded(_fault.WithDetail("probe-uncovered:" + _fault.Detail), now);
            }
            else
            {
                _nextEligibleAtMs = now + BackoffMs;
                _sinceMs = now;
            }

            return BackendProbeVerdict.Uncovered;
        }

        _probeSuccesses++;
        _generation++;
        _state = BackendHealthState.Ready;
        _fault = BackendFault.None;
        _faultSignature = string.Empty;
        _nextEligibleAtMs = 0;
        _backoffIndex = -1;
        _recoveryAttempts = 0;
        _consecutiveFrameFaults = 0;
        return BackendProbeVerdict.Passed;
    }

    /// <summary>探针失败：按失败现场的分类继续（可重试则退避，确定性则降级）。</summary>
    public void NoteProbeFailed(BackendFault fault, long now)
    {
        _probeFailures++;
        OnFault(fault, now);
    }

    /// <summary>
    /// 显式恢复请求（Degraded 的唯一出口）：清故障、清退避，回到 Warm，下一次 Render 重新尝试。
    /// <para>设备级释放由调用方 <c>SurfaceFrameDeviceHost.RequestRecovery</c> 完成；本方法只负责状态机。</para>
    /// </summary>
    public bool RequestRecovery(string reason)
    {
        if (_state is BackendHealthState.Ready or BackendHealthState.Warm)
        {
            _fault = BackendFault.None;
            _faultSignature = string.Empty;
            return false;
        }

        _state = BackendHealthState.Warm;
        _fault = BackendFault.None;
        _faultSignature = string.Empty;
        _nextEligibleAtMs = 0;
        _backoffIndex = -1;
        _recoveryAttempts = 0;
        _consecutiveFrameFaults = 0;
        return true;
    }

    private void EnterDegraded(BackendFault fault, long now)
    {
        _state = BackendHealthState.Degraded;
        _fault = fault;
        _faultSignature = fault.Signature;
        _sinceMs = now;
        _nextEligibleAtMs = 0;
    }

    private void AdvanceBackoff()
        => _backoffIndex = Math.Min(_backoffIndex + 1, BackoffLadderMs.Length - 1);
}
