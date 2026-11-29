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
    private readonly IUiMaterialSource _material;
    private readonly UiObservationLedger _ledger;
    private readonly bool _readObservations;
    private UiWorld? _previous;

    /// <summary>
    /// 事务构造。
    /// <para><paramref name="readObservations"/>=true 者即「观测唯一消费者」：同一帧内只允许一个事务取走观测，
    /// 写面事务（Apply）必须传 false，禁两个入口各取一次（E2）。</para>
    /// </summary>
    internal UiTransaction(
        IUiFactSink sink,
        bool applyEnabled,
        IUiGeometrySource? geometry = null,
        IUiMaterialSource? material = null,
        UiObservationLedger? ledger = null,
        bool readObservations = true)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _applyEnabled = applyEnabled;
        _geometry = geometry ?? NullGeometrySource.Instance;
        _material = material ?? NullMaterialSource.Instance;
        _ledger = ledger ?? UiKernelEntry.FrameLedger;
        _readObservations = readObservations;
    }

    internal FrameFacts Run(Control root, string scope)
    {
        var durations = new Dictionary<string, double>(StringComparer.Ordinal);
        var total = Stopwatch.StartNew();

        var collect = Stopwatch.StartNew();
        var world = UiCollectPass.Collect(root, _material);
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

        // 事务外观测（布局/主题/锚点/光样）由各自生产者在本次渲染中记账；
        // 唯一消费者取走（清零），写面事务传 readObservations=false 因而不会吃掉本帧观测。
        var observed = _readObservations
            ? _ledger.Consume(_material)
            : FrameObservations.Empty;
        var facts = UiPlanPass.Facts(world, plan, durations, observed);

        var presentWatch = Stopwatch.StartNew();
        _ = UiPresentPass.Present(plan, facts);
        presentWatch.Stop();
        durations["present"] = presentWatch.Elapsed.TotalMilliseconds;

        // 事实出口：每事务恰一条（I5 只管「不呈现/不 Apply」，不管「事实不可见」）。
        // 零变化帧同样落账——降级/锚点/主题的稳态事实需要独立于「是否有变更」的出口（TH-23）。
        _sink.Emit(facts, scope, plan.Revision.ToString());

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
