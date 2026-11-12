namespace Modules.Hardware.Scheduling;

/// <summary>
/// 相位超支后的降级策略：帧泵只报事实，是否「跳过本帧剩余可跳过相位」由策略决定。
/// </summary>
public interface IFrameDegradePolicy
{
    /// <summary>
    /// 某相位执行完毕（或整帧耗时超目标）后询问是否降级。
    /// <returns>true = 跳过本帧后续 <see cref="FramePhaseQuota.Optional"/> 相位；false = 继续。</returns>
    /// </summary>
    bool ShouldSkipRemaining(in FrameDegradeInput input);
}

/// <summary>降级判定的输入事实（只读，不参与记账）。</summary>
public readonly record struct FrameDegradeInput(
    FramePhase Phase,
    double PhaseElapsedMs,
    double PhaseQuotaMs,
    double FrameElapsedMs,
    double FrameTargetMs)
{
    /// <summary>本相位相对自身额度超支（额度未声明时为 false）。</summary>
    public bool PhaseOver => PhaseQuotaMs > 0d && PhaseElapsedMs > PhaseQuotaMs;

    /// <summary>整帧耗时已超目标。</summary>
    public bool FrameOver => FrameTargetMs > 0d && FrameElapsedMs > FrameTargetMs;

    /// <summary>任一超支事实成立。</summary>
    public bool OverBudget => PhaseOver || FrameOver;
}

/// <summary>
/// 默认降级：任一超支事实成立就跳过本帧后续可跳过相位。
/// <para>不跨帧结转、不借用下一帧额度：被跳过的相位只在本帧缺席，下一帧重新从完整额度开始。</para>
/// </summary>
public sealed class SkipOptionalOnOverrun : IFrameDegradePolicy
{
    public static readonly SkipOptionalOnOverrun Instance = new();

    public bool ShouldSkipRemaining(in FrameDegradeInput input) => input.OverBudget;
}
