#nullable enable

using System;

namespace Modules.Frameworks.Frame.Capture;

/// <summary>切片推进裁决（**封闭四态**；<see cref="Continue"/> 之外都是本轮 pass 的出口）。</summary>
public enum CaptureSliceVerdict
{
    /// <summary>本片结束，仍可继续下一个切片。</summary>
    Continue = 0,

    /// <summary>本片结束且来源已无剩余主体（由调用方判定；本类不猜）。</summary>
    Complete = 1,

    /// <summary>触到切片数或总时限上限 ⇒ 本 pass 作废（下次重采）。</summary>
    Expired = 2,

    /// <summary>外部作废（内容版本变化等）⇒ 本 pass 作废（下次重采）。</summary>
    Invalidated = 3,
}

/// <summary>
/// 切片预算判据（**纯函数**）：只回答「这一片之后还能不能继续」，不碰像素、不碰载体。
/// <para>
/// 两条上限必须同时存在：只限切片数时，单个病态主体可以把一片拖到任意长；只限时限时，
/// 大量零成本主体可以把 pass 拖成无限次往返。任一触顶 ⇒ <see cref="CaptureSliceVerdict.Expired"/>。
/// </para>
/// </summary>
public static class CaptureSliceBudget
{
    /// <summary>
    /// 一片结束后判定下一步。
    /// </summary>
    /// <param name="policy">策略（数值单源）。</param>
    /// <param name="state">pass 状态（须为推进态）。</param>
    /// <param name="nowMs">当前时刻（ms，与 pass 起始同一时钟）。</param>
    /// <param name="invalidated">外部是否已宣告本 pass 作废（内容版本变化等）。</param>
    public static CaptureSliceVerdict AfterSlice(
        in CapturePassPolicy policy,
        in CapturePassState state,
        long nowMs,
        bool invalidated = false)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (!state.IsActive)
        {
            throw new InvalidOperationException($"pass 不在推进态（当前 {state.Stage}），不得判定切片预算。");
        }

        if (invalidated)
        {
            return CaptureSliceVerdict.Invalidated;
        }

        // 时限用 >=：恰好到达上限即作废，避免「差一毫秒永远继续」。
        if (nowMs - state.StartedAtMs >= policy.PassDeadlineMs)
        {
            return CaptureSliceVerdict.Expired;
        }

        if (state.Slices >= policy.MaxPassSlices)
        {
            return CaptureSliceVerdict.Expired;
        }

        return CaptureSliceVerdict.Continue;
    }

    /// <summary>本片主体数是否已达单片上限（调用方据此换下一片）。</summary>
    /// <param name="policy">策略。</param>
    /// <param name="controlsDone">本片已落笔主体数。</param>
    public static bool IsSliceSaturated(in CapturePassPolicy policy, int controlsDone)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentOutOfRangeException.ThrowIfNegative(controlsDone);
        return controlsDone >= policy.SliceControlBudget;
    }

    /// <summary>本片墙钟是否已达单片预算（入参为已换算的毫秒，避免调用方各自重复换算口径）。</summary>
    /// <param name="policy">策略。</param>
    /// <param name="elapsedMs">本片已耗时（毫秒）。</param>
    public static bool IsSliceTimeUp(in CapturePassPolicy policy, double elapsedMs)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return elapsedMs >= policy.SliceBudgetMs;
    }

    /// <summary>本片墙钟是否已达单片预算（只在主体之间检查，单片最坏 = 单个主体的耗时）。</summary>
    /// <param name="policy">策略。</param>
    /// <param name="sliceStartedAtMs">本片起始时刻（ms）。</param>
    /// <param name="nowMs">当前时刻（ms）。</param>
    public static bool IsSliceTimeUp(in CapturePassPolicy policy, long sliceStartedAtMs, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return nowMs - sliceStartedAtMs >= policy.SliceBudgetMs;
    }
}
