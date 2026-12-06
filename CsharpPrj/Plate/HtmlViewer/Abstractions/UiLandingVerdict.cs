#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace UiBackend.Abstractions;

/// <summary>
/// 落地裁决（C4 单点）——由 <see cref="UiWriteResult"/> **单向映射**，编排层（EcsEventBus）只读。
/// <para>存在理由：同一事实「这次写回算不算成功」此前在写协调器 / 事件总线 / 桥三层各判一次，
/// 出现「函数成功 + 落地失败」两套结论并存。裁决枚举只在本处产生，禁在调用点再用
/// <see cref="UiWriteStatus"/> 做分支。</para>
/// </summary>
public enum UiLandingVerdict
{
    /// <summary>通道未就绪/预算内延迟（由 Host 通道状态机产出；不由 Result 推断）。</summary>
    Deferred = 0,

    /// <summary>全部目标生效且无冲突。</summary>
    Applied,

    /// <summary>部分生效或存在键冲突/对齐异常。</summary>
    Partial,

    /// <summary>未落地（失败 / 目标缺失 / 内核未就绪 / 整文档拒绝）。</summary>
    Failed,
}

/// <summary>
/// <see cref="UiWriteResult"/> → <see cref="UiLandingVerdict"/> 的**唯一映射实现**（C4）。
/// <para>判据载体 = 结果结构事实（Status / Conflicts / Anomalies），禁执行者叙述。</para>
/// </summary>
public static class UiLandingVerdictRule
{
    /// <summary>结果 → 裁决（null = 未产出结果 ⇒ Failed，不伪装成功）。</summary>
    public static UiLandingVerdict From(UiWriteResult? result)
    {
        if (result is null) return UiLandingVerdict.Failed;

        // 键冲突/对齐异常一律降为 Partial：冲突存在即「有目标未生效」，不得与 Applied 并列。
        var conflicts = result.Conflicts is { Count: > 0 } || result.Anomalies is { Count: > 0 };

        return result.Status switch
        {
            // 无写回动作 = 无需落地，语义上不算失败（与既有 Ecs 判定等价，零回归）。
            UiWriteStatus.Nothing or UiWriteStatus.Skipped => UiLandingVerdict.Applied,
            UiWriteStatus.Applied => conflicts ? UiLandingVerdict.Partial : UiLandingVerdict.Applied,
            UiWriteStatus.Partial => UiLandingVerdict.Partial,
            // 穷尽映射：Failed / NotFound / NotReady / KeyConflict 全部归 Failed（新增值 ⇒ 编译失败）。
            UiWriteStatus.Failed or UiWriteStatus.NotFound or UiWriteStatus.NotReady
                or UiWriteStatus.KeyConflict => UiLandingVerdict.Failed,
        };
    }

    /// <summary>
    /// 一次写回 → 一份结算单（B3 唯一结算点）：目标覆盖、水位资格、重试资格与会话后果。
    /// <para>计划目标集由调用方给出（<paramref name="plannedTargets"/>）；缺省时「整帧完成」退化为
    /// <see cref="UiLandingVerdict.Applied"/> 判定，此时预算裁掉的计划无法与「本来就没有目标」区分。</para>
    /// <para>会话终态**不**由 UI 结算决定：Partial 只表达「可重试」，取消/超时/租约丢失仍走执行异常路径。</para>
    /// </summary>
    public static WriteSettlement Settle(UiWriteResult? result, IReadOnlyCollection<string>? plannedTargets = null)
    {
        if (result is null)
        {
            return new WriteSettlement(
                null,
                UiLandingVerdict.Failed,
                new HashSet<string>(StringComparer.Ordinal),
                new HashSet<string>(StringComparer.Ordinal),
                new Dictionary<string, string>(StringComparer.Ordinal),
                FrameComplete: false,
                CanAdvanceBaseline: false,
                ShouldRetry: true,
                MustTerminateSession: false);
        }

        var failed = new HashSet<string>(result.FailedTargets ?? Array.Empty<string>(), StringComparer.Ordinal);
        var written = new HashSet<string>(result.Written ?? Array.Empty<string>(), StringComparer.Ordinal);
        written.ExceptWith(failed);

        // Skipped 是兼容聚合面（未变 ∪ 失败）；未变面必须剔除失败面，否则同一目标两种终态并存。
        var unchangedSource = (IEnumerable<string>?)result.UnchangedTargets
                              ?? (result.Skipped ?? Array.Empty<string>()).Where(t => !failed.Contains(t));
        var unchanged = new HashSet<string>(unchangedSource, StringComparer.Ordinal);
        unchanged.ExceptWith(failed);
        unchanged.ExceptWith(written);

        // 原因码：目标级优先，缺省按状态给可复算码（禁「失败」这种不可归因文本）。
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var target in failed)
            failures[target] = ReasonOf(result, target, "write-failed");
        foreach (var conflict in result.Conflicts ?? Array.Empty<string>())
            failures.TryAdd(conflict, "key-conflict");
        foreach (var anomaly in result.Anomalies ?? Array.Empty<string>())
            failures.TryAdd(anomaly, "alignment-anomaly");

