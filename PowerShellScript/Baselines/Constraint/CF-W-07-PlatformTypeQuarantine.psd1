@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-07-PlatformTypeQuarantine'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-07-PlatformTypeQuarantine.ps1'

    ScanFiles = @{ Value = 357; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：平台隔离边界之外的平台类型出现点（含 using 与 Control 类型引用）。
    FileCounts = @{
        Value = @{
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/EventBinding/EcsEventBus.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/EventBinding/EventBindingSystem.cs' = 3
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/EventBinding/InputCapturePort.cs' = 5
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/State/EcsStateAccessor.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/Lookup/Container/EcsConfigContainer.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/Commands/LayoutInspectSystem.cs' = 13
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/Creation/ControlStaticDataApplier.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Layout/ContainerBasisResolver.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Layout/LayoutProjector.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Layout/LayoutQuery.cs' = 3
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Layout/LayoutSubsystem.cs' = 9
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Systems/HostBasisSystem.cs' = 5
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Systems/LayoutSystem.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Systems/TabContentReflowSystem.cs' = 6
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Gate/EcsGate.cs' = 3
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Gate/EcsOperation.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Html/ObservedHtmlChannel.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Pipeline/RenderPipelineComposition.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Pipeline/RenderPipelineStages.cs' = 4
            'Frame/CsharpPrj/Operation/FrontEndDriven/Rendering/Pipeline/RenderStageRunner.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/WinFormsUIDispatcher.cs' = 4
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/LoadRender/ConfigLoadRenderService.cs' = 2
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/Ports.cs' = 6
            'Frame/CsharpPrj/Operation/FrontEndDriven/Contracts/Schema/ControlTypeRegistry.cs' = 3
            'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/Events/EventSubscriptionHelper.cs' = 15
            'Frame/CsharpPrj/Operation/FrontEndDriven/Support/Utils/PropertyApplier.cs' = 4
            'Frame/CsharpPrj/Operation/FrontEndDriven/Support/Utils/SplitterMath.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Support/Utils/UiDispatcherCore.cs' = 4
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/State/Projection/ScopeLifecycleAdapter.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/State/StateServiceCollection.cs' = 4
            'Frame/CsharpPrj/Operation/FrontEndDriven/Support/Catalog/UiCatalogLibrary.cs' = 3
            'Frame/CsharpPrj/Operation/FrontEndDriven/Support/Registration/UiCommandLibrary.cs' = 1
            'Frame/CsharpPrj/Operation/FrontEndDriven/Support/Validation/Validators/StyleValidator.cs' = 1
            'Frame/CsharpPrj/Operation/WorkFlowMethod/WorkflowExecution/WorkflowMethodExecutionWorkflow.cs' = 2
        }
        Origin = 'Debt'
        DueWhen = 'CW-07 平台类型面归零（边界外改为端口抽象）后逐项销账'
    }
}
