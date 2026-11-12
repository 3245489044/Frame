namespace Modules.Hardware.Scheduling;

/// <summary>
/// 单相位在一帧内的额度声明：毫秒上限、条目上限、主记账通道、执行车道标签与是否可跳过。
/// <para>毫秒/条目为 0 表示该维度<b>不设上限</b>（只度量，不拦截）；与既有 <c>FrameBudget</c> 的
/// 「≤0 = 不限」口径一致，避免出现「0 额度 ⇒ 每帧零工作」的静默停机。</para>
/// <para><see cref="Lane"/> 只是标签（由宿主按既有 6 条车道填写），本工程不引用线程类型，
/// 因此不会在 Hardware 层新增车道枚举或反向依赖 Threading。</para>
/// </summary>
public readonly record struct FramePhaseQuota(
    FramePhase Phase,
    double Milliseconds = 0d,
    int Items = 0,
    BudgetChannel? Channel = null,
    string Lane = "",
    bool Optional = false)
{
    /// <summary>只度量、不限额的相位声明。</summary>
    public static FramePhaseQuota Measure(FramePhase phase, string lane)
        => new(phase, Lane: lane);

    /// <summary>按毫秒限额的相位声明（主通道可空：时间账记在相位汇总上）。</summary>
    public static FramePhaseQuota Time(FramePhase phase, double milliseconds, string lane,
        BudgetChannel? channel = null, bool optional = false)
        => new(phase, milliseconds, 0, channel, lane, optional);

    /// <summary>按条目限额的相位声明（用于链路上的块数/绘制数通道）。</summary>
    public static FramePhaseQuota Count(FramePhase phase, BudgetChannel channel, int items, string lane,
        bool optional = false)
        => new(phase, 0d, items, channel, lane, optional);
}
