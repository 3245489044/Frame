@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-08-NoAmbientLookup'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-08-NoAmbientLookup.ps1'

    ScanFiles = @{ Value = 390; Origin = 'Derived'; DueWhen = '' }

    # 语义键登记（path-key-v1）：FileCounts 的键 = ns:<Namespace>/<File>.cs，
    # 由 Constraint\PathKeys.psm1 解析成当前物理路径；目录移动不再逐条改基线。
    # 本次（2026-11-11）并行线 git mv 后 5 处路径失效：4 条文件搬到新目录（namespace 未变 ⇒ ns: 稳定），
    # 1 条 Hosting/Ports.cs 被拆分为 Hosting/Ports/{CsgEntryPoint,WinFormsOutputPort}.cs（命中数 1+3=4，与拆前相等）。
    PathKeys = @{
        Version = 'path-key-v1'
        Ledger  = 'Constraint/_pathkey-ledger.json'
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 显式销账（结构化）：本表当前无销账项。键失效一律先尝试 ns:/mod: 重锚；
    # 只有确认实体不存在且债务不会随实体转移时才登记，且销账后原路径不得复活。
    WriteOffs = @{
        Value   = @()
        Origin  = 'Verdict'
        DueWhen = 'CW-08 环境查找面归零（改为构造注入）后重裁；新增销账项须先确认实体不存在且债务不随实体转移'
    }

    # 棘轮：实现侧明确环境查找调用点（AppServiceProvider.Resolve / NodePortContractRegistry.Configure|Shared）。
    FileCounts = @{
        Value = @{
            'ns:FrontEndDriven.ECS.Systems/EventBindingSystem.cs' = 1
            'ns:FrontEndDriven.ControlLookup/EntityLookup.cs' = 1
            'ns:FrontEndDriven.ControlRender.Commands/LayoutInspectSystem.cs' = 6
            'ns:FrontEndDriven.ECS.Creation/ConfigDrivenControlFactory.cs' = 1
            'ns:FrontEndDriven.ECS/ControlStrategyRegistry.cs' = 2
            'ns:FrontEndDriven.ControlRender.Layout/LayoutSubsystem.cs' = 3
            'ns:FrontEndDriven.ECS.Systems/HostBasisSystem.cs' = 2
            'ns:FrontEndDriven.ECS.Systems/LayoutSystem.cs' = 0
            'ns:FrontEndDriven.ECS.Systems/TabContentReflowSystem.cs' = 1
            'ns:FrontEndDriven.HtmlHosting/HtmlInteractionRoutePolicy.cs' = 1
            'ns:FrontEndDriven.Initial.RenderPipeline/FunctionExecutedRenderBridge.cs' = 1
            'ns:FrontEndDriven.Pipeline/PipelineCompositionFactory.cs' = 9
            'ns:FrontEndDriven.Pipeline/RenderPipelineStages.cs' = 4
            'ns:FrontEndDriven.Pipeline/RenderStageRunner.cs' = 4
            'ns:FrontEndDriven.Pipeline/RenderValidationStage.cs' = 1
            'ns:FrontEndDriven.Lifecycle/ConfigurationLifecycleManager.cs' = 1
            'ns:FrontEndDriven.Lifecycle/InitCommandExecutor.cs' = 1
            'ns:FrontEndDriven.LoadRender/ConfigLoadRenderService.cs' = 1
            # 原 'Hosting/Ports.cs' = 4，并行线拆分为下述两个实体（计数逐文件实测，合计守恒）。
            'ns:Ports/CsgEntryPoint.cs' = 1
            'ns:Ports/WinFormsOutputPort.cs' = 3
            'ns:FrontEndDriven.State.Commands/ContainerCommandExecutor.cs' = 1
            'ns:FrontEndDriven.State/StateServiceCollection.cs' = 2
            'ns:FrontEndDriven/UiCatalogLibrary.cs' = 2
            'ns:FrontEndDriven/UiCommandLibrary.cs' = 1
            'ns:FrontEndDriven.Container/HostMountService.cs' = 2
            'ns:WorkFlowMethod.KeySpace.Adapters/KeySetParse.cs' = 0
            'ns:WorkFlowMethod.KeySpace.Adapters/WorkflowKeySpaceDefaults.cs' = 0
            'ns:WorkFlowMethod.Usage/WorkflowMethodUseage.cs' = 1
        }
        Origin = 'Debt'
        DueWhen = 'CW-08 环境查找面归零（改为构造注入）后逐项销账'
        Sum = 53
    }
}
