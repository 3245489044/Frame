
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Modules.KeySpace.Abstractions;
using Modules.Pipeline;
using Modules.Wiring.Model;
using Modules.Wiring.Runtime;
using SkeletonFlow;
using Share.StateManagement;
using WorkFlowMethod.Execution.Engine;
using WorkFlowMethod.Diagnostics;
using GraphFramework.Directives;
using GraphFramework.Execution;
using GraphFramework.Models;
using GraphFramework.Snapshots;
using WorkFlowMethod.Infrastructure.Abstractions;
using WorkFlowMethod.Skeletons.NodeProcess.Abstractions;
using WorkFlowMethod.Skeletons.NodeProcess.Adapters;
using WorkFlowMethod.Skeletons.NodeProcess.Execution;
using WorkFlowMethod.Skeletons.NodeProcess.Graph;
using WorkFlowMethod.Skeletons.NodeProcess.Lifecycle;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
using WorkFlowMethod.Skeletons.NodeProcess.Wiring;
using Operation.WorkFlowMethod.Nodes.Contracts;

using WfPipelineContext = WorkflowExecution.Pipeline.PipelineContext;
using SMExecutionStatus = Share.StateManagement.ExecutionStatus;

namespace WorkFlowMethod.Skeletons.NodeProcess
{
    public class NodeProcessPipelineBuilder
    {
        /// <summary>节点执行阶段注册名。</summary>
        public const string NodeExecutionStageName = WorkflowExecution.Pipeline.StageAccounting.NodeExecutionStageName;

        /// <summary>
        /// 单步节点执行账本键：<see cref="NodeExecutionStepSkeleton"/> 每轮写入成功/失败，
        /// 循环谓词据此判断「本轮是否显式失败」，而不是把「未写账本」当成功。
        /// </summary>
        public const string NodeExecutionStepLedgerKey = WorkflowExecution.Pipeline.StageAccounting.NodeExecutionStepKey;

        private readonly StagePipeline<WfPipelineContext> _pipeline;
        private INodeOutputStore? _outputStore;
        private NodePersistCoordinator? _persistCoordinator;
        private WorkflowWiringAttachment? _wiring;

        /// <summary>B2：装配期接线闭合报告（未装配 ⇒ null；不改变阶段顺序）。</summary>
        public WorkflowWiringAttachment? Wiring => _wiring;

        public NodeProcessPipelineBuilder(string? name = null)
        {
            _pipeline = new StagePipeline<WfPipelineContext>(
                name ?? "NodeProcessPipeline",
                "NodeProcess 完整执行管线");
        }


        public NodeProcessPipelineBuilder AddGraphDefinition(
            GraphFoundation.Abstractions.IGraph<string, NodeConfig, object> graph,
            SessionFactory? sessionFactory = null)
        {
            var stage = new GraphDefinitionStage(graph, sessionFactory);
            _pipeline.Register(new SkeletonToStageAdapter<WfPipelineContext>(stage));
            return this;
        }

        public NodeProcessPipelineBuilder AddNodeChain(
            INodeChainService? chainService = null,
            IWorkflowRuntimeContextAccessor? contextAccessor = null)
        {
            var stage = new NodeChainSkeleton(chainService, contextAccessor);
            _pipeline.Register(new SkeletonToStageAdapter<WfPipelineContext>(stage));
            return this;
        }

        public NodeProcessPipelineBuilder AddNodeExtractor()
        {
            var adapter = new NodeExtractorAdapter();
            _pipeline.Register(new SkeletonToStageAdapter<WfPipelineContext>(adapter));
            return this;
        }

        public NodeProcessPipelineBuilder AddGraphChainUpdate(
            IContext? context = null,
            DefaultDirectiveApplier<string, NodeConfig, object>? updateService = null)
        {
            var stage = updateService is null
                ? new GraphChainUpdateStage()
                : new GraphChainUpdateStage(updateService);
            _pipeline.Register(new SkeletonToStageAdapter<WfPipelineContext>(stage));
            return this;
        }

        public NodeProcessPipelineBuilder AddNodeExecution(
            IExecutionStateStore<SMExecutionStatus>? stateStore = null,
            Share.StateManagement.INodeExecutionCoordinator? coordinator = null)
        {
            // 直接注册异步阶段：节点异常经 StagePipeline 转成 BlockResult.Fail 并由管线统一终止。
            // 此前用 TryCatch 包裹且无 fallback，等于把节点异常「吞掉后继续跑后继」。
            var executionStage = new NodeExecutionStage(stateStore, coordinator);
            _pipeline.Register(executionStage);
            return this;
        }

