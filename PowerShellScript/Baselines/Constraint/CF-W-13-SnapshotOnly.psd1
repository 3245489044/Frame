@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-13-SnapshotOnly'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-13-SnapshotOnly.ps1'

    PathKeys = @{
        Version = 'path-key-v1'
        Ledger  = 'Constraint/_pathkey-ledger.json'
        Origin  = 'Derived'
        DueWhen = ''
    }


    WriteOffs = @{
        Value  = @(
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/Contracts/Schema/ContractValidator.cs'; Kind = 'GONE'; Gate = 'CF-W-13-SnapshotOnly'; Date = '2026-11-11'; Reason = '整类删除（工作树无实体）' }
        )
        Origin = 'Verdict'
        DueWhen = '条目消失时必须在此登记 OriginalPath/Kind/Gate/Date/Reason'
    }
    ScanFiles = @{ Value = 356; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：实现侧裸持有 MutableConfigType（未走 ConfigSnapshot<T>）。
    FileCounts = @{
        Value = @{
            'ns:FrontEndDriven.ECS.Creation/ConfigDrivenControlFactory.cs' = 8
            'ns:FrontEndDriven.Gate/EcsGate.cs' = 1
            'ns:FrontEndDriven.Gate/EcsOperation.cs' = 1
            'ns:FrontEndDriven.HtmlHosting/HtmlBridgeAssembly.cs' = 2
            'ns:FrontEndDriven.HtmlHosting/HtmlUiHost.cs' = 2
            'ns:FrontEndDriven.HtmlHosting/HtmlUiHostAccess.cs' = 1
            'ns:FrontEndDriven.HtmlHosting/HtmlUiHostComposition.cs' = 1
            'ns:FrontEndDriven.HtmlHosting/HtmlUiHostSlot.cs' = 4
            'ns:FrontEndDriven.Pipeline/RenderPipelineComposition.cs' = 1
            'ns:FrontEndDriven.Pipeline/RenderPipelineStages.cs' = 1
            'ns:FrontEndDriven.Pipeline/RenderStageRunner.cs' = 1
            'ns:FrontEndDriven.Lifecycle/ConfigurationLifecycleManager.cs' = 1
            'ns:FrontEndDriven.Lifecycle/InitCommandExecutor.cs' = 2
            'ns:FrontEndDriven.LoadRender/ConfigLoadRenderService.cs' = 1
            'ns:FrontEndDriven.LoadRender/IRenderTargetRouter.cs' = 3
            'ns:FrontEndDriven.ProductionConsole.Console/ConsoleTemplateSet.cs' = 1
            'ns:FrontEndDriven.Shared/ConfigRole.cs' = 5
            'ns:FrontEndDriven.Shared/ControlConfigTarget.cs' = 3
            'ns:FrontEndDriven.Shared/EventBindingFormatter.cs' = 1
            'ns:FrontEndDriven.Shared/EventHelper.cs' = 2
            'ns:FrontEndDriven.Shared/LoadedConfigInfo.cs' = 2
            'ns:FrontEndDriven.State.Projection/BootHostBindingRegistrar.cs' = 2
            'ns:FrontEndDriven.State.Projection/ScopeLifecycleAdapter.cs' = 1
            'ns:FrontEndDriven.Validation/RenderHostCycleGuard.cs' = 1
            # 重锚（非销账）：原 Hosting/Ports.cs 的 2 处裸持有随拆分全部落在同一个后继文件里
            # （末段 Ports.cs → Ports/ 目录，同模块根 FrontEndDriven；EcsInputPort=2 与旧值 2 相等）。
            # CsgEntryPoint.cs / WinFormsOutputPort.cs 实测 0 处；无代码段被删，故不销账。
            'ns:Ports/EcsInputPort.cs' = 2
            'ns:WorkFlowMethod.CSG/CsgIntegrationService.cs' = 1
            'ns:WorkFlowMethod.CallFrame.Abstractions/ICallFrameService.cs' = 1
            'ns:WorkFlowMethod.CallFrame.Core/CallFrameService.cs' = 1
            'ns:WorkFlowMethod.Orchestration.Context.Runtime/WorkflowRuntimeContext.cs' = 2
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ChainComposerFactory.cs' = 3
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ConfigDeduplicationProcessor.cs' = 8
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ConfigRelationHandler.cs' = 3
            'ns:WorkFlowMethod.GraphFramework.Deduplication/NodeChainMergeFacade.cs' = 6
            'ns:WorkFlowMethod.GraphFramework.Services/NodeChainDocuments.cs' = 2
            'ns:WorkFlowMethod.GraphFramework.Services/NodeChainService.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Execution/NodePortContractRegistry.cs' = 2
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Execution/NodeResultExtractor.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess.KeyMapping/KeyProcessor.cs' = 2
            'ns:WorkFlowMethod.Skeletons.NodeProcess/NodeChainSkeleton.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess/NodeConfigFactory.cs' = 2
            'ns:WorkFlowMethod.Skeletons.NodeProcess/NodeProcessPipelineBuilder.cs' = 2
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Wiring/WorkflowWiringCatalogBuilder.cs' = 1
            'ns:WorkFlowMethod.Orchestration.Config/Validation.cs' = 1
            'ns:WorkFlowMethod.Parameters.Abstractions/IParameterConfigProvider.cs' = 5
            'ns:WorkFlowMethod.Parameters/ParameterConfigProvider.cs' = 5
            'ns:WorkFlowMethod.Orchestration.Content/NodeIdentityGenerator.cs' = 4
            'ns:WorkFlowMethod.Orchestration.Content/WorkflowTools.cs' = 3
            'ns:WorkFlowMethod.Orchestration.Content/WorkflowMediator.cs' = 9
            'ns:WorkFlowMethod.Orchestration.Content/WorkflowRegistrar.cs' = 3
            'ns:WorkFlowMethod.Orchestration.Context.Execution/INodeExecutor.cs' = 4
            'ns:WorkFlowMethod.Orchestration.Context.Execution/INodeExecutorFactory.cs' = 3
            'ns:WorkFlowMethod.Usage/WorkflowMethodUseage.cs' = 1
        }
        Origin = 'Debt'
        DueWhen = 'CW-13 配置持有全部换成 ConfigSnapshot<T> 后逐项销账'
        Sum = 127
    }
}

