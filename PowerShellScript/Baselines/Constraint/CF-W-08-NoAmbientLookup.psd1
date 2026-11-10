@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-08-NoAmbientLookup'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-08-NoAmbientLookup.ps1'

    ScanFiles = @{ Value = 357; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：实现侧明确环境查找调用点（AppServiceProvider.Resolve / NodePortContractRegistry.Configure|Shared）。
    FileCounts = @{
        Value = @{
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/EventBinding/EventBindingSystem.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/Lookup/EntityLookup.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/Commands/LayoutInspectSystem.cs' = 6
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/Creation/ConfigDrivenControlFactory.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/Creation/ControlStrategyRegistry.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Layout/LayoutSubsystem.cs' = 3
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Systems/HostBasisSystem.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Systems/LayoutSystem.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Systems/TabContentReflowSystem.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/Html/HtmlInteractionRoutePolicy.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Pipeline/FunctionExecutedRenderBridge.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Pipeline/PipelineCompositionFactory.cs' = 9
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Pipeline/RenderPipelineStages.cs' = 4
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Pipeline/RenderStageRunner.cs' = 5
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Pipeline/RenderValidationStage.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/Lifecycle/ConfigurationLifecycleManager.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/Commands/InitCommandExecutor.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/LoadRender/ConfigLoadRenderService.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/Ports.cs' = 4
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/State/Commands/ContainerCommandExecutor.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/State/StateServiceCollection.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Support/Catalog/UiCatalogLibrary.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Support/Registration/UiCommandLibrary.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Container/HostMountService.cs' = 2
            'Frame/CsharpPrj/Operation/WorkFlowMethod/KeySpace/Adapters/KeySetParse.cs' = 1
            'Frame/CsharpPrj/Operation/WorkFlowMethod/KeySpace/Adapters/WorkflowKeySpaceDefaults.cs' = 1
            'Frame/CsharpPrj/Operation/WorkFlowMethod/WorkflowMethodUseage.cs' = 1
        }
        Origin = 'Debt'
        DueWhen = 'CW-08 环境查找面归零（改为构造注入）后逐项销账'
    }
}