        public NodeProcessPipelineBuilder AddNodeLoop(
            ISkeleton<WfPipelineContext, WfPipelineContext>? nodeProcessor = null,
            int maxIterations = 10000,
            Share.StateManagement.INodeExecutor? executor = null,
            int maxConsecutiveFailures = 10)
        {
            // P0-4：注入的处理器必须被真正使用（此前只判断 null，参数值被丢弃）。
            var stepSkeleton = new NodeExecutionStepSkeleton(nodeProcessor, executor);

            var stepPipeline = PipelineUsage.CreateWithContext<WfPipelineContext, WfPipelineContext>(
                name: "NodeLoopStep",
                syncWithCtx: (_, _) => throw new NotSupportedException(
                    "NodeLoopStep 仅支持异步管线执行（请使用 ExecuteAsync）。"),
                asyncWithCtx: async (ctx, pipelineCtx) =>
                {
                    var skeletonCtx = new SkeletonContext();
                    var stepResult = await stepSkeleton.ExecuteAsync(ctx, skeletonCtx).ConfigureAwait(false);

                    // 节点即存储单元：注入 store 时，单节点执行后持久化当前节点产出端口（未注入 → 零回归）
                    if (_outputStore != null)
                    {
                        await NodeOutputPersistStage.PersistAsync(
                                stepResult, _outputStore, pipelineCtx.CancellationToken, _persistCoordinator)
                            .ConfigureAwait(false);

                        // S4 入参读源：将刚持久化的当前节点输出端口水化进参数解析器，
                        // 使下游节点经 MergeParameters 可按 {port} 或 {nodeKey}.{port} 取用。
                        await NodeParameterHydrator.HydrateCurrentNodeAsync(
                                stepResult, _outputStore, pipelineCtx.CancellationToken)
                            .ConfigureAwait(false);
                    }

                    return stepResult;
                });

            var loopPipeline = PipelineUsage.Loop<WfPipelineContext>(
                predicate: (ctx) =>
                {
                    if (string.IsNullOrEmpty(ctx.CurrentNodeKey))
                        return false;

                    if (ctx.GetData<bool>("NodeLoop.StopRequested"))
                        return false;

                    // 单步账本由 NodeExecutionStepSkeleton 每轮显式写入：
                    // 显式失败 → 立即终止，失败节点的后继不再执行。
                    if (ctx.IsStageExplicitlySet(NodeExecutionStepLedgerKey)
                        && !ctx.GetStageSuccess(NodeExecutionStepLedgerKey))
                    {
                        WorkFlowMethodLog.Warn("NodeLoop",
                            $"节点执行显式失败，终止循环：node={ctx.GetData<string>("NodeLoop.LastNodeKey")}, " +
                            $"error={ctx.GetStageError(NodeExecutionStepLedgerKey)}");
                        return false;
                    }

                    // 连续失败熔断：即使单步未抛错，连续失败达到阈值也停止。
                    var consecutiveFailures = ctx.GetData<int>("NodeLoop.ConsecutiveFailures");
                    if (maxConsecutiveFailures > 0 && consecutiveFailures >= maxConsecutiveFailures)
                    {
                        WorkFlowMethodLog.Warn("NodeLoop",
                            $"连续失败达到上限 ({maxConsecutiveFailures})，终止循环：node={ctx.CurrentNodeKey}");
                        return false;
                    }

                    // ERR-01：轮次由 NodeExecutionStepSkeleton 写入，保护不再恒不触发。
                    var loopCount = ctx.GetData<int>("NodeLoop.IterationCount");
                    if (loopCount >= maxIterations)
                    {
                        WorkFlowMethodLog.Warn("NodeLoop",
                            $"循环次数超过最大限制 ({maxIterations})，强制终止：node={ctx.CurrentNodeKey}, " +
                            $"consecutiveFailures={consecutiveFailures}");
                        return false;
                    }

                    WorkFlowMethodLog.Debug("NodeLoop",
                        $"进入下一轮：iteration={loopCount}, node={ctx.CurrentNodeKey}");

                    return true;
                },
                body: stepPipeline);

            _pipeline.Register(new PipelineToStageAdapter(loopPipeline));
            return this;
        }

