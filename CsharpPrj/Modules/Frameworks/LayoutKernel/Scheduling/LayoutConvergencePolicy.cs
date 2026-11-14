#nullable enable

namespace Modules.Frameworks.LayoutKernel.Scheduling;

/// <summary>布局收敛状态（确定性收敛状态机四态 + 未收敛态）。</summary>
public enum LayoutConvergenceState
{
    /// <summary>本轮投影无实际变更，已收敛（不再入队）。</summary>
    Converged,

    /// <summary>
    /// 本拍已执行重算与投影，但重排预算（<see cref="LayoutConvergencePolicy.MaxReflowRounds"/>）用尽时仍有
    /// 基准回流 / 宿主几何漂移未消费：**「已最新」不成立**，下一拍必须继续重排。
    /// <para>与 <see cref="Retrying"/> 的差别：<c>Retrying</c> = 宿主/基准暂未就绪，按退避窗口再试一次（消耗退避预算）；
    /// <c>Unconverged</c> = 已跑完重算与投影、只是几何还在动（不消耗也不复位退避预算，且不参与
    /// <see cref="LayoutConvergenceMachine.ShouldRetry"/> 的「可重试」判定）。两者不是同一事实的两种写法。</para>
    /// </summary>
    Unconverged,

    /// <summary>瞬态未就绪（宿主已挂载但基准/root 暂未就位）——有限递增退避重试。</summary>
    Retrying,

    /// <summary>宿主未挂载——等待挂载信号，不重试不空转。</summary>
    Blocked,

    /// <summary>结构非法 / 连续无进展——明确放弃并告警，不再调度。</summary>
    Abandoned
}

/// <summary>
/// 布局收敛策略（阈值与判定单源）。
/// <para>所有阈值只在此声明；刷新周期由宿主注入（<c>refreshTickMs</c>），内核不读上层配置。</para>
/// </summary>
public static class LayoutConvergencePolicy
{
    /// <summary>结算趟收敛循环上限。</summary>
    public const int MaxLayoutPasses = 16;

    /// <summary>投影趟收敛循环上限。</summary>
    public const int MaxProjectionPasses = 8;

    /// <summary>
    /// 同一 scope 在一帧（一次 UI 调度轮次）内允许的重排次数（帧边界判定）。
    /// 同帧第二次请求顺延到下一帧，不打断遍历、不误伤合法连锁重排。
    /// </summary>
    public const int MaxReflowsPerScopePerFrame = 1;

    /// <summary>重排退避预算（收敛机对象 = 宿主未就绪次数；与调度 drain 预算分离）。</summary>
    public const int ReflowRetryBudget = 3;

    /// <summary>调度排空预算（调度器对象 = drain 后仍滞留次数；与重排退避分离）。</summary>
    public const int DrainBudget = 3;

    /// <summary>递增退避序列（秒）：1/2/4；只提供延时，不承担终止判定。</summary>
    public static readonly int[] RetryBackoff = { 1, 2, 4 };

    /// <summary>兜底扫描间隔（毫秒）：主回路（Resize/Move）之外的周期性值差扫描频率。</summary>
    public const int GeometrySweepIntervalMs = 1000;

    /// <summary>单个调度工作项内部允许的重排轮数上限（不是投影趟数）。</summary>
    public const int MaxReflowRounds = 2;

    /// <summary>下一次退避（attempt 为 0-based：0→1, 1→2, 2→4）；超出预算返回 null。</summary>
    public static int? NextBackoff(int attempt)
        => attempt >= 0 && attempt < RetryBackoff.Length ? RetryBackoff[attempt] : null;

    /// <summary>唯一放弃判据（attempt = 已消耗退避次数）。</summary>
    public static bool ShouldAbandon(int attempt)
        => attempt >= ReflowRetryBudget;

    /// <summary>
    /// 滞留帧上限（不设常量）：一个调度表拍能容纳多少帧，取决于实测帧成本与实测单次重排耗时。
    /// <para>下限 2 = 「执行帧 + 结算帧」各一帧，是帧边界判定的最小结构，不是调参值。</para>
    /// </summary>
    public static int DerivePendingFrameBudget(double frameIntervalMs, double maxWorkMs, int refreshTickMs)
    {
        var frameCost = System.Math.Max(1.0, System.Math.Max(frameIntervalMs, maxWorkMs));
        var frames = (int)System.Math.Ceiling(refreshTickMs / frameCost);
        return System.Math.Max(2, frames);
    }
}
