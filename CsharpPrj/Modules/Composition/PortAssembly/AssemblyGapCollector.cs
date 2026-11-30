#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Composition.PortAssembly;

/// <summary>装配缺口出口：任何来源（端口装配 / 能力探针 / 运行身份）只往这里追加缺口。</summary>
public interface IAssemblyGapSink
{
    /// <summary>上报一条装配缺口。</summary>
    /// <param name="gap">缺口。</param>
    void Report(AssemblyGap gap);
}

/// <summary>
/// 装配缺口收集器（三来源共用门）：先到的缺口不被后到的覆盖，最终一次汇总为一条 <see cref="AssemblyFact"/>。
/// <para>线程安全：三类来源可能在不同相位/线程上报；收集只做追加与快照，不做判定。</para>
/// </summary>
public sealed class AssemblyGapCollector : IAssemblyGapSink
{
    private readonly object _gate = new();
    private readonly List<AssemblyGap> _gaps = new();

    /// <summary>已收集的缺口条数。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _gaps.Count;
            }
        }
    }

    /// <summary>上报一条缺口（空值即编程错误）。</summary>
    /// <param name="gap">缺口。</param>
    public void Report(AssemblyGap gap)
    {
        ArgumentNullException.ThrowIfNull(gap);
        lock (_gate)
        {
            _gaps.Add(gap);
        }
    }

    /// <summary>上报一条降级缺口。</summary>
    /// <param name="source">来源。</param>
    /// <param name="subject">主体。</param>
    /// <param name="reasonCode">原因码。</param>
    /// <param name="detail">细节（可空）。</param>
    public void ReportDegraded(string source, string subject, string reasonCode, string? detail = null)
        => Report(AssemblyGap.Degraded(source, subject, reasonCode, detail));

    /// <summary>上报一条不可路由缺口。</summary>
    /// <param name="source">来源。</param>
    /// <param name="subject">主体。</param>
    /// <param name="reasonCode">原因码。</param>
    /// <param name="detail">细节（可空）。</param>
    public void ReportUnroutable(string source, string subject, string reasonCode, string? detail = null)
        => Report(AssemblyGap.Unroutable(source, subject, reasonCode, detail));

    /// <summary>缺口快照（追加序；调用方不可回写容器）。</summary>
    public IReadOnlyList<AssemblyGap> Snapshot()
    {
        lock (_gate)
        {
            return _gaps.ToArray();
        }
    }

    /// <summary>把端口缺口（期望集 × 报告）与已收集缺口合并为一条事实。</summary>
    /// <param name="scope">作用域。</param>
    /// <param name="expectation">端口期望集。</param>
    /// <param name="report">逐端口装配报告（未装配则为空报告）。</param>
    public AssemblyFact Build(string scope, PortExpectation expectation, PortRegistrationReport? report = null)
        => new AssemblyFactBuilder(expectation, report).AddGaps(Snapshot()).Build(scope);
}
