namespace Share.TaskStatusPool.Loops;

/// <summary>
/// 终止判据输入（全部为结构事实：计数/时长/未结算数；不含质量阈值等不可达条件）。
/// </summary>
/// <param name="Round">已执行轮次（从 1 起；0 = 未知）。</param>
/// <param name="MaxRounds">轮次上限（0 = 不限）。</param>
/// <param name="Fatal">不可容忍失败计数（0 = 未知）。</param>
/// <param name="MaxFatal">不可容忍失败上限（0 = 不限）。</param>
/// <param name="WallMs">已用墙钟毫秒（0 = 未知）。</param>
/// <param name="MaxWallMs">墙钟上限毫秒（0 = 不限）。</param>
/// <param name="NoGain">连续无 macro 推进轮次（空转不产生终止，只用于可见化）。</param>
/// <param name="StagnationLimit">空转上限（0 = 不限）。</param>
/// <param name="HasExternalInput">本轮是否存在新的外部输入。</param>
/// <param name="UnsettledChildren">未结算子任务数。</param>
/// <param name="Halted">控制位是否已置 halt。</param>
public sealed record TerminationInputs(
    int Round = 0,
    int MaxRounds = 0,
    int Fatal = 0,
    int MaxFatal = 0,
    long WallMs = 0,
    long MaxWallMs = 0,
    int NoGain = 0,
    int StagnationLimit = 0,
    bool HasExternalInput = true,
    int UnsettledChildren = 0,
    bool Halted = false);

/// <summary>
/// 终止判据唯一实现（可判定谓词集合，逐条可单测命中）。
/// <para>短路优先：halt → 熔断；预算（轮次/失败/墙钟）→ TO；无输入且无在途子任务 → 完成。
/// 空转（noGain）**不产生终止**（只可见化，见 axiom AX.MacroMicroSeparation / TH-16）。</para>
/// </summary>
public static class TerminationPolicy
{
    /// <summary>是否终止；<paramref name="decision"/> 为终止决策（未终止 = Continue）。</summary>
    public static bool ShouldTerminate(TerminationInputs input, out LoopDecision decision)
    {
        if (input is null)
        {
            decision = LoopDecision.Continue;
            return false;
        }

        if (input.Halted)
        {
            decision = LoopDecision.TripTerminated;
            return true;
        }

        if (input.MaxFatal > 0 && input.Fatal >= input.MaxFatal)
        {
            decision = LoopDecision.Timeout;
            return true;
        }

        if (input.MaxRounds > 0 && input.Round >= input.MaxRounds)
        {
            decision = LoopDecision.Timeout;
            return true;
        }

        if (input.MaxWallMs > 0 && input.WallMs >= input.MaxWallMs)
        {
            decision = LoopDecision.Timeout;
            return true;
        }

        if (!input.HasExternalInput && input.UnsettledChildren <= 0)
        {
            decision = LoopDecision.Complete;
            return true;
        }

        decision = LoopDecision.Continue;
        return false;
    }

    /// <summary>是否空转（noGain 达上限；只可见化，不终止）。</summary>
    public static bool IsStagnant(TerminationInputs input)
        => input is not null && input.StagnationLimit > 0 && input.NoGain >= input.StagnationLimit;
}
