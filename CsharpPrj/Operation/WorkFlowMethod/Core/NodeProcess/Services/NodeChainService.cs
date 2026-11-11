#region USINGS
using System;
using GraphFramework.Models;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using GraphFoundation;
using GraphFoundation.Abstractions;
using GraphFoundation.Core;
using Modules.GraphProcessing.Orchestration;
using UniversalMiddleware.Chain;
using WorkFlowMethod.Infrastructure.Abstractions;
using WorkFlowMethod.Orchestration;
using WorkFlowMethod.Skeletons.NodeProcess.Abstractions;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
using WorkFlowMethod.Orchestration.IdManagement;
using WorkFlowMethod.Orchestration.Content;
using WorkFlowMethod.Orchestration.Context.Runtime;
#endregion

namespace WorkFlowMethod.GraphFramework.Services
{
    public class NodeChainService : INodeChainService
    {
        private const string DefaultQuerySteps =
            "\"WhereNoOutputs\",\"WhereSymbolMatchfigure\", \"SelectManyInputs\"";

        private readonly IWorkflowDeserializer _deserializer;
        private readonly INodeIdentityGenerator _identityGen;
        private readonly IWorkflowRuntimeContextAccessor _contextAccessor;

        public NodeChainService(
            IWorkflowDeserializer deserializer = null,
            INodeIdentityGenerator identityGen = null,
            IWorkflowRuntimeContextAccessor contextAccessor = null)
        {
            _deserializer = deserializer ?? new WorkflowDeserializer();
            _identityGen = identityGen ?? new DefaultNodeIdentityGenerator();
            _contextAccessor = contextAccessor ?? new WorkflowRuntimeContextAccessor();
        }

        private WorkflowRuntimeContext EnsureContext(string workflowId = null)
        {
            return _contextAccessor.GetOrCreateContext(workflowId);
        }

        public ChainLoadResult<Chain<string, TNode>> CreateChain<TNode>(
            string json, int chainCount = 1, string workflowId = null)
            where TNode : NodeConfig
        {
            global::GraphFramework.Helpers.Guard.AgainstNullOrEmpty(json, nameof(json));
            global::GraphFramework.Helpers.Guard.AgainstNonPositive(chainCount, nameof(chainCount));
            var ctx = EnsureContext(workflowId);

            var typedResult = CreateChainedNodes<TNode>(json, chainCount, ctx);
            if (!typedResult.Success || typedResult.Definition == null)
                return ChainLoadResult<Chain<string, TNode>>.Fail(
                    typedResult.Error ?? "创建链失败：未产出链定义");

            var typed = typedResult.Definition;
            // 不变量：成功的链必须至少包含一个节点。空链在构造期即被拒绝，不进入任何下游。
            if (typed.AllNodes == null || typed.AllNodes.Count == 0)
                return ChainLoadResult<Chain<string, TNode>>.Fail(
                    $"链定义不包含任何节点（chainCount={chainCount}, workflowId={workflowId ?? "default"}）");

            var nodeConfigChain = new Chain<string, NodeConfig>
            {
                StartNode = typed.StartNode,
                EndNode = typed.EndNode,
                AllNodes = typed.AllNodes.Cast<NodeConfig>().ToList()
            };
            ctx.RegisterChain(workflowId ?? "default", nodeConfigChain);

            return ChainLoadResult<Chain<string, TNode>>.Ok(typed);
        }

        public ChainLoadResult<Chain<string, TNode>> CreateChainedNodes<TNode>(
            string json, int chainCount,
            WorkflowRuntimeContext context = null, string nodeCallkeyPattern = null)
            where TNode : NodeConfig
        {
            context ??= EnsureContext(null);

            if (chainCount <= 0)
                return ChainLoadResult<Chain<string, TNode>>.Fail($"链数量必须为正数（chainCount={chainCount}）");

            var baseNodes = _deserializer.Deserialize<TNode>(json);
            if (baseNodes?.AllNodes == null || baseNodes.AllNodes.Count == 0)
                return ChainLoadResult<Chain<string, TNode>>.Fail(
                    "JSON 反序列化后不包含任何节点（AllNodes 为空或键名不匹配）");

            var graph = new CoreGraph<string, TNode, object>();
            var orchestration = new Modules.GraphProcessing.Orchestration.OrchestrationService<string, TNode, object>(
                graph,
                keyExtractor: n => n.basicConfig?.Callkey,
                setPosition: (n, pos) => { },
                cloner: n => DeepCloneNode(n),
                keyConverter: i => i.ToString());

            var template = (TNode)baseNodes.AllNodes[0];
            var result = orchestration.CreateMultipleChains(template, chainCount, baseNodes.AllNodes.Count);

            var allNodes = new List<TNode>();
            var missingKeys = new List<string>();
            foreach (var chainResult in result.CreatedChains)
            {
                foreach (var key in chainResult.NodeKeys)
                {
                    var node = graph.GetNodeData(key);
                    if (node != null)
                    {
                        context.RegisterNode(node);
                        allNodes.Add(node);
                    }
                    else
                    {
                        missingKeys.Add(key);
                    }
                }
            }

            // 图中取不到的节点不能被静默过滤：任何丢失都为失败，并给出缺失键。
            if (missingKeys.Count > 0)
                return ChainLoadResult<Chain<string, TNode>>.Fail(
                    $"链节点在图中取不到（{missingKeys.Count} 个）：{string.Join(", ", missingKeys)}");

            if (allNodes.Count == 0)
                return ChainLoadResult<Chain<string, TNode>>.Fail(
                    $"多链创建未产出任何节点（chainCount={chainCount}）");

            var chain = new Chain<string, TNode>
            {
                StartNode = allNodes.FirstOrDefault(),
                EndNode = allNodes.LastOrDefault(),
                AllNodes = allNodes
            };

            return ChainLoadResult<Chain<string, TNode>>.Ok(chain);
        }

        private static TNode DeepCloneNode<TNode>(TNode source) where TNode : NodeConfig
        {
            var json = JsonConvert.SerializeObject(source);
            return JsonConvert.DeserializeObject<TNode>(json);
        }
    }
}
