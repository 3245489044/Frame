@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-03-ImplNoMutableConfigRef'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-03-ImplNoMutableConfigRef.ps1'

    PathKeys = @{
        Version = 'path-key-v1'
        Ledger  = 'Constraint/_pathkey-ledger.json'
        Origin  = 'Derived'
        DueWhen = ''
    }

    ScanFiles = @{ Value = 100; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：核心目录现存的可变配置类型声明（字段/参数/局部/属性）。
    FileCounts = @{
        Value = @{
            'ns:FrontEndDriven.ECS.Creation/ConfigDrivenControlFactory.cs' = 8
            'ns:FrontEndDriven.Gate/EcsGate.cs' = 1
            'ns:FrontEndDriven.Gate/EcsOperation.cs' = 1
            'ns:FrontEndDriven.Lifecycle/ConfigurationLifecycleManager.cs' = 1
            'ns:FrontEndDriven.Lifecycle/InitCommandExecutor.cs' = 2
            # 已还清：2026-11-11 实测 0 处（ConfigLoadOutcome 改为泛型推断）。
            'ns:FrontEndDriven.LoadRender/ConfigLoadRenderService.cs' = 0
            'ns:FrontEndDriven.LoadRender/IRenderTargetRouter.cs' = 3
            'ns:FrontEndDriven.Pipeline/RenderPipelineComposition.cs' = 1
            'ns:FrontEndDriven.Pipeline/RenderPipelineStages.cs' = 1
            'ns:FrontEndDriven.Pipeline/RenderStageRunner.cs' = 1
            'ns:FrontEndDriven.Shared/EventBindingFormatter.cs' = 1
            'ns:FrontEndDriven.Shared/EventHelper.cs' = 2
            'ns:FrontEndDriven.State.Projection/BootHostBindingRegistrar.cs' = 2
            'ns:FrontEndDriven.State.Projection/ScopeLifecycleAdapter.cs' = 1
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ChainComposerFactory.cs' = 3
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ConfigDeduplicationProcessor.cs' = 8
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ConfigRelationHandler.cs' = 3
            'ns:WorkFlowMethod.GraphFramework.Deduplication/NodeChainMergeFacade.cs' = 5
            'ns:WorkFlowMethod.GraphFramework.Services/NodeChainDocuments.cs' = 2
            'ns:WorkFlowMethod.GraphFramework.Services/NodeChainService.cs' = 1
            'ns:WorkFlowMethod.Orchestration.Config/Validation.cs' = 1
            'ns:WorkFlowMethod.Orchestration.Context.Runtime/WorkflowRuntimeContext.cs' = 2
            'ns:WorkFlowMethod.Parameters.Abstractions/IParameterConfigProvider.cs' = 5
            'ns:WorkFlowMethod.Parameters/ParameterConfigProvider.cs' = 5
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Execution/NodePortContractRegistry.cs' = 2
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Execution/NodeResultExtractor.cs' = 1
        }
        Origin = 'Debt'
        DueWhen = 'CW-03 核心面归零（改为 ConfigSnapshot/值对象读取）后逐项销账'
        Sum = 63
    }
}
