using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Operation.HierarchyMethod.Nodes.Linkage;

/// <summary>
/// 声明流执行器端口（框架）—— 「已声明的一条 [Flow] 跑一次」的抽象；
/// 具体规格解析与运行体由应用层注入（Frame 不感知应用层工作流类型）。
/// </summary>
public interface IDeclaredFlowRunner
{
    /// <summary>跑一次声明流。</summary>
    /// <param name="workflowFile">声明文件名（如 attribution.ushar）。</param>
    /// <param name="inports">入参与其值（null 值不入参，等价「未给」）。</param>
    /// <param name="ct">取消令牌。</param>
    Task<DeclaredFlowRunResult> RunAsync(
        string workflowFile, IReadOnlyDictionary<string, object?> inports, CancellationToken ct = default);
}

/// <summary>
/// 视图取数端口（框架）—— 「一个聚拢视图取值一次」的抽象：由宿主把聚拢执行器（Gather）适配为
/// <c>view 键 → 域值表</c>；框架只按声明面 <c>[Flow] view=</c> / <c>[Node] in=</c> 消费，不感知视图实现。
/// <para>未装配（<c>null</c>）⇒ 执行器只吃调用方入参（旧行为，零回归）。</para>
/// </summary>
public interface IFlowViewSource
{
    /// <summary>取一个视图的数据面（键 = 视图 need 名 / 域键；值 null 视为「未提供」）。</summary>
    /// <param name="viewKey">视图键（<c>[Flow] view=</c> 的声明值）。</param>
    /// <param name="ct">取消令牌。</param>
    Task<IReadOnlyDictionary<string, object?>> ResolveAsync(string viewKey, CancellationToken ct = default);
}

/// <summary>
/// 按需投影执行器（F4，可选能力）：执行器可只跑「达成期望产物」所需的最小步骤集。
/// 未实现本接口 ⇒ 调用方回退全量运行（零回归）。
/// </summary>
public interface IProjectedFlowRunner : IDeclaredFlowRunner
{
    /// <summary>只执行达成 <paramref name="requiredOutputs"/> 所需的最小步骤集。</summary>
    Task<DeclaredFlowRunResult> RunProjectionAsync(
        string workflowFile,
        IReadOnlyCollection<string> requiredOutputs,
        IReadOnlyDictionary<string, object?> inports,
        CancellationToken ct = default);
}
