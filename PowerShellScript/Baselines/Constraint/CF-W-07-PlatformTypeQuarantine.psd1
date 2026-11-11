@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-07-PlatformTypeQuarantine'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-07-PlatformTypeQuarantine.ps1'

    # 语义键登记（path-key-v1）：FileCounts 的键 = ns:<Namespace>/<File>.cs，
    # 由 Constraint\PathKeys.psm1 解析成当前物理路径；目录移动不再逐条改基线。
    PathKeys = @{
        Version = 'path-key-v1'
        Ledger  = 'Constraint/_pathkey-ledger.json'
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 销账（显式、可计数、可审）。
    # 规则：销账后原路径不得复活；重新出现或重新登记 ⇒ exit 2。
    WriteOffs = @{
        Value  = @(
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/Ports.cs'; Kind = 'GONE'; Gate = 'CF-W-07-PlatformTypeQuarantine'; Date = '2026-11-11'; Reason = '聚合文件已拆分为 Hosting/Ports/{CsgEntryPoint,EcsInputPort,WinFormsOutputPort}.cs；原 6 处按实测重锚为 2/1/6（合计 9，净增 3 为拆分引入的新增平台类型点，已显式登记）' }
        )
        Origin = 'Verdict'
        DueWhen = '条目消失时必须在此登记 OriginalPath/Kind/Gate/Date/Reason'
    }

    ScanFiles = @{ Value = 357; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：平台隔离边界之外的平台类型出现点（含 using 与 Control 类型引用）。
    FileCounts = @{
        Value = @{
            'ns:FrontEndDriven.Shared/ControlTypeRegistry.cs' = 3
            'ns:FrontEndDriven.ECS/ControlStaticDataApplier.cs' = 2
            'ns:FrontEndDriven.LoadRender/ConfigLoadRenderService.cs' = 2
            # Hosting/Ports.cs 已拆分为 Hosting/Ports/{CsgEntryPoint,EcsInputPort,WinFormsOutputPort}.cs（逐文件实测 2/1/6）。
            # 拆分前聚合键 = 6，拆分后合计 9：净增 3 为拆分引入的新增平台类型点，在此显式登记（非静默增长），待 FrontEndDriven 线确认。
            'ns:Ports/CsgEntryPoint.cs' = 2
            'ns:Ports/EcsInputPort.cs' = 1
            'ns:Ports/WinFormsOutputPort.cs' = 6
            'ns:FrontEndDriven.State.Projection/ScopeLifecycleAdapter.cs' = 1
            'ns:FrontEndDriven.State/StateServiceCollection.cs' = 4
            'ns:FrontEndDriven.Services/WinFormsUIDispatcher.cs' = 4
            'ns:FrontEndDriven.ControlRender.Commands/LayoutInspectSystem.cs' = 13
            'ns:FrontEndDriven.ControlInteraction.EventBinding/EcsEventBus.cs' = 1
            'ns:FrontEndDriven.ECS.Systems/EventBindingSystem.cs' = 3
            'ns:FrontEndDriven.ControlInteraction.EventBinding/InputCapturePort.cs' = 5
            'ns:FrontEndDriven.Shared/EventSubscriptionHelper.cs' = 15
            'ns:FrontEndDriven.Container/EcsConfigContainer.cs' = 1
            'ns:FrontEndDriven.ControlInteraction.State/EcsStateAccessor.cs' = 2
            'ns:FrontEndDriven.Gate/EcsGate.cs' = 3
            'ns:FrontEndDriven.Gate/EcsOperation.cs' = 2
            'ns:FrontEndDriven.HtmlViewerBridge/ObservedHtmlChannel.cs' = 1
            'ns:FrontEndDriven.ControlRender.Layout/ContainerBasisResolver.cs' = 1
            'ns:FrontEndDriven.ControlRender.Layout/LayoutProjector.cs' = 2
            'ns:FrontEndDriven.ControlRender.Layout/LayoutQuery.cs' = 3
            'ns:FrontEndDriven.ControlRender.Layout/LayoutSubsystem.cs' = 9
            'ns:FrontEndDriven.Pipeline/RenderPipelineComposition.cs' = 1
            'ns:FrontEndDriven.Pipeline/RenderPipelineStages.cs' = 4
            'ns:FrontEndDriven.Pipeline/RenderStageRunner.cs' = 2
            'ns:FrontEndDriven.ECS.Systems/HostBasisSystem.cs' = 5
            'ns:FrontEndDriven.ECS.Systems/LayoutSystem.cs' = 1
            'ns:FrontEndDriven.ECS.Systems/TabContentReflowSystem.cs' = 6
            'ns:FrontEndDriven/UiCatalogLibrary.cs' = 3
            'ns:FrontEndDriven/UiCommandLibrary.cs' = 1
            'ns:FrontEndDriven.Shared.Utils/PropertyApplier.cs' = 4
            'ns:FrontEndDriven.Shared.Utils/SplitterMath.cs' = 1
            'ns:FrontEndDriven.Shared.Utils/UiDispatcherCore.cs' = 4
            'ns:FrontEndDriven.Validation.Validators/StyleValidator.cs' = 1
            'ns:WorkFlowMethod.Execution/WorkflowMethodExecutionWorkflow.cs' = 2
        }
        Origin = 'Debt'
        DueWhen = 'CW-07 平台类型面归零（边界外改为端口抽象）后逐项销账'
        Sum = 121
    }
}
