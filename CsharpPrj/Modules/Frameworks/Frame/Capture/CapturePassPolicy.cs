#nullable enable

using System;
using System.Globalization;

namespace Modules.Frameworks.Frame.Capture;

/// <summary>
/// 采集推进策略（**数值单源**）：采集间隔、切片刻度、pass 上限、退休代数、采样上限全部只在本类出现。
/// <para>
/// 为什么必须单源：这些数值过去散落在采集实现里，改一处忘一处会让「同一事实两个判据」——
/// 例如切片上限与 pass 时限同时存在时，谁先生效取决于调用顺序，不可复算。
/// </para>
/// <para>
/// <see cref="IntervalMs"/> 由域侧注入（域自己的刷新节拍），内核不认任何域的常量；
/// 其余默认值即本类公开常量的取值，逐字保持既有实现的行为。
/// </para>
/// </summary>
public sealed class CapturePassPolicy
{
    /// <summary>采样点上限默认值：跨步抽稀后签名 ≤ 本值（55k 点 ≈ 0.2 MiB 签名）。</summary>
    public const int DefaultMaxSamples = 65536;

    /// <summary>单片最多落笔的主体数默认值（真实耗时还受 <see cref="SliceBudgetMs"/> 约束）。</summary>
    public const int DefaultSliceControlBudget = 8;

    /// <summary>单片墙钟预算默认值（ms）：只在两个主体之间检查。</summary>
    public const double DefaultSliceBudgetMs = 4.0;

    /// <summary>一个 pass 最多消耗的切片数默认值（防病态主体把 pass 拖成无限）。</summary>
    public const int DefaultMaxPassSlices = 32;

    /// <summary>一个 pass 的总时限默认值（ms）：超过即作废，保证有界推进。</summary>
    public const int DefaultPassDeadlineMs = 1500;

    /// <summary>退休保留代数默认值：当前帧之外再多留 2 代（避免后台读者读到已释放像素）。</summary>
    public const int DefaultRetentionGenerations = 2;

    /// <summary>构造策略；任一数值非法即抛（不做静默夹紧）。</summary>
    /// <param name="intervalMs">采集间隔（ms；0 = 每拍都允许重采）。</param>
    /// <param name="sliceControlBudget">单片最多落笔主体数。</param>
    /// <param name="sliceBudgetMs">单片墙钟预算（ms）。</param>
    /// <param name="maxPassSlices">单 pass 最多切片数。</param>
    /// <param name="passDeadlineMs">单 pass 总时限（ms）。</param>
    /// <param name="retentionGenerations">退休帧保留代数。</param>
    /// <param name="maxSamples">采样点上限。</param>
    public CapturePassPolicy(
        int intervalMs,
        int sliceControlBudget = DefaultSliceControlBudget,
        double sliceBudgetMs = DefaultSliceBudgetMs,
        int maxPassSlices = DefaultMaxPassSlices,
        int passDeadlineMs = DefaultPassDeadlineMs,
        int retentionGenerations = DefaultRetentionGenerations,
        int maxSamples = DefaultMaxSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(intervalMs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sliceControlBudget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPassSlices);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(passDeadlineMs);
        ArgumentOutOfRangeException.ThrowIfNegative(retentionGenerations);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSamples);

        if (!double.IsFinite(sliceBudgetMs) || sliceBudgetMs <= 0d)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sliceBudgetMs), sliceBudgetMs, "单片预算必须是有限正值。");
        }

        IntervalMs = intervalMs;
        SliceControlBudget = sliceControlBudget;
        SliceBudgetMs = sliceBudgetMs;
        MaxPassSlices = maxPassSlices;
        PassDeadlineMs = passDeadlineMs;
        RetentionGenerations = retentionGenerations;
        MaxSamples = maxSamples;
    }

    /// <summary>采集间隔（ms）。</summary>
    public int IntervalMs { get; }

    /// <summary>单片最多落笔主体数。</summary>
    public int SliceControlBudget { get; }

    /// <summary>单片墙钟预算（ms）。</summary>
    public double SliceBudgetMs { get; }

    /// <summary>单 pass 最多切片数。</summary>
    public int MaxPassSlices { get; }

    /// <summary>单 pass 总时限（ms）。</summary>
    public int PassDeadlineMs { get; }

    /// <summary>退休帧保留代数。</summary>
    public int RetentionGenerations { get; }

    /// <summary>采样点上限。</summary>
    public int MaxSamples { get; }

    /// <summary>按给定采集间隔构造默认策略（域侧注入节拍的唯一入口）。</summary>
    /// <param name="intervalMs">采集间隔（ms）。</param>
    public static CapturePassPolicy ForInterval(int intervalMs) => new(intervalMs);

    /// <summary>稳定文本（日志/断言对账；不含执行者叙述）。</summary>
    public string Describe() => string.Create(
        CultureInfo.InvariantCulture,
        $"interval={IntervalMs}ms;slice={SliceControlBudget}/ctl|{SliceBudgetMs}ms;slices<={MaxPassSlices};deadline={PassDeadlineMs}ms;retire={RetentionGenerations};samples<={MaxSamples}");
}
