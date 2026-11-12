namespace Modules.Hardware.Scheduling;

/// <summary>
/// 单条配额：某相位、某通道在本次 Begin 时预留的条目数与毫秒数。
/// <para>条目数为 0 表示该通道不按计数限流；毫秒为 0 表示不按时间限流。</para>
/// </summary>
public readonly record struct PhaseQuota(
    FramePhase Phase,
    BudgetChannel Channel,
    int Items,
    double Milliseconds)
{
    public static PhaseQuota Count(FramePhase phase, BudgetChannel channel, int items)
        => new(phase, channel, items, 0d);

    public static PhaseQuota Time(FramePhase phase, BudgetChannel channel, double milliseconds)
        => new(phase, channel, 0, milliseconds);
}
