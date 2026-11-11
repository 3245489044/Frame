using GraphFramework.Models;
using UniversalMiddleware.Chain;
using WorkFlowMethod.Orchestration;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
using WorkFlowMethod.Orchestration.Context.Runtime;

namespace WorkFlowMethod.Skeletons.NodeProcess.Abstractions
{
    /// <summary>
    /// 链创建契约。
    /// 产出类型为 <see cref="ChainLoadResult{TDefinition}"/>：空节点集无法被表示为成功，
    /// 调用方必须显式处理 <see cref="ChainLoadResult{TDefinition}.Success"/>。
    /// </summary>
    public interface INodeChainService
    {
        ChainLoadResult<Chain<string, TNode>> CreateChain<TNode>(
            string json, int chainCount = 1, string workflowId = null)
            where TNode : NodeConfig;

        ChainLoadResult<Chain<string, TNode>> CreateChainedNodes<TNode>(
            string json, int chainCount,
            WorkflowRuntimeContext context = null, string nodeCallkeyPattern = null)
            where TNode : NodeConfig;
    }
}