        var verdict = From(result);
        var covered = new HashSet<string>(written, StringComparer.Ordinal);
        covered.UnionWith(unchanged);

        // 整帧完成 = 裁决 Applied ∧ 无失败面 ∧ 计划目标全被覆盖（预算裁掉的目标不算落地）。
        var frameComplete = verdict == UiLandingVerdict.Applied
                            && failures.Count == 0
                            && (plannedTargets is null || plannedTargets.All(covered.Contains));

        return new WriteSettlement(
            result.TraceId,
            verdict,
            written,
            unchanged,
            failures,
            FrameComplete: frameComplete,
            CanAdvanceBaseline: frameComplete,
            ShouldRetry: !frameComplete,
            MustTerminateSession: false);
    }

    private static string ReasonOf(UiWriteResult result, string target, string fallback)
        => result.TargetReasons is not null
           && result.TargetReasons.TryGetValue(target, out var reason)
           && !string.IsNullOrWhiteSpace(reason)
            ? reason
            : fallback;

    /// <summary>是否已落地（仅 Applied 为真；Partial/Failed/Deferred 一律非落地）。</summary>
    public static bool IsLanded(UiWriteResult? result) => From(result) == UiLandingVerdict.Applied;

    /// <summary>
    /// 是否**触过 DOM**（指标口径，不是落地口径）：Applied ∪ Partial。
    /// <para>存在理由：同一词 <c>applied</c> 曾同时承担「指标计耗时样本」与「裁决算落地」两义，
    /// 导致报告 verdict 与指标 applied 长期互相否定（清单 ERR-1）。两个口径就此分开：
    /// 本谓词只喂指标（延迟分位/整页渲染计数），落地判定一律走 <see cref="IsLanded"/>。</para>
    /// </summary>
    public static bool Touched(UiWriteResult? result)
        => result is not null && result.Status is UiWriteStatus.Applied or UiWriteStatus.Partial;
}

/// <summary>
/// 一次写回的**唯一结算单**（B3）：目标级覆盖、失败原因、整帧完成、baseline 资格、重试资格、会话后果。
/// <para>唯一产生点 = <see cref="UiLandingVerdictRule.Settle"/>；消费方（渲染流水线 / 刷新落地端口 / 事件总线）
/// 不得再用 <see cref="UiWriteStatus"/> 做第二套分支。</para>
/// <para><see cref="TargetCount"/> 用于对账：等于本次计划目标数（Written ∪ Unchanged ∪ Failures）。</para>
/// </summary>
public sealed record WriteSettlement(
    string? TraceId,
    UiLandingVerdict Verdict,
    IReadOnlySet<string> WrittenTargets,
    IReadOnlySet<string> ConfirmedUnchangedTargets,
    IReadOnlyDictionary<string, string> Failures,
    bool FrameComplete,
    bool CanAdvanceBaseline,
    bool ShouldRetry,
    bool MustTerminateSession)
{
    /// <summary>已结算目标数（对账用：计划目标数 == 本值）。</summary>
    public int TargetCount => WrittenTargets.Count + ConfirmedUnchangedTargets.Count + Failures.Count;

    /// <summary>目标是否已确认（已写或已确认未变）。</summary>
    public bool IsConfirmed(string target)
        => WrittenTargets.Contains(target) || ConfirmedUnchangedTargets.Contains(target);
}
