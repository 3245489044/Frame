@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-09-NoStaticMutableState'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-09-NoStaticMutableState.ps1'

    PathKeys = @{
        Version = 'path-key-v1'
        Ledger  = 'Constraint/_pathkey-ledger.json'
        Origin  = 'Derived'
        DueWhen = ''
    }

    ScanFiles = @{ Value = 357; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：实现侧静态可变字段/自动属性/静态单例引用。
    FileCounts = @{
        Value = @{
            'ns:FrontEndDriven.ControlRender.Layout/LayoutProjector.cs' = 1
            'ns:FrontEndDriven.HtmlHosting/HtmlHostingLabels.cs' = 1
            'ns:FrontEndDriven.HtmlHosting/HtmlInteractionRoutePolicy.cs' = 1
            'ns:FrontEndDriven.HtmlHosting/HtmlUiHost.cs' = 1
            'ns:FrontEndDriven.Registration/ControlServiceCollection.cs' = 1
            'ns:FrontEndDriven.Lifecycle/InitCommandGate.cs' = 2
            'ns:FrontEndDriven.ProductionConsole.Assistant/NullJsonProposalSource.cs' = 3
            'ns:FrontEndDriven.Shared/ControlTypeRegistry.cs' = 3
            'ns:FrontEndDriven.Shared.Utils/EntityIdCache.cs' = 1
            # 已还清：2026-11-11 实测 0 处（保持键在册，避免「悄悄删键」需销账的动作）。
            'ns:FrontEndDriven.Shared.Utils/PathManager.cs' = 0
            'ns:FrontEndDriven.State.Projection/InvocationNameSpaceProbes.cs' = 1
            'ns:FrontEndDriven.State.Projection/StateCenterFactory.cs' = 1
            'ns:FrontEndDriven.State/StateServiceCollection.cs' = 1
            'ns:FrontEndDriven/UiCatalogLibrary.cs' = 1
            'ns:FrontEndDriven/UiCommandLibrary.cs' = 1
            'ns:FrontEndDriven.WinForms.Paint/CarrierActivityClock.cs' = 12
            'ns:FrontEndDriven.WinForms.Paint/SkinDecorator.cs' = 8
            'ns:FrontEndDriven.WinForms.Paint/SkinPixelProbe.cs' = 1
            'ns:FrontEndDriven.WinForms.Paint/SurfaceAmbient.cs' = 1
            'ns:FrontEndDriven.WinForms.Paint/SurfaceAppearanceSwitch.cs' = 2
            'ns:FrontEndDriven.WinForms.Paint/SurfaceLightPump.cs' = 13
            'ns:FrontEndDriven.WinForms.Paint/SurfaceQualitySettings.cs' = 1
            'ns:FrontEndDriven.WinForms.Paint/SurfaceRefreshHost.cs' = 11
            'ns:FrontEndDriven.WinForms.Paint/SurfaceWindowBackdropSource.cs' = 9
            'ns:FrontEndDriven.WinForms.Paint/WinFormsLightSource.cs' = 1
            'ns:FrontEndDriven.WinForms.Paint/WinFormsPointerSource.cs' = 1
            'ns:FrontEndDriven.WinForms.Paint/WinFormsSurfacePorts.cs' = 12
            'ns:WorkFlowMethod.CallFrame.Core/CallFrameService.cs' = 1
            'ns:WorkFlowMethod.GraphFramework.Services/NodeChainDocuments.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Execution/NodePortContractRegistry.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess.KeyMapping/KeyHierarchyFormat.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess.KeyMapping/KeyProcessor.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess/NodeConfigFactory.cs' = 1
            'ns:WorkFlowMethod.FunctionExecutionFramework.Core/DefaultWorkflowRegistry.cs' = 1
            'ns:WorkFlowMethod.Usage/WorkflowMethodUseage.cs' = 4
        }
        Origin = 'Debt'
        DueWhen = 'CW-09 静态可变状态归零（改为实例状态/构造注入）后逐项销账'
        Sum = 102
    }
}
