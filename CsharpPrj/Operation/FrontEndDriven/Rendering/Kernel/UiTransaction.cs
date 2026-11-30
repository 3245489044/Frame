#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 唯一事实事务边界：Collect → Plan → Consume → Emit（只读，不写界面）。
/// <para>异常不提供 Rollback 公开入口：事务作废并上抛，由调用方按失败信封处理（§5.6）。</para>
/// </summary>
internal sealed class UiTransaction
{
    private readonly IUiFactSink _sink;
    private readonly IUiGeometrySource _geometry;
    private readonly IUiMaterialSource _material;
    private readonly UiObservationLedger _ledger;
    private readonly bool _readObservations;
    private UiWorld? _previous;

    /// <summary>
    /// 事务构造。
    /// <para>本事务只做采集与事实出口，不写界面（写面唯一由布局投影承担）。</para>
    /// </summary>
    internal UiTransaction(
        IUiFactSink sink,
        IUiGeometrySource? geometry = null,
        IUiMaterialSource? material = null,
        UiObservationLedger? ledger = null,
        bool readObservations = true)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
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

        // 事务外观测（布局/主题/锚点/光样）由各自生产者在本次渲染中记账；
        // 唯一消费者取走（清零），本事务因此是观测的唯一消费者。
        var observed = _readObservations
            ? _ledger.Consume(_material)
            : FrameObservations.Empty;
        var facts = UiPlanPass.Facts(world, plan, durations, observed);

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
