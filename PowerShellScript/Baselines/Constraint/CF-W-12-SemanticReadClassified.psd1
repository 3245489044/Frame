@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-12-SemanticReadClassified'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-12-SemanticReadClassified.ps1'

    # 语义键登记（path-key-v1）：FileCounts 的键 = ns:<Namespace>/<File>.cs（无法取 namespace 的用 mod:），
    # 由 Constraint\PathKeys.psm1 解析成当前物理路径；目录移动不再逐条改基线。
    PathKeys = @{
        Version = 'path-key-v1'
        Ledger  = 'Constraint/_pathkey-ledger.json'
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 显式销账（结构化，可计数、可审）：原注释中的 6 条死键在此登记，注释保留作背景。
    # 规则：销账后原路径不得复活；重新出现或重新登记 ⇒ exit 2。
    WriteOffs = @{
        Value  = @(
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/HtmlViewerBridge/Projection/AttachProjector.cs'; Kind = 'DEPRECATED_ONLY'; Gate = 'CF-W-12-SemanticReadClassified'; Date = '2026-11-11'; Reason = '仅存在于 Rendering/Html/Projection/_deprecated（csproj 排除、不参与编译）；原登记路径在 HEAD 从未存在' }
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/HtmlViewerBridge/Projection/RowModels.cs'; Kind = 'DEPRECATED_ONLY'; Gate = 'CF-W-12-SemanticReadClassified'; Date = '2026-11-11'; Reason = '仅存在于 Rendering/Html/Projection/_deprecated（csproj 排除、不参与编译）；原登记路径在 HEAD 从未存在' }
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/HtmlViewerBridge/Projection/HeadBandProjector.cs'; Kind = 'GONE'; Gate = 'CF-W-12-SemanticReadClassified'; Date = '2026-11-11'; Reason = '目录归并后工作树内无实体，登记项已失效' }
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/HtmlViewerBridge/Projection/OperationProjector.cs'; Kind = 'GONE'; Gate = 'CF-W-12-SemanticReadClassified'; Date = '2026-11-11'; Reason = '目录归并后工作树内无实体，登记项已失效' }
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/HtmlViewerBridge/Projection/RoundSectionProjector.cs'; Kind = 'GONE'; Gate = 'CF-W-12-SemanticReadClassified'; Date = '2026-11-11'; Reason = '目录归并后工作树内无实体，登记项已失效' }
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/WinForms/Paint/SkinPaintEngine.cs'; Kind = 'GONE'; Gate = 'CF-W-12-SemanticReadClassified'; Date = '2026-11-11'; Reason = '目录归并后工作树内无实体，登记项已失效' }
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/Ports.cs'; Kind = 'GONE'; Gate = 'CF-W-12-SemanticReadClassified'; Date = '2026-11-11'; Reason = '聚合文件已拆分为 Hosting/Ports/{CsgEntryPoint,EcsInputPort,WinFormsOutputPort}.cs；原 84 处按实测重锚为 38/13/46（合计 97，净增 13 为拆分引入的新增读点，已显式登记）' }
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/Contracts/Schema/ContractValidator.cs'; Kind = 'GONE'; Gate = 'CF-W-12-SemanticReadClassified'; Date = '2026-11-11'; Reason = '整类删除（工作树内无同名后继文件，无 ContractValidator* 文件）；原 15 处随之消失' }
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/ControlLookup/SplitterPanelRegistry.cs'; Kind = 'GONE'; Gate = 'CF-W-12-SemanticReadClassified'; Date = '2026-11-11'; Reason = '整类删除（余量归入 SplitterPanelHelper.cs，后者已在基线内 3 处）；原 1 处随之消失' }
        )
        Origin  = 'Verdict'
        DueWhen = 'CF-W-12 语义读取收归 Adapter 后重裁；新增销账项须先确认原路径无实体（GONE/DEPRECATED_ONLY 可判）'
    }

    ScanFiles = @{ Value = 390; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：实现侧（非 Adapter）配置语义字段读取点。
    FileCounts = @{
        Value = @{
            'ns:FrontEndDriven.Catalog/TemplateCatalogSource.cs' = 11
            'ns:FrontEndDriven.Implementation/CompositeValueWriter.cs' = 7
            'ns:FrontEndDriven.ControlInteraction.EventBinding/EcsEventBus.cs' = 74
            'ns:FrontEndDriven.ECS.Systems/EventBindingSystem.cs' = 9
            'ns:FrontEndDriven.ControlInteraction.EventBinding/InputCapturePort.cs' = 9
            'ns:FrontEndDriven.ControlInteraction.Interaction/InteractionEntityRegistrar.cs' = 23
            'ns:FrontEndDriven.ControlInteraction.State/EcsStateAccessor.cs' = 6
            'ns:FrontEndDriven.Container/EcsConfigContainer.cs' = 8
            'ns:FrontEndDriven.ControlLookup/EntityQueryService.cs' = 8
            'ns:FrontEndDriven.ControlLookup/ScopeContext.cs' = 2
            'ns:FrontEndDriven.ControlRender.Commands/LayoutInspectSystem.cs' = 47
            'ns:FrontEndDriven.ECS.Components/ContainerSizeComponent.cs' = 1
            'ns:FrontEndDriven.ECS.Components/ControlInfoComponent.cs' = 1
            'ns:FrontEndDriven.ECS.Components/ControlValueComponent.cs' = 1
            'ns:FrontEndDriven.ECS.Components/HostBasisComponent.cs' = 1
            'ns:FrontEndDriven.ECS.Components/InteractionDomainComponent.cs' = 1
            'ns:FrontEndDriven.ECS.Components/PendingSplitterSubscriptionComponent.cs' = 1
            'ns:FrontEndDriven.ECS.Components/PipelineStateComponents.cs' = 1
            'ns:FrontEndDriven.ECS.Components/ScopeComponent.cs' = 1
            'ns:FrontEndDriven.ECS.Components/VisibilitySemanticsComponent.cs' = 1
            'ns:FrontEndDriven.ECS.Creation/ConfigDrivenControlFactory.cs' = 69
            'ns:FrontEndDriven.ECS.Systems/ControlCreateSystem.cs' = 5
            'ns:FrontEndDriven.ECS/ControlStaticDataApplier.cs' = 30
            'ns:FrontEndDriven.ECS/ControlStrategyRegistry.cs' = 1
            'ns:FrontEndDriven.ControlRender.Diagnostics/LayoutConvergenceReport.cs' = 9
            'ns:FrontEndDriven.ControlRender.Layout/ContainerBasisResolver.cs' = 6
            'ns:FrontEndDriven.ControlRender.Layout/EcsParentOrigin.cs' = 4
            'ns:FrontEndDriven.ControlRender.Layout/GeometrySnapshot.cs' = 2
            'ns:FrontEndDriven.ControlRender.Layout/LayoutConvergencePolicy.cs' = 2
            'ns:FrontEndDriven.ControlRender.Layout/LayoutProjector.cs' = 6
            'ns:FrontEndDriven.ControlRender.Layout/LayoutQuery.cs' = 5
            'ns:FrontEndDriven.ControlRender.Layout/LayoutScheduler.cs' = 2
            'ns:FrontEndDriven.ControlRender.Layout/LayoutSubsystem.cs' = 11
            'ns:FrontEndDriven.ECS.Systems/StyleSystem.cs' = 2
            'ns:FrontEndDriven.ECS.Systems/HostBasisSystem.cs' = 10
            'ns:FrontEndDriven.ECS.Systems/LayoutSystem.cs' = 7
            'ns:FrontEndDriven.ECS.Systems/SplitContainerSystem.cs' = 4
            'ns:FrontEndDriven.ECS.Systems/TabContentReflowSystem.cs' = 3
            'ns:FrontEndDriven.Diagnostics/FrontEndDrivenEventBindingLogger.cs' = 8
            'ns:FrontEndDriven.Gate/EcsGate.cs' = 12
            'ns:FrontEndDriven.HtmlHosting/HtmlAttachmentCoordinator.cs' = 3
            'ns:FrontEndDriven.HtmlHosting/HtmlBridgeAssembly.cs' = 6
            'ns:FrontEndDriven.HtmlHosting/HtmlBridgeLibrary.cs' = 7
            'ns:FrontEndDriven.HtmlHosting/HtmlInteractionAdapter.cs' = 5
            'ns:FrontEndDriven.HtmlHosting/HtmlUiHost.cs' = 1
            'ns:FrontEndDriven.HtmlHosting/HtmlUiHostAccess.cs' = 1
            'ns:FrontEndDriven.HtmlHosting/HtmlUiHostSlot.cs' = 2
            'ns:FrontEndDriven.HtmlHosting/RefreshPublisherHost.cs' = 4
            'ns:FrontEndDriven.HtmlViewerBridge/HtmlStreamRenderer.cs' = 1
            # ── 销账记录（2026-11-11，FrontEndDriven 目录归并）────────────────────────
            # 删 5 条死键：这些路径在 HEAD 中从未存在（归并前原指向
            # HtmlViewerBridge/Projection/），实体验证失败。实际文件只存在于
            #   Rendering/Html/Projection/_deprecated/{AttachProjector.cs, RowModels.cs}
            # 其余 3 个（HeadBandProjector/OperationProjector/RoundSectionProjector）无实体。
            # 不重指 _deprecated：该目录在 csproj 中被排除、不参与编译；
            # 判不参与编译的代码无意义，且会制造“债在减少”的假象。
            # 原指向与计数：
            #   HtmlViewerBridge/Projection/AttachProjector.cs       = 4
            #   HtmlViewerBridge/Projection/HeadBandProjector.cs     = 3
            #   HtmlViewerBridge/Projection/OperationProjector.cs    = 4
            #   HtmlViewerBridge/Projection/RoundSectionProjector.cs = 5
            #   HtmlViewerBridge/Projection/RowModels.cs             = 3
            'ns:FrontEndDriven.HtmlViewerBridge.Surface/CssSurfaceProjector.cs' = 6
            'ns:FrontEndDriven.HtmlViewerBridge.Surface/HtmlSurfaceBackend.cs' = 8
            'ns:FrontEndDriven.HtmlViewerBridge.Surface/SurfaceFragmentPlanner.cs' = 1
            'ns:FrontEndDriven.Registration/ControlServiceCollection.cs' = 3
            'ns:FrontEndDriven.Initial.RenderPipeline/FunctionExecutedRenderBridge.cs' = 1
            'ns:FrontEndDriven.Pipeline/PipelineCompositionFactory.cs' = 11
            'ns:FrontEndDriven.Pipeline/RenderPipelineComposition.cs' = 6
            'ns:FrontEndDriven.Pipeline/RenderPipelineStages.cs' = 40
            'ns:FrontEndDriven.Pipeline/RenderRequestQueue.cs' = 2
            'ns:FrontEndDriven.Pipeline/RenderStageRunner.cs' = 19
            'ns:FrontEndDriven.Pipeline/RenderValidationStage.cs' = 1
            'ns:FrontEndDriven.Lifecycle/ConfigurationLifecycleManager.cs' = 11
            'ns:FrontEndDriven.Eventing/EventPlatform.cs' = 2
            'ns:FrontEndDriven.Lifecycle/InitCommandExecutor.cs' = 8
            'ns:FrontEndDriven.Lifecycle/InitCommandGate.cs' = 2
            'ns:FrontEndDriven.Lifecycle/LifecycleHookExecutor.cs' = 1
            'ns:FrontEndDriven.Protocol/UIProtocol.cs' = 1
            'ns:FrontEndDriven.LoadRender/ConfigLoadRenderService.cs' = 2
            'ns:FrontEndDriven.LoadRender/IRenderTargetRouter.cs' = 5
            # Hosting/Ports.cs 已拆分为 Hosting/Ports/{CsgEntryPoint,EcsInputPort,WinFormsOutputPort}.cs（逐文件实测 38/13/46）。
            # 拆分前聚合键 = 84，拆分后合计 97：净增 13 为拆分引入的新增语义读点，在此显式登记，待 FrontEndDriven 线确认。
            'ns:Ports/CsgEntryPoint.cs' = 38
            'ns:Ports/EcsInputPort.cs' = 13
            'ns:Ports/WinFormsOutputPort.cs' = 46
            'ns:FrontEndDriven.ProductionConsole/ArtifactSpec.cs' = 1
            'ns:FrontEndDriven.ProductionConsole.Assistant/ParameterAssistant.cs' = 7
            'ns:FrontEndDriven.ProductionConsole.Console/ConsoleCommandRouter.cs' = 33
            'ns:FrontEndDriven.ProductionConsole.Console/ConsoleHtmlKit.cs' = 19
            'ns:FrontEndDriven.ProductionConsole.Console/ConsoleTemplateSet.cs' = 4
            'ns:FrontEndDriven.ProductionConsole.Runtime/ContainerStore.cs' = 1
            'ns:FrontEndDriven.ProductionConsole.Runtime/JobRegistry.cs' = 4
            'ns:FrontEndDriven.Rendering/TaskPoolMarkdownRenderer.cs' = 2
            'ns:FrontEndDriven.Shared.Catalog/FileCatalogService.cs' = 4
            'ns:FrontEndDriven.Shared/ConfigRole.cs' = 29
            'ns:FrontEndDriven.Shared/ControlConfigTarget.cs' = 27
            'ns:FrontEndDriven.Shared/ControlTypeRegistry.cs' = 1
            'ns:FrontEndDriven.Shared/EventBindingFormatter.cs' = 1
            'ns:FrontEndDriven.Shared/EventHelper.cs' = 1
            'ns:FrontEndDriven.Shared/EventSubscriptionHelper.cs' = 4
            'ns:FrontEndDriven.Shared/LoadedConfigInfo.cs' = 2
            'ns:FrontEndDriven.Shared/SplitterPanelHelper.cs' = 3
            'ns:FrontEndDriven.Shared.Utils/PathManager.cs' = 0
            'ns:FrontEndDriven.Shared.Utils/PropertyApplier.cs' = 6
            'ns:FrontEndDriven.State.Projection/BootHostBindingRegistrar.cs' = 25
            'ns:FrontEndDriven.State.Projection/ScopeLifecycleAdapter.cs' = 12
            'ns:FrontEndDriven.State.Projection/StateCenterFactory.cs' = 1
            'ns:FrontEndDriven.State/StateServiceCollection.cs' = 1
            'ns:FrontEndDriven.Surface/HeadlessSurfaceBackend.cs' = 4
            'ns:FrontEndDriven.Surface/TextSurfaceBackend.cs' = 6
            'ns:FrontEndDriven/UiCatalogLibrary.cs' = 4
            'ns:FrontEndDriven/UiCommandLibrary.cs' = 1
            'ns:FrontEndDriven.Validation/EntityValidationEngine.cs' = 2
            'ns:FrontEndDriven.Validation/EntityValidationHelper.cs' = 5
            'ns:FrontEndDriven.Validation/EntityValidationRule.cs' = 3
            'ns:FrontEndDriven.Validation/RenderHostCycleGuard.cs' = 11
            'ns:FrontEndDriven.Validation/ValidationService.cs' = 2
            'ns:FrontEndDriven.Validation.Validators/ComponentCompletenessValidator.cs' = 3
            'ns:FrontEndDriven.Validation.Validators/EventBindingValidator.cs' = 14
            'ns:FrontEndDriven.Validation.Validators/LayoutValidator.cs' = 3
            'ns:FrontEndDriven.Validation.Validators/StyleValidator.cs' = 2
            'ns:FrontEndDriven.WinForms.Adapter/ContainerAccessPortAdapter.cs' = 1
            'ns:FrontEndDriven.WinForms.Adapter/WinFormsControlAdapter.cs' = 17
            'ns:FrontEndDriven.WinForms.Adapter/WinFormsElementNode.cs' = 7
            'ns:FrontEndDriven.WinForms.Adapter/WinFormsUIAdapter.cs' = 2
            'ns:FrontEndDriven.WinForms.Applier.Projection/TabPageProjector.cs' = 2
            'ns:FrontEndDriven.WinForms.Applier/WinFormApplier.cs' = 44
            'ns:FrontEndDriven.WinForms.Applier/WinFormSnapshot.cs' = 4
            'ns:FrontEndDriven.WinForms.Container/ContainerControl.cs' = 1
            'ns:FrontEndDriven.Container/ContainerRegistry.cs' = 9
            'ns:FrontEndDriven.Container/ControlIndexRegistry.cs' = 2
            'ns:FrontEndDriven.Container/HostMountService.cs' = 23
            'ns:FrontEndDriven.Finder/ControlFinder.cs' = 9
            'ns:FrontEndDriven.Finder/ControlIndex.cs' = 13
            'ns:FrontEndDriven.Implementation/ControlRegistryAwareFinder.cs' = 9
            'ns:FrontEndDriven.WinForms.Paint/SkinAppearanceInstaller.cs' = 2
            'ns:FrontEndDriven.WinForms.Paint/SkinDecorator.cs' = 9
            'ns:FrontEndDriven.WinForms.Paint/SkinDoubleBuffer.cs' = 2
            # 销账记录：同批删除 SkinPaintEngine.cs 死键（原指向
            # WinForms/Paint/SkinPaintEngine.cs = 2，HEAD 中从未存在）；理由见上方 Projection 段。
            'ns:FrontEndDriven.WinForms.Projector/WinFormsSurfaceBackend.cs' = 8
            'ns:FrontEndDriven.ECS.Services/EntityTreeService.cs' = 3
            'ns:FrontEndDriven.Implementation/WinFormsControlValueWriter.cs' = 3
            'ns:WorkFlowMethod.CSG.Adapters/GraphSnapshotGraphAdapter.cs' = 1
            'ns:WorkFlowMethod.CSG.Adapters/PipelineContextConfigAdapter.cs' = 8
            'ns:WorkFlowMethod.CSG.Adapters/PipelineContextStateMachineAdapter.cs' = 8
            'ns:WorkFlowMethod.CSG/CsgIntegrationService.cs' = 22
            'ns:WorkFlowMethod.CallFrame.Core/CallFrameService.cs' = 9
            'ns:WorkFlowMethod.Orchestration.Context.Models/WorkflowContextParams.cs' = 1
            'ns:WorkFlowMethod.Orchestration.Context.Runtime/WorkflowRuntimeContext.cs' = 4
            'mod:WorkFlowMethod/GlobalUsings.cs' = 1
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ChainComposerFactory.cs' = 2
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ConfigDeduplicationProcessor.cs' = 1
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ConfigRelationHandler.cs' = 41
            'ns:WorkFlowMethod.GraphFramework.Deduplication/DeduplicationConfig.cs' = 1
            'ns:WorkFlowMethod.GraphFramework.Directives/GraphUpdateDirective.cs' = 2
            'ns:WorkFlowMethod.GraphFramework.Services/NodeChainDocuments.cs' = 10
            'ns:WorkFlowMethod.GraphFramework.Services/NodeChainService.cs' = 2
            'ns:WorkFlowMethod.Infrastructure/ExecutionContext.cs' = 2
            'ns:WorkFlowMethod.KeySpace.Adapters/WorkflowKeySpaceDefaults.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Adapters/NodeExtractorAdapter.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Execution/NodeExecutionStage.cs' = 3
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Execution/NodeExecutionStepSkeleton.cs' = 3
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Execution/NodePortContractRegistry.cs' = 7
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Execution/NodeResultExtractor.cs' = 2
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Graph/NodeDirectivePlanAdapter.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess.KeyMapping/KeyProcessor.cs' = 16
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Lifecycle/NodeMetricsStage.cs' = 1
            'ns:WorkFlowMethod.Skeletons.NodeProcess/NodeConfigFactory.cs' = 69
            'ns:WorkFlowMethod.Skeletons.NodeProcess/NodeProcessPipelineBuilder.cs' = 5
            'ns:WorkFlowMethod.Skeletons.NodeProcess.ReferenceRegistration/NodeReferenceFields.cs' = 4
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Wiring/WorkflowWiringCatalogBuilder.cs' = 23
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Wiring/WorkflowWiringHost.cs' = 2
            'ns:WorkFlowMethod.Orchestration.ModuleCreation/ModuleCreationServices.cs' = 7
            'ns:WorkFlowMethod.Orchestration.State/StageBridge.cs' = 7
            'ns:WorkFlowMethod.Output/OutputPipelineBuilder.cs' = 2
            'ns:WorkFlowMethod.Output/OutputPipelineRunner.cs' = 2
            'ns:WorkFlowMethod.Output/OutputWriteContext.cs' = 1
            'ns:WorkFlowMethod.Output.Stages/OutputStageBase.cs' = 3
            'ns:WorkFlowMethod.Output.Stages/OutputWriteStage.cs' = 2
            'ns:WorkFlowMethod.Output.Stages/RollbackStage.cs' = 3
            'ns:WorkFlowMethod.Output.Stages/SnapshotStage.cs' = 3
            'ns:WorkFlowMethod.Output.Strategies/ListWriteStrategy.cs' = 1
            'ns:WorkFlowMethod.Output.Strategies/SelectedItemReadStrategy.cs' = 1
            'ns:WorkFlowMethod.Output.Strategies/TextReadStrategy.cs' = 1
            'ns:WorkFlowMethod.Output.Strategies/TextWriteStrategy.cs' = 3
            'ns:WorkFlowMethod.Output/StrategyResolver.cs' = 6
            'ns:WorkFlowMethod.Parameters.Abstractions/IParameterConfigProvider.cs' = 1
            'ns:WorkFlowMethod.Parameters.Abstractions/IParameterContextFactory.cs' = 1
            'ns:WorkFlowMethod.Parameters.Abstractions/IParameterKeyMapper.cs' = 1
            'ns:WorkFlowMethod.Parameters.Abstractions/IParameterTypeConverter.cs' = 1
            'ns:WorkFlowMethod.Parameters.Abstractions/IParameterValueResolver.cs' = 1
            'ns:WorkFlowMethod.Parameters/ParameterConfigProvider.cs' = 16
            'ns:WorkFlowMethod.Parameters/ParameterContextFactory.cs' = 6
            'ns:WorkFlowMethod.Parameters/ParameterKeyMapper.cs' = 2
            'ns:WorkFlowMethod.Parameters/ParameterTypeConverter.cs' = 6
            'ns:WorkFlowMethod.Parameters/ParameterValueResolver.cs' = 15
            'ns:WorkFlowMethod.Parameters/ServiceCollectionExtensions.cs' = 2
            'ns:WorkFlowMethod.Orchestration.Content/NodeIdentityGenerator.cs' = 1
            'ns:WorkFlowMethod.Orchestration.Content/WorkflowTools.cs' = 4
            'ns:WorkFlowMethod.Orchestration.Content/WorkflowMediator.cs' = 13
            'ns:WorkFlowMethod.Orchestration.Content/WorkflowRegistrar.cs' = 4
            'ns:WorkflowExecution.Execution/FuncCallDispatch.cs' = 8
            'ns:WorkflowExecution.Execution/FuncCallRun.cs' = 7
            'mod:WorkFlowMethod/Core/WorkflowExecution/Execution/WorkflowBuilder.cs' = 7
            'ns:WorkFlowMethod.FunctionExecutionFramework.Core/DefaultWorkflowRegistry.cs' = 2
            'ns:WorkFlowMethod.FunctionExecutionFramework/FunctionExecutionFramework.cs' = 2
            'ns:WorkFlowMethod.FunctionExecutionFramework/FunctionExecutionFrameworkExtensions.cs' = 4
            'ns:WorkFlowMethod.Orchestration.Context.Execution/INodeExecutor.cs' = 8
            'ns:WorkFlowMethod.Orchestration.Context.Execution/INodeExecutorFactory.cs' = 1
            'ns:WorkFlowMethod.Execution/WorkflowMethodExecutionWorkflow.cs' = 9
            'ns:WorkFlowMethod.Usage/WorkflowMethodExecutionService.cs' = 35
            'ns:WorkFlowMethod.Usage/WorkflowMethodUseage.cs' = 6
            'ns:WorkflowExecution.Pipeline/CentralPipeline.cs' = 1
            # PipelineBase.cs 随 WorkFlowPipeline 归并到 Core/WorkFlowPipeline/Pipeline/，namespace 由 CommandFramework.Execution 改为 WorkflowExecution.Pipeline（计数不变 = 9）。
            'ns:WorkflowExecution.Pipeline/PipelineBase.cs' = 9
            'ns:WorkflowExecution.Pipeline/PipelineSession.cs' = 18
            'ns:WorkflowExecution.Pipeline/WorkflowContext.cs' = 1
            'ns:WorkFlowMethod.Skeletons/PipelineBuilder.cs' = 1
            'ns:WorkFlowMethod.WorkFlowPipeline/PipelineContextAccessor.cs' = 3
        }
        Origin = 'Debt'
        DueWhen = 'CW-12 语义读取收归 Adapter 后逐项销账'
        Sum = 1577
    }
}

