#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 唯一事务边界：Collect → Plan → Apply → Present → Commit，相位不可逆。
/// <para>异常不提供 Rollback 公开入口：事务作废并上抛，由调用方按失败信封处理（§5.6）。</para>
/// </summary>
internal sealed class UiTransaction
{
    private readonly IUiFactSink _sink;
    private readonly bool _applyEnabled;
    private readonly IUiGeometrySource _geometry;
    private UiWorld? _previous;

    internal UiTransaction(IUiFactSink sink, bool applyEnabled, IUiGeometrySource? geometry = null)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _applyEnabled = applyEnabled;
        _geometry = geometry ?? NullGeometrySource.Instance;
    }

    internal FrameFacts Run(Control root, string scope)
    {
        var durations = new Dictionary<string, double>(StringComparer.Ordinal);
        var total = Stopwatch.StartNew();

        var collect = Stopwatch.StartNew();
        var world = UiCollectPass.Collect(root);
        collect.Stop();
        durations["collect"] = collect.Elapsed.TotalMilliseconds;

        var planWatch = Stopwatch.StartNew();
        var plan = UiPlanPass.Plan(world, _previous, _geometry);
        planWatch.Stop();
        durations["plan"] = planWatch.Elapsed.TotalMilliseconds;

        var applyWatch = Stopwatch.StartNew();
        var applied = _applyEnabled ? UiApplyPass.ApplyWinForms(plan, world) : 0;
        applyWatch.Stop();
        durations["apply"] = applyWatch.Elapsed.TotalMilliseconds;
        durations["appliedControls"] = applied;

        var facts = UiPlanPass.Facts(world, plan, durations);

        var presentWatch = Stopwatch.StartNew();
        var ticket = UiPresentPass.Present(plan, facts);
        presentWatch.Stop();
        durations["present"] = presentWatch.Elapsed.TotalMilliseconds;

        // I5：零变化不呈现、不落事实（心跳由呈现层自有机制承担，不由本账承担）。
        if (!ReferenceEquals(ticket, PresentTicket.None) && plan.Changed)
            _sink.Emit(ticket.Facts, scope, plan.Revision.ToString());

        total.Stop();
        durations["total"] = total.Elapsed.TotalMilliseconds;

        _previous = world;
        return facts;
    }
}

/// <summary>事实出口默认实现：委托为 null 时**不产生任何输出**（影子期零日志）。</summary>
internal sealed class UiFactSink : IUiFactSink
{
    private readonly Action<FrameFacts, string, string>? _emit;
    private readonly Action<FrameFacts, string>? _detail;

    internal UiFactSink(Action<FrameFacts, string, string>? emit, Action<FrameFacts, string>? detail)
    {
        _emit = emit;
        _detail = detail;
    }

    void IUiFactSink.Emit(FrameFacts facts, string scope, string transactionId)
        => _emit?.Invoke(facts, scope, transactionId);

    void IUiFactSink.EmitDetail(FrameFacts facts, string reason)
        => _detail?.Invoke(facts, reason);
}
