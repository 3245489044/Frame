#nullable enable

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
            // Failed / NotFound / NotReady / KeyConflict
            _ => UiLandingVerdict.Failed,
        };
    }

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
