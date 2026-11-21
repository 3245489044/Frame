using System.Collections.Generic;
using Operation.HierarchyMethod.Abstractions;

namespace Operation.HierarchyMethod.Nodes.Linkage;

/// <summary>
/// 声明流入参规划端口（通用扩展点，P2b-B）—— 「富对象 → 声明面 inports」的**唯一适配面**。
/// <para>
/// 分工（O-1）：
/// 编排（何时 / 什么顺序）= 声明面 <c>[Flow]</c>；
/// 入参整形（富对象 → 字符串/JSON 值表）= 本端口实现（领域侧，纯计算）；
/// 执行 / 未装配诊断 / 三态映射 = <see cref="DeclaredFlowExecutor{TRequest}"/>（单点，禁各领域另写）。
/// </para>
/// <para>
/// 纪律：实现方不得调用执行器 / 不得吞异常；<see cref="BuildInports"/> 只做数据整形，
/// 不得在此做步骤顺序或分支决策（`SEP.DeclarativeProcessDisjoint`）。
/// </para>
/// </summary>
/// <typeparam name="TRequest">领域富对象请求（调用面载荷）。</typeparam>
public interface IDeclaredFlowInportPlanner<in TRequest>
{
    /// <summary>目标声明流数据行（文件名 / 流号 / 标签 / 主语键）—— 单源取 <c>BookkeepingFlowCatalog</c>。</summary>
    DeclaredFlowEntry Entry { get; }

    /// <summary>
    /// 合法 no-op 判据：返回非 <c>null</c> 即跳过执行并以此结论回报（<c>null</c> = 正常执行）。
    /// <para>空主语等「合法跳过」必须走此处（禁在执行器或调用点各写一遍）。</para>
    /// </summary>
    FlowOutcome? Skip(TRequest request) => null;

    /// <summary>
    /// 把富对象压成声明面 inports（键 = 声明面 <c>inports=</c> 逐字同名；值 <c>null</c> 视为「未给」）。
    /// </summary>
    IReadOnlyDictionary<string, object?> BuildInports(TRequest request);
}