        /// <summary>
        /// 装配「节点即存储单元」：注册节点输出存储；NodeLoop 循环体内单节点执行后会持久化该节点产出端口。
        /// <paramref name="coordinator"/> 非空时为同 workflowId 写入套单写门（fail-fast + 有界等待）。
        /// 请在 <see cref="AddNodeLoop"/>（或 <see cref="AddAllStages"/>）之前调用；未装配（store 为 null）→ 管线零回归。
        /// </summary>
        public NodeProcessPipelineBuilder AddNodeOutputStore(
            INodeOutputStore? store,
            NodePersistCoordinator? coordinator = null)
        {
            _outputStore = store;
            _persistCoordinator = coordinator;
            return this;
        }

        public NodeProcessPipelineBuilder AddNodeMetrics()
        {
            var metricsStage = new NodeMetricsStage();
            _pipeline.Register(new SkeletonToStageAdapter<WfPipelineContext>(metricsStage));
            return this;
        }

        /// <summary>
        /// B2：装配期接线闭合（Shadow 默认）——读声明/图 → Plan → Freeze → Report。
        /// <para>顺序仍由 Pipeline 决定（D2）；本方法只给出“供给是否闭合”的显式事实。</para>
        /// </summary>
        public NodeProcessPipelineBuilder WithWiring(
            GraphFoundation.Abstractions.IGraph<string, NodeConfig, object> graph,
            IKeySpaceDeclaration? declaration = null,
            string generation = Modules.Wiring.Compile.WiringFreezer.LiveGeneration)
        {
            ArgumentNullException.ThrowIfNull(graph);

            var nodes = new List<NodeConfig>();
            foreach (var nodeKey in graph.GetAllNodeKeys())
            {
                var data = graph.GetNodeData(nodeKey);
                if (data is NodeConfig config) nodes.Add(config);
            }

            var chain = new global::GraphFramework.Models.Chain<string, NodeConfig> { AllNodes = nodes };
            _wiring = WorkflowWiringHost.Attach(chain, declaration: declaration, generation: generation);
            return this;
        }

        public NodeProcessPipelineBuilder WithWiring(
            WiringCatalog catalog,
            string generation = Modules.Wiring.Compile.WiringFreezer.LiveGeneration)
        {
            _wiring = WorkflowWiringHost.Attach(catalog, generation: generation);
            return this;
        }

        public NodeProcessPipelineBuilder AddStage(IPipelineStage<WfPipelineContext> stage)
        {
            ArgumentNullException.ThrowIfNull(stage);
            _pipeline.Register(stage);
            return this;
        }

        public NodeProcessPipelineBuilder AddPipeline(IPipeline<WfPipelineContext, WfPipelineContext> pipeline)
        {
            ArgumentNullException.ThrowIfNull(pipeline);
            _pipeline.Register(new PipelineToStageAdapter(pipeline));
            return this;
        }


        public NodeProcessPipelineBuilder AddAllStages(
            GraphFoundation.Abstractions.IGraph<string, NodeConfig, object> graph,
            SessionFactory? sessionFactory = null,
            INodeChainService? chainService = null,
            IWorkflowRuntimeContextAccessor? contextAccessor = null,
            IExecutionStateStore<SMExecutionStatus>? stateStore = null,
            Share.StateManagement.INodeExecutionCoordinator? coordinator = null,
            ISkeleton<WfPipelineContext, WfPipelineContext>? nodeProcessor = null,
            Share.StateManagement.INodeExecutor? executor = null)
        {
            return this
                .AddGraphDefinition(graph, sessionFactory)
                .AddNodeChain(chainService, contextAccessor)
                .AddNodeExtractor()
                .AddGraphChainUpdate()
                .AddNodeExecution(stateStore, coordinator)
                .AddNodeLoop(nodeProcessor, executor: executor)
                .AddNodeMetrics();
        }


        public StagePipeline<WfPipelineContext> Build()
        {
            return _pipeline;
        }


        private sealed class PipelineToStageAdapter : PipelineStageBase<WfPipelineContext>
        {
            private readonly IPipeline<WfPipelineContext, WfPipelineContext> _pipeline;

            public PipelineToStageAdapter(
                IPipeline<WfPipelineContext, WfPipelineContext> pipeline,
                string? name = null,
                string? description = null)
                : base(name ?? pipeline.Name, description ?? $"{pipeline.Name} (adapted from Pipeline)")
            {
                _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
            }

            protected override async Task ExecuteCoreAsync(WfPipelineContext context, CancellationToken cancellationToken)
            {
                var pipelineCtx = new PipelineContext(cancellationToken);
                await _pipeline.ExecuteAsync(context, pipelineCtx).ConfigureAwait(false);
            }
        }
    }
}
