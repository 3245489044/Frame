using System;
using System.Collections.Generic;

namespace Modules.Regulation;

/// <summary>收敛判定结果（针对单次 drain 后仍滞留的键）。</summary>
public enum ConvergenceDecisionKind
{
    /// <summary>仍在帧预算内 → 允许重新调度消化。</summary>
    Retry,

    /// <summary>调用方判定不可重试（终态/阻塞）→ 移出待处理，不重新调度。</summary>
    Drop,

    /// <summary>可重试但连续帧滞留超上限 → 终态隔离并通知调用方。</summary>
    Abandon
}

/// <summary>收敛判定（<see cref="ConvergenceDecisionKind"/> + 已累计的连续滞留帧数，1-based）。</summary>
public readonly record struct ConvergenceDecision(ConvergenceDecisionKind Kind, int Attempt);

/// <summary>
/// 收敛控制律（有状态、BCL-only）：把「同一帧内重复执行」与「跨帧滞留」的判定从各处调度循环中收敛为单一实现。
/// <para>
/// 判定维度是**帧**（一次 UI 调度轮次 = 一帧），不是「次数」：同一键在一帧内最多执行
/// <c>maxExecutionsPerFrame</c> 次，超出即返回 false（调用方顺延到下一帧），不设「同拍连续 N 次」的计数器；
/// 跨帧滞留超过 <see cref="PendingFrameBudget"/> 帧才终态隔离（该上限由调用方按现有量推导注入，
/// 替代原「跨拍预算 3」这类无来源、无时间窗的次数计数）。
/// </para>
/// <para>
/// 职责边界：本类只做判定与计数，不持有队列、不执行工作、不调度线程；
/// 阈值一律构造期注入（禁读进程静态全局），键比较由调用方语义决定（默认 Ordinal）。
/// 非线程安全：供单消费者 drain（调用方已有重入守卫）在单线程内使用。
/// </para>
/// </summary>
public sealed class ConvergenceController
{
    private readonly int _maxExecutionsPerFrame;
    private readonly IEqualityComparer<string> _keyComparer;

    /// <summary>连续滞留帧数上限（由调用方按既有量推导后注入；0 = 不设上限）。</summary>
    private int _maxPendingFrames;

    /// <summary>本帧已执行的键（帧边界清空）：同帧第二次请求返回 false。</summary>
    private readonly Dictionary<string, int> _executedInFrame;

    /// <summary>连续滞留帧数（排空即清）：“帧口径”替代跨拍次数预算。</summary>
    private readonly Dictionary<string, int> _pendingFrames;

    private long _frame;

    /// <param name="maxExecutionsPerFrame">同一键在一帧内允许执行的次数；≤0 视为 1。</param>
    /// <param name="maxPendingFrames">初始连续滞留帧上限；0 = 不设上限（运行期可由 <see cref="PendingFrameBudget"/> 注入）。</param>
    /// <param name="keyComparer">键比较器；null → <see cref="StringComparer.Ordinal"/>。</param>
    public ConvergenceController(
        int maxExecutionsPerFrame,
        int maxPendingFrames,
        IEqualityComparer<string>? keyComparer = null)
    {
        _maxExecutionsPerFrame = maxExecutionsPerFrame <= 0 ? 1 : maxExecutionsPerFrame;
        _maxPendingFrames = maxPendingFrames;
        _keyComparer = keyComparer ?? StringComparer.Ordinal;
        _executedInFrame = new Dictionary<string, int>(_keyComparer);
        _pendingFrames = new Dictionary<string, int>(_keyComparer);
    }

    /// <summary>当前帧序号（由调用方在帧边界递增后传入）。</summary>
    public long Frame => _frame;

    /// <summary>当前累计滞留的键数（诊断用）。</summary>
    public int TrackedKeyCount => _pendingFrames.Count;

    /// <summary>
    /// 连续滞留帧上限（帧口径）：由调用方在每帧按现有量推导后注入（见 <c>LayoutConvergencePolicy.DerivePendingFrameBudget</c>）；
    /// 0 = 不设上限（只靠收敛状态机与帧内执行上限约束）。本类**不内置**任何阈值常量。
    /// </summary>
    public int PendingFrameBudget
    {
        get => _maxPendingFrames;
        set => _maxPendingFrames = value < 0 ? 0 : value;
    }

    /// <summary>开始一帧（帧边界）：清空「本帧已执行」账；跨帧滞留账保留到排空为止。</summary>
    public void BeginFrame(long frame)
    {
        _frame = frame;
        _executedInFrame.Clear();
    }

    /// <summary>
    /// 记录一次键执行：同一帧内超过 <c>maxExecutionsPerFrame</c> ⇒ 返回 false（调用方顺延到下一帧）。
    /// </summary>
    public bool TryBeginExecution(string key)
    {
        if (key == null) throw new ArgumentNullException(nameof(key));

        var count = _executedInFrame.TryGetValue(key, out var previous) ? previous : 0;
        if (count >= _maxExecutionsPerFrame) return false;

        _executedInFrame[key] = count + 1;
        return true;
    }

    /// <summary>该键在**本帧**已执行的次数（用于帧顺延日志）。</summary>
    public int ExecutionsThisFrame(string key)
        => _executedInFrame.TryGetValue(key, out var count) ? count : 0;

    /// <summary>
    /// 对一个 drain 后仍滞留的键做帧判定并推进滞留帧计数：
    /// 不可重试 → <see cref="ConvergenceDecisionKind.Drop"/>；
    /// 连续滞留帧数超过 <c>maxPendingFrames</c> → <see cref="ConvergenceDecisionKind.Abandon"/>（并清除其计数）；
    /// 否则 → <see cref="ConvergenceDecisionKind.Retry"/>（滞留帧 +1）。
    /// </summary>
    public ConvergenceDecision ClassifyRemaining(string key, bool retryable)
    {
        if (key == null) throw new ArgumentNullException(nameof(key));

        var frames = (_pendingFrames.TryGetValue(key, out var previous) ? previous : 0) + 1;

        if (!retryable)
        {
            _pendingFrames.Remove(key);
            return new ConvergenceDecision(ConvergenceDecisionKind.Drop, frames);
        }

        if (_maxPendingFrames > 0 && frames > _maxPendingFrames)
        {
            _pendingFrames.Remove(key);
            return new ConvergenceDecision(ConvergenceDecisionKind.Abandon, frames);
        }

        _pendingFrames[key] = frames;
        return new ConvergenceDecision(ConvergenceDecisionKind.Retry, frames);
    }

    /// <summary>帧尾结算：不在待重算集合里的键视为已收敛（清滞留帧账，下一轮从 0 开始）。</summary>
    public void EndFrame(IReadOnlyCollection<string> stillPending)
    {
        if (_pendingFrames.Count == 0) return;

        var live = new HashSet<string>(stillPending, _keyComparer);
        List<string>? settled = null;
        foreach (var key in _pendingFrames.Keys)
        {
            if (!live.Contains(key)) (settled ??= new List<string>()).Add(key);
        }

        if (settled is null) return;
        foreach (var key in settled) _pendingFrames.Remove(key);
    }

    /// <summary>队列已清空（全部收敛）→ 复位所有按键计数，避免健康键积累误判。</summary>
    public void Reset()
    {
        _pendingFrames.Clear();
        _executedInFrame.Clear();
    }

    /// <summary>移除单个键的计数（键被终态移出时调用）。</summary>
    public void Forget(string key) => _pendingFrames.Remove(key);
}
