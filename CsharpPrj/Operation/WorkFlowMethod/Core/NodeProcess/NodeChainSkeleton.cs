﻿#region USINGS
using System;
using System.Threading.Tasks;
using SkeletonFlow;
using WorkflowExecution.Pipeline;
using WorkFlowMethod.Diagnostics;
using WorkFlowMethod.GraphFramework.Services;
using WorkFlowMethod.Infrastructure.Abstractions;
using WorkFlowMethod.Skeletons.NodeProcess.Abstractions;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
using GraphFramework.Models;
#endregion

namespace WorkFlowMethod.Skeletons.NodeProcess
{
    public class NodeChainSkeleton : SkeletonBase<PipelineContext, PipelineContext>
    {
        private readonly INodeChainService _chainService;

        public NodeChainSkeleton(
            INodeChainService chainService = null,
            IWorkflowRuntimeContextAccessor contextAccessor = null)
            : base("NodeChainSkeleton", "从 JSON 创建工作流节点链，注册到图快照")
        {
            _chainService = chainService ?? new NodeChainService(contextAccessor: contextAccessor);
        }

        protected override PipelineContext ExecuteCore(PipelineContext input, SkeletonContext context)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));

            var jsonConfig = input.GetData<string>("NodeChain.JsonConfig");
            var chainCount = input.GetData<int>("NodeChain.ChainCount");
            var workflowId = input.GetData<string>("NodeChain.WorkflowId");

            if (string.IsNullOrEmpty(jsonConfig))
            {
                context.SetItem("NodeChainSkeleton.Status", "Skipped");
                context.SetItem("NodeChainSkeleton.Warning", "未找到 JSON 配置（键: NodeChain.JsonConfig），跳过链创建");
                WorkFlowMethodLog.Warn("NodeChainSkeleton",
                    "未找到 JSON 配置（键: NodeChain.JsonConfig），链创建被跳过（Status=Skipped）");
                return input;
            }

            if (chainCount <= 0)
            {
                context.SetItem("NodeChainSkeleton.Status", "Skipped");
                context.SetItem("NodeChainSkeleton.Warning", "链数量 <= 0（键: NodeChain.ChainCount），跳过链创建");
                WorkFlowMethodLog.Warn("NodeChainSkeleton",
                    $"链数量 <= 0（NodeChain.ChainCount={chainCount}），链创建被跳过（Status=Skipped）");
                return input;
            }

            try
            {
                // 链创建结果自带成败：ChainLoadResult.Success=false 与空节点集都不可被当成成功。
                var result = _chainService.CreateChain<NodeConfig>(jsonConfig, chainCount, workflowId);

                if (!result.Success || result.Definition == null)
                {
                    context.SetItem("NodeChainSkeleton.Status", "Failed");
                    context.SetItem("NodeChainSkeleton.Error", result.Error ?? "链定义加载失败");
                    throw new InvalidOperationException(result.Error ?? "链定义加载失败");
                }

                var nodeCount = result.Definition.AllNodes?.Count ?? 0;
                // 不变量：成功的链必须至少包含一个节点。
                if (nodeCount == 0)
                {
                    const string error = "链定义不包含任何节点";
                    context.SetItem("NodeChainSkeleton.Status", "Failed");
                    context.SetItem("NodeChainSkeleton.Error", error);
                    throw new InvalidOperationException(error);
                }

                input.SetData("NodeChain.ChainInfo", result.Definition);

                context.SetItem("NodeChainSkeleton.NodeCount", nodeCount);
                context.SetItem("NodeChainSkeleton.ChainCount", chainCount);
                context.SetItem("NodeChainSkeleton.WorkflowId", workflowId ?? "default");
                context.SetItem("NodeChainSkeleton.Status", "Success");
            }
            catch (Exception ex)
            {
                context.SetItem("NodeChainSkeleton.Status", "Failed");
                context.SetItem("NodeChainSkeleton.Error", ex.Message);
                throw;
            }

            return input;
        }

        protected override Task<PipelineContext> ExecuteCoreAsync(
            PipelineContext input, SkeletonContext context)
        {
            return Task.FromResult(ExecuteCore(input, context));
        }
    }
}

