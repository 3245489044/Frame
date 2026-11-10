#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 输出协调产物：追踪号 + 三段耗时（gather / plan / total）+ 分域耗时账 + 最终产物。
/// <para>字段名与领域日志 <c>ConversationView_RefreshTrace</c> 一一对应（禁改名）。</para>
/// </summary>
public sealed record RenderOutputTiming(
    string TraceId,
    long GatherMs,
    long PlanMs,
    long TotalMs,
    IReadOnlyDictionary<string, long> Phases,
    RenderOutput Output)
{
    /// <summary>异常降级判定透出（P1）：消费端据此不得把「异常型 Skip」算成功。</summary>
    public bool IsFailure => Output.IsFailure;

    /// <summary>跳过原因透出（P1）：任何 Skip 都必须可归因（None 已在协调器内规范化为 NoChange）。</summary>
    public RenderSkipReason SkipReason => Output.SkipReason;
}

/// <summary>
/// 渲染输出协调器（通用件，唯一实现）：把「追踪号生成 + 分段计时 + 异常收敛为失败型 Skip + 分域耗时账」
/// 从各入口（刷新 / 显式交互 / 数据库页）收敛到一处。
/// <para>
/// 领域只提供 <c>gatherAsync</c>（取数/装配）与 <c>planAsync</c>（区域计划/产物）；
/// 异常一律收敛为 <see cref="RenderOutput.Failed"/>（<see cref="RenderOutput.IsSkip"/> 仍成立、不整页兜底），
/// 由 <c>onFailure</c> 留诊断；与业务显式 <see cref="RenderOutput.Skip"/> 靠 <see cref="RenderOutput.SkipReason"/> 区分。
/// 追踪号工厂由调用方**必填注入**（本层不依赖任何上层刷新框架类型）。
/// </para>
/// </summary>
public static class RenderOutputCoordinator
{
    /// <summary>追踪号：宿主未给 ⇒ 按写回来源前缀经注入工厂生成（交互不得冒充 refresh-N）。</summary>
    /// <param name="traceFactory">追踪号工厂（必填；入参 = 来源前缀，连接层注入刷新框架 <c>RefreshTraceId.New</c> 或宿主自有工厂）。</param>
    public static string ResolveTraceId(UiWriteSource source, string? traceId, Func<string, string> traceFactory)
    {
        ArgumentNullException.ThrowIfNull(traceFactory);
        return string.IsNullOrWhiteSpace(traceId) ? traceFactory(PrefixOf(source)) : traceId!;
    }

    /// <summary>写回来源 → 追踪号前缀（受控词单源）。</summary>
    public static string PrefixOf(UiWriteSource source)
        => source switch
        {
            UiWriteSource.Interactive => "interactive",
            UiWriteSource.Tick => "tick",
            UiWriteSource.Stream => "stream",
            UiWriteSource.Mount => "mount",
            _ => "refresh",
        };

    /// <summary>
    /// 执行一拍：计时取数 → 计时计划；任一阶段异常 ⇒ <see cref="RenderOutput.Failed"/>（不写且可归因）。
    /// <paramref name="phases"/> 为调用方持有的分域耗时账（null ⇒ 不记账但仍计时）。
    /// </summary>
    public static async Task<RenderOutputTiming> BuildAsync(
        UiWriteSource source,
        string? traceId,
        Dictionary<string, long>? phases,
        Func<PhaseTimer, Task> gatherAsync,
        Func<Task<RenderOutput>> planAsync,
        Action<string, Exception>? onFailure,
        Func<string, string> traceFactory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gatherAsync);
        ArgumentNullException.ThrowIfNull(planAsync);

        var trace = ResolveTraceId(source, traceId, traceFactory);
        var timer = new PhaseTimer(phases);
        var started = Environment.TickCount64;
        var gatherDoneAt = started;
        long planMs = 0;

        try
        {
            await gatherAsync(timer).ConfigureAwait(false);
            gatherDoneAt = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            onFailure?.Invoke(trace, ex);
            var failedAt = Environment.TickCount64;
            // P1：异常降级必须可归因（SkipReason=Failure + 异常摘要），不得与「合法跳过」混为一谈；
            // 计划段未进入 ⇒ PlanMs 诚实地为 0（不做假账），总耗时仍按实际失败时刻计。
            return new RenderOutputTiming(trace, failedAt - started, planMs, failedAt - started, timer.Phases,
                RenderOutput.Failed(ex));
        }

        var gatherMs = gatherDoneAt - started;

        RenderOutput output;
        try
        {
            output = await planAsync().ConfigureAwait(false) ?? RenderOutput.Skip;
        }
        catch (Exception ex)
        {
            onFailure?.Invoke(trace, ex);
            output = RenderOutput.Failed(ex);
        }

        var finished = Environment.TickCount64;
        planMs = finished - gatherDoneAt;

        return new RenderOutputTiming(trace, gatherMs, planMs, finished - started, timer.Phases,
            CanonicalizeSkip(output));
    }

    /// <summary>
    /// P1·跳过口径规范化（单源）：
    /// 1) 异常降级 ⇒ 必须是 <see cref="RenderSkipReason.Failure"/>（<see cref="RenderOutput.Failed"/> 已带，此处兜底防丢）；
    /// 2) 无产物且未声明原因 ⇒ 归 <see cref="RenderSkipReason.NoChange"/>——Skip 必须携带原因，消除 None 裸跳过，
    ///    使消费端无法把「异常/未归因」当成「合法无变化」。
    /// </summary>
    private static RenderOutput CanonicalizeSkip(RenderOutput output)
    {
        if (output.IsFailure) return output;
        if (!output.IsSkip) return output;
        return output.SkipReason == RenderSkipReason.None
            ? output with { SkipReason = RenderSkipReason.NoChange }
            : output;
    }
}
