using System;
using System.Threading;
using System.Threading.Tasks;
using Operation.HierarchyMethod.Abstractions;
using Share.Foundations.Diagnostics;

namespace Operation.HierarchyMethod.Nodes.Linkage;

/// <summary>
/// 声明流执行器（通用，P2b-B）—— 「合法 no-op 判据 → 入参规划 → 执行 → 三态结论」的单点实现。
/// <para>
/// 复用 <see cref="DeclaredFlowDelegateBase"/> 的未装配诊断与 <c>Committed/Missing/Failed</c> 映射
/// （禁在此另写一套映射；SingleImplementation）；派生类只提供
/// <see cref="IDeclaredFlowInportPlanner{TRequest}"/>。
/// </para>
/// <para>
/// 领域侧用法：<c>new DeclaredFlowExecutor&lt;XxxRequest&gt;(runner, new XxxInportPlanner(), diagnostics)</c>，
/// 端口方法只做一行转发（不重复守卫 / 不重复映射）。
/// </para>
/// </summary>
/// <typeparam name="TRequest">领域富对象请求。</typeparam>
public sealed class DeclaredFlowExecutor<TRequest> : DeclaredFlowDelegateBase
    where TRequest : class
{
    private readonly IDeclaredFlowInportPlanner<TRequest> _planner;

    /// <param name="runner">声明流执行器；<c>null</c> = 未装配（执行时可见化并回报 Missing）。</param>
    /// <param name="planner">入参规划（领域侧单源）。</param>
    /// <param name="diagnostics">诊断端口（缺省空端口 = 不记）。</param>
    public DeclaredFlowExecutor(
        IDeclaredFlowRunner? runner,
        IDeclaredFlowInportPlanner<TRequest> planner,
        IDiagnosticsSink? diagnostics = null)
        : base(runner, diagnostics)
        => _planner = planner ?? throw new ArgumentNullException(nameof(planner));

    /// <summary>执行一次：先判合法 no-op，再按声明面 inports 跑流。</summary>
    public Task<FlowOutcome> RunAsync(TRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_planner.Skip(request) is { } skipped) return Task.FromResult(skipped);
        return base.RunAsync(_planner.Entry, _planner.BuildInports(request), ct);
    }
}
