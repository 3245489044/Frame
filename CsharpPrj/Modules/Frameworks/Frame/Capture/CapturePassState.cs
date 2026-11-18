#nullable enable

using System;

namespace Modules.Frameworks.Frame.Capture;

/// <summary>
/// 一次采集 pass 的阶段（**受控词**：别处不得再写裸字符串或第二套阶段名）。
/// <para>四态封闭：进行中 / 完成 / 过期 / 作废。后两者互不合并——
/// 「被新内容顶掉」（作废）与「超时推进不了」（过期）的处置方向相反（前者重采，后者降级）。</para>
/// </summary>
public enum CapturePassStage
{
    /// <summary>未开始（未建 pass；非推进态）。</summary>
    Idle = 0,

    /// <summary>进行中（可继续切片）。</summary>
    Slicing = 1,

    /// <summary>完成（本 pass 的产物可用）。</summary>
    Completed = 2,

    /// <summary>过期（触到切片数/时限上限；本 pass 作废，下次重采）。</summary>
    Expired = 3,

    /// <summary>作废（内容版本变化等外部原因；本 pass 作废，下次重采）。</summary>
    Invalidated = 4,
}

/// <summary>
/// pass 的推进状态（**不可变值**）：阶段 + 已切片数 + 起始时刻。
/// <para>
/// 推进只经 <see cref="WithSlice"/> / <see cref="Terminate"/>：终态再次推进即抛，禁静默复位
/// （静默复位会让「同一个 pass 的切片数」在两个写者之间漂移，账本随之失真）。
/// </para>
/// </summary>
/// <param name="Stage">当前阶段。</param>
/// <param name="Slices">已完成切片数（≥0）。</param>
/// <param name="StartedAtMs">pass 起始时刻（ms，调用方时钟）。</param>
public readonly record struct CapturePassState(CapturePassStage Stage, int Slices, long StartedAtMs)
{
    /// <summary>未开始状态（不得推进）。</summary>
    public static readonly CapturePassState NotStarted =
        new(CapturePassStage.Idle, 0, 0);

    /// <summary>是否可继续切片。</summary>
    public bool IsActive => Stage == CapturePassStage.Slicing;

    /// <summary>是否已到终态（完成 / 过期 / 作废）。</summary>
    public bool IsTerminal => Stage is CapturePassStage.Completed or CapturePassStage.Expired or CapturePassStage.Invalidated;

    /// <summary>开一个 pass（阶段=Slicing，切片数=0）。</summary>
    /// <param name="nowMs">起始时刻（ms）。</param>
    public static CapturePassState Start(long nowMs) => new(CapturePassStage.Slicing, 0, nowMs);

    /// <summary>记一片已完成；非推进态 ⇒ 抛。</summary>
    public CapturePassState WithSlice()
    {
        if (!IsActive)
        {
            throw new InvalidOperationException($"pass 不在推进态（当前 {Stage}），不得追加切片。");
        }

        return this with { Slices = checked(Slices + 1) };
    }

    /// <summary>终止 pass；已终止或目标非终态 ⇒ 抛（终态只能写一次）。</summary>
    /// <param name="stage">目标终态。</param>
    public CapturePassState Terminate(CapturePassStage stage)
    {
        if (stage is not (CapturePassStage.Completed or CapturePassStage.Expired or CapturePassStage.Invalidated))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "终止目标必须是终态。");
        }

        if (IsTerminal)
        {
            throw new InvalidOperationException($"pass 已终止（当前 {Stage}），不得改判为 {stage}。");
        }

        return this with { Stage = stage };
    }
}
