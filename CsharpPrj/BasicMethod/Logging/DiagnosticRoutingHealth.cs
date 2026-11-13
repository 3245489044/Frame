using ContractFramework.Diagnostics;
using ContractFramework.Runtime;

namespace Common.Diagnostics;

/// <summary>两个分发口的路由读数（宿主启动汇总/断言共用同一形状）。</summary>
public readonly record struct DiagnosticRoutingSnapshot(
    long DiagnosticPublished,
    long DiagnosticUnrouted,
    long DiagnosticSinkErrors,
    int DiagnosticSinks,
    long JudgmentPublished,
    long JudgmentBlocked,
    long JudgmentUnrouted,
    long JudgmentSinkErrors,
    int JudgmentSinks);

/// <summary>
/// 分发口装配的读点与断言点：把「有事实但没有接收方」从安静计数变成可归因失败事实。
/// <para>为什么必须有：<see cref="DiagnosticRouter.Unrouted"/> / <see cref="JudgmentHub.Unrouted"/>
/// 此前零读点 ⇒ 装配漏接永远不红（事实只进证据环，进程退出即丢）。
/// 读点 = <see cref="Snapshot"/>，断言 = <see cref="Verify"/>（返回本次产出的失败事实 msgId）。</para>
/// <para>失败事实直接经 <see cref="DiagnosticReportLogSink.Emit"/> 落盘、不经分发口：
/// 悬空的那一侧正是分发口本身，经它上报会让失败事实一起悬空。</para>
/// </summary>
public static class DiagnosticRoutingHealth
{
    private const string Module = "Diagnostics";

    /// <summary>当前路由读数（只读快照）。</summary>
    public static DiagnosticRoutingSnapshot Snapshot() => new(
        DiagnosticRouter.Published,
        DiagnosticRouter.Unrouted,
        DiagnosticRouter.SinkErrors,
        DiagnosticRouter.SinkCount,
        JudgmentHub.Published,
        JudgmentHub.Blocked,
        JudgmentHub.Unrouted,
        JudgmentHub.SinkErrors,
        JudgmentHub.SinkCount);

    /// <summary>
    /// 路由断言：接收方缺失、存在悬空上报、接收方异常，各产一条可归因失败事实。
    /// <para>返回本次产出的 msgId 列表；空列表 = 路由健康（调用方可直接以此判 red）。</para>
    /// </summary>
    /// <param name="trigger">触发点标识（落盘字段，用于区分启动/汇总/关停各次断言）。</param>
    public static IReadOnlyList<string> Verify(string trigger)
    {
        var s = Snapshot();
        var produced = new List<string>(6);

        if (s.DiagnosticSinks <= 0)
            produced.Add(Emit("diagnostic.routing.sink_missing", DiagnosticSeverity.Error, "diagnostic", s, trigger,
                "诊断分发口没有接收方：结构化上报只进证据环，装配断言失败（DiagnosticRouter.Subscribe 未接）"));
        if (s.JudgmentSinks <= 0)
            produced.Add(Emit("diagnostic.routing.sink_missing", DiagnosticSeverity.Error, "judgment", s, trigger,
                "判据分发口没有接收方：裁决只进证据环，装配断言失败（JudgmentHub.Subscribe 未接）"));

        if (s.DiagnosticUnrouted > 0)
            produced.Add(Emit("diagnostic.routing.unrouted", DiagnosticSeverity.Error, "diagnostic", s, trigger,
                "存在无接收方而被记录的结构化上报（count 可查，事实已丢）"));
        if (s.JudgmentUnrouted > 0)
            produced.Add(Emit("diagnostic.routing.unrouted", DiagnosticSeverity.Error, "judgment", s, trigger,
                "存在无接收方而被记录的裁决（count 可查，事实已丢）"));

        if (s.DiagnosticSinkErrors > 0)
            produced.Add(Emit("diagnostic.routing.sink_error", DiagnosticSeverity.Warning, "diagnostic", s, trigger,
                "诊断接收方抛异常（已隔离，部分上报未落盘）"));
        if (s.JudgmentSinkErrors > 0)
            produced.Add(Emit("diagnostic.routing.sink_error", DiagnosticSeverity.Warning, "judgment", s, trigger,
                "判据接收方抛异常（已隔离，部分裁决未落盘）"));

        return produced;
    }

    private static string Emit(
        string msgId,
        DiagnosticSeverity severity,
        string bus,
        DiagnosticRoutingSnapshot snapshot,
        string trigger,
        string message)
    {
        var isDiagnostic = bus == "diagnostic";
        var report = new DiagnosticReport(
            msgId: msgId,
            severity: severity,
            module: Module,
            message: message,
            // 按「总线 + 触发点」折叠：断言失败是状态，不是流水。
            collapseKey: bus + "|" + trigger,
            fields: new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["bus"] = bus,
                ["trigger"] = trigger,
                ["published"] = isDiagnostic ? snapshot.DiagnosticPublished : snapshot.JudgmentPublished,
                ["unrouted"] = isDiagnostic ? snapshot.DiagnosticUnrouted : snapshot.JudgmentUnrouted,
                ["sinkErrors"] = isDiagnostic ? snapshot.DiagnosticSinkErrors : snapshot.JudgmentSinkErrors,
                ["sinkCount"] = isDiagnostic ? snapshot.DiagnosticSinks : snapshot.JudgmentSinks,
                ["blocked"] = isDiagnostic ? 0 : snapshot.JudgmentBlocked,
            },
            windowMs: 0);
        DiagnosticReportLogSink.Emit(report);
        return msgId;
    }
}
