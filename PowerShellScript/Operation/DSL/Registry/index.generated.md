# 门禁索引（生成产物，禁手改）

> 由 `Operation\DSL\Tooling\Build-GateIndex.ps1` 从 `Operation\DSL\Registry\GateManifests.psd1` 的 `Domain` / `Family` / `Form` 字段编译生成。
> 新增/改域/改名后重跑生成器（幂等）；守卫 = `Operation\DSL\Meta\Check-GateTaxonomy.ps1`。

<!-- PROTO_AUTO:gateIndex:BEGIN -->

## Agent（204 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `ActorBindingSingleWriter` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-ActorBindingSingleWriter.ps1` |
| `ActorInvocationSingleSource` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-ActorInvocationSingleSource.ps1` |
| `ActorObservationEmptyReason` | fast | 0 | Observability | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Observability\Check-ActorObservationEmptyReason.ps1` |
| `ActorObservationSurface` | fast | 0 | Observability | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Observability\Check-ActorObservationSurface.ps1` |
| `AgentBuildPoint` | full | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-AgentBuildPoint.ps1` |
| `AgentDataSeparation` | full | 0 | Boundary | Consistency | `Frame\PowerShellScript\Operation\DSL\Agent\Boundary\Check-AgentDataSeparation.ps1` |
| `AgentDecisionCoreBoundary` | full | 0 | Boundary | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Boundary\Check-AgentDecisionCoreBoundary.ps1` |
| `AgentDefaultDispatch` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-AgentDefaultDispatch.ps1` |
| `AgentLayerBoundary` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Boundary\Check-AgentLayerBoundary.ps1` |
| `AgentModulesFrameworkLayout` | fast | 0 | Boundary | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Boundary\Check-AgentModulesFrameworkLayout.ps1` |
| `AgentProcessSurface` | full | 0 | Contract | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-AgentProcessSurface.ps1` |
| `AgentRuntimeSlots` | full | 0 | Runtime | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-AgentRuntimeSlots.ps1` |
| `AgentRuntimeUIConfig` | full | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-AgentRuntimeUIConfig.ps1` |
| `AgentSpec` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-AgentSpec.ps1` |
| `AgentStorageIsolation` | fast | 0 | Boundary | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Boundary\Check-AgentStorageIsolation.ps1` |
| `AnswerIdentity` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-AnswerIdentity.ps1` |
| `CanonicalForm` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-CanonicalForm.ps1` |
| `CanonReplay` | fast | 0 | Meta | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Meta\Check-CanonReplay.ps1` |
| `CapsuleTimelineSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Agent\CapsuleTimelineSingle.gate.psd1` |
| `CarrierNeutral` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-CarrierNeutral.ps1` |
| `CircuitSemantics` | fast | 0 | Runtime | SingleSource | `Frame\PowerShellScript\Operation\DSL\Agent\Runtime\Check-CircuitSemantics.ps1` |
| `ConcurrencyLayering` | fast | 0 | Runtime | Closure | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-ConcurrencyLayering.ps1` |
| `ConcurrencyOptionsSingleSource` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-ConcurrencyOptionsSingleSource.ps1` |
| `ConfigRootSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Foundation\Check-ConfigRootSingleSource.ps1` |
| `ContextGeometryBoundary` | fast | 0 | Boundary | Boundary | `Frame\PowerShellScript\Operation\DSL\Agent\Boundary\Check-ContextGeometryBoundary.ps1` |
| `ContextGeometryConvergence` | fast | 0 | Runtime | SingleSource | `Frame\PowerShellScript\Operation\DSL\Agent\Runtime\Check-ContextGeometryConvergence.ps1` |
| `ContextGeometryPrefixPurity` | fast | 0 | Runtime | Boundary | `Frame\PowerShellScript\Operation\DSL\Agent\Runtime\Check-ContextGeometryPrefixPurity.ps1` |
| `ContextSnapshotSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Control\Check-ContextSnapshotSingle.ps1` |
| `ContractSingleSource` | fast | 0 | Runtime | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-ContractSingleSource.ps1` |
| `ControlSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Control\Check-ControlSingle.ps1` |
| `ConversationFrameCarrier` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Spec\Agent\ConversationFrameCarrier.gate.psd1` |
| `ConversationFrameIdentity` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Spec\Agent\ConversationFrameIdentity.gate.psd1` |
| `ConversationSingleSource` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ConversationSingleSource.ps1` |
| `CostGateReuse` | fast | 0 | Runtime | Closure | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-CostGateReuse.ps1` |
| `DataKindCoverage` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-DataKindCoverage.ps1` |
| `DbRenderPurity` | fast | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Spec\Agent\DbRenderPurity.gate.psd1` |
| `DbToolbarDictAlloc` | fast | 0 | Presentation | Ratchet | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-DbToolbarDictAlloc.ps1` |
| `DeadConfig` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-DeadConfig.ps1` |
| `DeclarationParity` | fast | 0 | Runtime | Drift | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-DeclarationParity.ps1` |
| `DeclaredLimitConsumer` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-DeclaredLimitConsumer.ps1` |
| `DelegateEntry` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-DelegateEntry.ps1` |
| `DetailReadWriteSamePort` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-DetailReadWriteSamePort.ps1` |
| `DiscardShadowing` | fast | 0 | Contract | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-DiscardShadowing.ps1` |
| `DomainResolveSingleEntry` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-DomainResolveSingleEntry.ps1` |
| `EchoConstants` | fast | 0 | Observability | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Observability\Check-EchoConstants.ps1` |
| `EffectiveModeSingleSource` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-EffectiveModeSingleSource.ps1` |
| `EntrySingleSource` | full | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-EntrySingleSource.ps1` |
| `ExecutionLaneGate` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-ExecutionLaneGate.ps1` |
| `FactProducerCoverage` | fast | 0 | Presentation | Drift | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-FactProducerCoverage.ps1` |
| `FallbackInventoryRate` | fast | 0 | Meta | Ratchet | `Frame\PowerShellScript\Operation\DSL\Agent\Meta\Check-FallbackInventoryRate.ps1` |
| `FlowConnectorSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-FlowConnectorSingle.ps1` |
| `FlowViewParity` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-FlowViewParity.ps1` |
| `FlowViewWiring` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-FlowViewWiring.ps1` |
| `FoldModeControl` | full | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-FoldModeControl.ps1` |
| `FoldSingleSource` | full | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-FoldSingleSource.ps1` |
| `FoldState` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-FoldState.ps1` |
| `FoundationLayering` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Foundation\Check-FoundationLayering.ps1` |
| `FoundationSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Foundation\Check-FoundationSingleSource.ps1` |
| `FrameFieldContract` | full | 0 | Declaration | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-FrameFieldContract.ps1` |
| `FrameIdentity` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-FrameIdentity.ps1` |
| `FrameInterpretationSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-FrameInterpretationSingle.ps1` |
| `FrameSchema` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-FrameSchema.ps1` |
| `GatherClosure` | fast | 0 | Runtime | Closure | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-GatherClosure.ps1` |
| `GatherDecl` | fast | 0 | Runtime | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-GatherDecl.ps1` |
| `GatherDiagnosticsSingleSource` | fast | 0 | Observability | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Observability\Check-GatherDiagnosticsSingleSource.ps1` |
| `GatherPoints` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-GatherPoints.ps1` |
| `GatherSingleReadPort` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Gather\Check-GatherSingleReadPort.ps1` |
| `GatherSpec` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-GatherSpec.ps1` |
| `GenerationLayout` | full | 0 | Meta | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Meta\Check-GenerationLayout.ps1` |
| `GenerationRebuildChain` | full | 0 | Meta | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Meta\Check-GenerationRebuildChain.ps1` |
| `GlassAcceptancePipeline` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-GlassAcceptancePipeline.ps1` |
| `HandoffSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Work\Check-HandoffSingle.ps1` |
| `HistoryAssemblySurface` | full | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-HistoryAssemblySurface.ps1` |
| `HostAccessNoRestate` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-HostAccessNoRestate.ps1` |
| `IdentityTemplatePrefix` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-IdentityTemplatePrefix.ps1` |
| `InlineEditGesture` | fast | 0 | Presentation | Closure | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-InlineEditGesture.ps1` |
| `IntentContract` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-IntentContract.ps1` |
| `IntentMappingNoLiteral` | fast | 0 | Contract | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-IntentMappingNoLiteral.ps1` |
| `IntentParity` | fast | 0 | Contract | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-IntentParity.ps1` |
| `IntentSupportsProjected` | fast | 0 | Contract | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-IntentSupportsProjected.ps1` |
| `InterpretationParity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-InterpretationParity.ps1` |
| `ItemLedgerSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Work\Check-ItemLedgerSingle.ps1` |
| `JsonSingleSource` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-JsonSingleSource.ps1` |
| `KeyspaceMirror` | fast | 0 | Contract | Drift | `Frame\PowerShellScript\Operation\DSL\Agent\Contract\Check-KeyspaceMirror.ps1` |
| `LaneCatalog` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-LaneCatalog.ps1` |
| `LevelRegistry` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-LevelRegistry.ps1` |
| `LlmControlContract` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Control\Check-LlmControlContract.ps1` |
| `LlmControlSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Control\Check-LlmControlSingle.ps1` |
| `LlmRoutingSurface` | full | 0 | Runtime | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-LlmRoutingSurface.ps1` |
| `LocInversion` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-LocInversion.ps1` |
| `LogicalRefDrift` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-LogicalRefDrift.ps1` |
| `McpSemantics` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-McpSemantics.ps1` |
| `MembershipReadSymmetry` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-MembershipReadSymmetry.ps1` |
| `MembershipSemanticsDeclared` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-MembershipSemanticsDeclared.ps1` |
| `NativeGlassFace` | full | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-NativeGlassFace.ps1` |
| `NoClearWrite` | fast | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Spec\Agent\NoClearWrite.gate.psd1` |
| `NodeChain` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-NodeChain.ps1` |
| `NodePromptBinding` | full | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-NodePromptBinding.ps1` |
| `NoNoneToken` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-NoNoneToken.ps1` |
| `ObservabilityFrameIdentity` | fast | 0 | Observability | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Observability\Check-ObservabilityFrameIdentity.ps1` |
| `ObservabilityPayloadSanity` | full | 0 | Observability | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ObservabilityPayloadSanity.ps1` |
| `OperationLayering` | fast | 0 | Boundary | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Boundary\Check-OperationLayering.ps1` |
| `OperationRowCarriesActor` | fast | 0 | Observability | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Observability\Check-OperationRowCarriesActor.ps1` |
| `PipelineFrameSingle` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Gather\Check-PipelineFrameSingle.ps1` |
| `PowerShellHostSingleSource` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-PowerShellHostSingleSource.ps1` |
| `PresentationContract` | fast | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-PresentationContract.ps1` |
| `PresentationVocabulary` | full | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-PresentationVocabulary.ps1` |
| `ProjectionKernelBoundary` | full | 0 | Boundary | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ProjectionKernelBoundary.ps1` |
| `ProjectionResultParity` | full | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ProjectionResultParity.ps1` |
| `ProjectionSingleHost` | full | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Spec\Agent\ProjectionSingleHost.gate.psd1` |
| `ProjectionStepLiveness` | full | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ProjectionStepLiveness.ps1` |
| `PromptCacheStability` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-PromptCacheStability.ps1` |
| `PromptManifestSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-PromptManifestSingleSource.ps1` |
| `PromptSegments` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-PromptSegments.ps1` |
| `PsSkillToolMap` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-PsSkillToolMap.ps1` |
| `PublicApiAdditive` | fast | 0 | Boundary | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Boundary\Check-PublicApiAdditive.ps1` |
| `ReadFactCoverage` | fast | 0 | Runtime | Drift | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-ReadFactCoverage.ps1` |
| `ReadinessSingleEntry` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-ReadinessSingleEntry.ps1` |
| `ReasonCodeClosure` | fast | 0 | Presentation | Closure | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ReasonCodeClosure.ps1` |
| `RecordDraftSingleSource` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-RecordDraftSingleSource.ps1` |
| `RecordSingleTextForm` | fast | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Spec\Agent\RecordSingleTextForm.gate.psd1` |
| `RefreshFrameworkBoundary` | full | 0 | Boundary | Boundary | `Frame\PowerShellScript\Operation\DSL\Agent\Boundary\Check-RefreshFrameworkBoundary.ps1` |
| `RegionEmptyOutlet` | fast | 0 | Presentation | — | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-RegionEmptyOutlet.ps1` |
| `RegionLayoutCoverage` | fast | 0 | Presentation | — | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-RegionLayoutCoverage.ps1` |
| `RegionProducerParity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Agent\RegionProducerParity.gate.psd1` |
| `RegionSingleLayer` | fast | 0 | Presentation | — | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-RegionSingleLayer.ps1` |
| `RegionTreeP6` | full | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-RegionTreeP6.ps1` |
| `RenderCoverage` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-RenderCoverage.ps1` |
| `RenderLiteralLabel` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-RenderLiteralLabel.ps1` |
| `RenderNoDomainBranch` | fast | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-RenderNoDomainBranch.ps1` |
| `RenderPurity` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-RenderPurity.ps1` |
| `ReorgSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Control\Check-ReorgSingle.ps1` |
| `ReplaySingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Work\Check-ReplaySingle.ps1` |
| `RoundFailureEnvelope` | fast | 0 | Observability | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Observability\Check-RoundFailureEnvelope.ps1` |
| `RoundShape` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-RoundShape.ps1` |
| `RowIdentityBareKey` | fast | 0 | Runtime | Ratchet | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-RowIdentityBareKey.ps1` |
| `SaveDispatchNoDomainSwitch` | fast | 0 | Runtime | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-SaveDispatchNoDomainSwitch.ps1` |
| `SendDeclarationCoverage` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-SendDeclarationCoverage.ps1` |
| `ShareMessagingBoundary` | fast | 0 | Boundary | Boundary | `Frame\PowerShellScript\Operation\DSL\Agent\Boundary\Check-ShareMessagingBoundary.ps1` |
| `SignalDeclaration` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-SignalDeclaration.ps1` |
| `SignalTraceSchema` | fast | 0 | Observability | Closure | `Environment\CentralTest\Tools\Gate\Agent\Observability\Check-SignalTraceSchema.ps1` |
| `SingleAnchor` | fast | 0 | Contract | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-SingleAnchor.ps1` |
| `StateMachineDefinition` | fast | 0 | Runtime | Declaration | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-StateMachineDefinition.ps1` |
| `StateMachineSingleWriter` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-StateMachineSingleWriter.ps1` |
| `StateMachineTerminalOrder` | fast | 0 | Runtime | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-StateMachineTerminalOrder.ps1` |
| `StateSnapshotContract` | fast | 0 | Runtime | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-StateSnapshotContract.ps1` |
| `StateVocabularySingleSource` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-StateVocabularySingleSource.ps1` |
| `SubprocessEncoding` | fast | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-SubprocessEncoding.ps1` |
| `SurfaceAssets` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-SurfaceAssets.ps1` |
| `SurfaceCoverage` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-SurfaceCoverage.ps1` |
| `SurfaceMappingCoverage` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-SurfaceMappingCoverage.ps1` |
| `SurfaceParity` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-SurfaceParity.ps1` |
| `SurfaceProgram` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-SurfaceProgram.ps1` |
| `SurfaceSourceSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-SurfaceSourceSingle.ps1` |
| `TaskConcurrencySemantics` | fast | 0 | Runtime | Closure | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-TaskConcurrencySemantics.ps1` |
| `TaskHistorySingleEntry` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-TaskHistorySingleEntry.ps1` |
| `TemplateAccessSingleEntry` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-TemplateAccessSingleEntry.ps1` |
| `ToolCallConvergence` | fast | 0 | Contract | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-ToolCallConvergence.ps1` |
| `ToolFaceClosed` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Work\Check-ToolFaceClosed.ps1` |
| `TransferKey` | fast | 0 | Contract | Closure | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-TransferKey.ps1` |
| `TypeCatalog` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-TypeCatalog.ps1` |
| `UiAnchorWrites` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Spec\Agent\UiAnchorWrites.gate.psd1` |
| `UiCarrierParity` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiCarrierParity.ps1` |
| `UiCommandSingle` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Gather\Check-UiCommandSingle.ps1` |
| `UiControlSurface` | fast | 0 | Presentation | Closure | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiControlSurface.ps1` |
| `UiEscapeSingleSource` | fast | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiEscapeSingleSource.ps1` |
| `UiFileSize` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Agent\UiFileSize.gate.psd1` |
| `UiFoldFrameSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Agent\UiFoldFrameSingle.gate.psd1` |
| `UiGlassContrast` | full | 0 | Presentation | Ratchet | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiGlassContrast.ps1` |
| `UiLocDeclaration` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiLocDeclaration.ps1` |
| `UiMaterialPropertyWriter` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiMaterialPropertyWriter.ps1` |
| `UiNoViewBranch` | fast | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiNoViewBranch.ps1` |
| `UiProgramCoverage` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiProgramCoverage.ps1` |
| `UiProjectionCapability` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiProjectionCapability.ps1` |
| `UiReadOutcome` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiReadOutcome.ps1` |
| `UiReasonTableSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Agent\UiReasonTableSingle.gate.psd1` |
| `UiRegionCarrier` | fast | 0 | Presentation | Closure | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiRegionCarrier.ps1` |
| `UiRegionOwnership` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Spec\Agent\UiRegionOwnership.gate.psd1` |
| `UiRenderEntry` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiRenderEntry.ps1` |
| `UiRevisionCacheStyle` | fast | 0 | Declaration | SingleSource | `` |
| `UiSectionContract` | fast | 0 | Presentation | Closure | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiSectionContract.ps1` |
| `UiSelectionExternalization` | full | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiSelectionExternalization.ps1` |
| `UiStatePersisted` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Gather\Check-UiStatePersisted.ps1` |
| `UiTemplateSet` | fast | 0 | Presentation | Closure | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiTemplateSet.ps1` |
| `UiTextSafe` | fast | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiTextSafe.ps1` |
| `UiViewCatalog` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiViewCatalog.ps1` |
| `UiVisualAcceptance` | full | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiVisualAcceptance.ps1` |
| `UiWriteFidelity` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiWriteFidelity.ps1` |
| `UnknownFailsClosed` | fast | 0 | Declaration | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-UnknownFailsClosed.ps1` |
| `UnknownSingleSource` | full | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UnknownSingleSource.ps1` |
| `UnknownVisible` | fast | 0 | Observability | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Observability\Check-UnknownVisible.ps1` |
| `ViewContainerOwnership` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ViewContainerOwnership.ps1` |
| `ViewContract` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ViewContract.ps1` |
| `ViewFingerprint` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ViewFingerprint.ps1` |
| `ViewGolden` | fast | 0 | Runtime | Drift | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-ViewGolden.ps1` |
| `ViewProgramConsistency` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-ViewProgramConsistency.ps1` |
| `WorkDispatchSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Control\Check-WorkDispatchSingle.ps1` |
| `WorkflowRegistration` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-WorkflowRegistration.ps1` |
| `WorkflowStepSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Agent\Work\Check-WorkflowStepSingle.ps1` |
| `WorkRouteParity` | fast | 0 | Contract | Consistency | `Environment\CentralTest\Tools\Gate\Agent\Work\Check-WorkRouteParity.ps1` |
| `WorkspaceEntityBoundary` | fast | 0 | Workspace | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Workspace\Check-WorkspaceEntityBoundary.ps1` |
| `WorkspaceEntitySingleSource` | fast | 0 | Workspace | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Workspace\Check-WorkspaceEntitySingleSource.ps1` |
| `WorkspacePartition` | fast | 0 | Declaration | Closure | `Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-WorkspacePartition.ps1` |
| `WriteCapabilitySinglePredicate` | fast | 0 | Runtime | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-WriteCapabilitySinglePredicate.ps1` |

## Build（27 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `BakeFramework` | full | 0 | — | — | `Projects\BuildFramework\Bake\Check-BakeFramework.ps1` |
| `BakeRefsCoverage` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-BakeRefsCoverage.ps1` |
| `BinaryContract` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-BinaryContract.ps1` |
| `BuildAcceptanceSchema` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-BuildAcceptanceSchema.ps1` |
| `BuildFrameworkModules` | full | 0 | — | — | `Projects\BuildFramework\Gates\Check-BuildFrameworkModules.ps1` |
| `BuildGraph` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-BuildGraph.ps1` |
| `BuildImpactSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-BuildImpactSingle.ps1` |
| `BuildPhaseCoverage` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-BuildPhaseCoverage.ps1` |
| `BuildPlanBudget` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-BuildPlanBudget.ps1` |
| `BuildPlanClosure` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-BuildPlanClosure.ps1` |
| `BuildPlanSchema` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-BuildPlanSchema.ps1` |
| `BuildPlanScope` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-BuildPlanScope.ps1` |
| `BuildPlanSingleActive` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-BuildPlanSingleActive.ps1` |
| `BuildReasonVocabulary` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-BuildReasonVocabulary.ps1` |
| `BuildReceiptBinding` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-BuildReceiptBinding.ps1` |
| `BuildScopeClosed` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-BuildScopeClosed.ps1` |
| `BuildScopeProjects` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-BuildScopeProjects.ps1` |
| `BuildTargetMap` | full | 0 | — | — | `Projects\BuildFramework\Gates\Check-BuildTargetMap.ps1` |
| `ConsumedClosure` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-ConsumedClosure.ps1` |
| `ContractDrift` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-ContractDrift.ps1` |
| `DistributionIncrement` | full | 0 | — | — | `Projects\BuildFramework\Gates\Check-DistributionIncrement.ps1` |
| `NoFullBake` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-NoFullBake.ps1` |
| `ProvenanceBinding` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-ProvenanceBinding.ps1` |
| `ProvenanceScopeCoverage` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-ProvenanceScopeCoverage.ps1` |
| `ProvenanceScopeProjection` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-ProvenanceScopeProjection.ps1` |
| `ProvenanceSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Build\Check-ProvenanceSingle.ps1` |
| `UnchangedBuildForbidden` | fast | 0 | — | — | `Projects\BuildFramework\Gates\Check-UnchangedBuildForbidden.ps1` |

## Constraint（23 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `CF-T-01-LevelingStatic` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-T-01-LevelingStatic.ps1` |
| `CF-T-02-PathKeyIntegrity` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-T-02-PathKeyIntegrity.ps1` |
| `CF-T-03-RegistryKeySweep` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-T-03-RegistryKeySweep.ps1` |
| `CF-W-01-DeclarationNoImplRef` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-01-DeclarationNoImplRef.ps1` |
| `CF-W-02-DeclarationSurfaceClosed` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-02-DeclarationSurfaceClosed.ps1` |
| `CF-W-03-ImplNoMutableConfigRef` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-03-ImplNoMutableConfigRef.ps1` |
| `CF-W-04-NoConfigMutation` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-04-NoConfigMutation.ps1` |
| `CF-W-05-NoConfigConstruction` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-05-NoConfigConstruction.ps1` |
| `CF-W-07-PlatformTypeQuarantine` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-07-PlatformTypeQuarantine.ps1` |
| `CF-W-08-NoAmbientLookup` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-08-NoAmbientLookup.ps1` |
| `CF-W-09-NoStaticMutableState` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-09-NoStaticMutableState.ps1` |
| `CF-W-10-NoZombieConfigField` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-10-NoZombieConfigField.ps1` |
| `CF-W-11-ConfigDefaultSingleSource` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-11-ConfigDefaultSingleSource.ps1` |
| `CF-W-12-SemanticReadClassified` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-12-SemanticReadClassified.ps1` |
| `CF-W-13-SnapshotOnly` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-13-SnapshotOnly.ps1` |
| `CF-W-14-FieldUsageIndex` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-14-FieldUsageIndex.ps1` |
| `CF-W-16-SingleRenderExit` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-16-SingleRenderExit.ps1` |
| `CF-W-17-NoStaticLedger` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-17-NoStaticLedger.ps1` |
| `CF-W-18-ProduceConsumed` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-18-ProduceConsumed.ps1` |
| `CF-W-19-NoLocalPlaceholder` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-19-NoLocalPlaceholder.ps1` |
| `CrossModuleGuardSelfTest` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-CrossModuleGuardSelfTest.ps1` |
| `FrontEndDrivenRenderingBoundary` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-FrontEndDrivenRenderingBoundary.ps1` |
| `LayoutTextFit` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Constraint\Check-LayoutTextFit.ps1` |

## Data（31 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `BatchStoreSingleSource` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-BatchStoreSingleSource.ps1` |
| `ConversationConversion` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-ConversationConversion.ps1` |
| `ConversationReadSingleSource` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-ConversationReadSingleSource.ps1` |
| `DataCenterGenericity` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-DataCenterGenericity.ps1` |
| `DataContracts` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-DataContracts.ps1` |
| `DataSliceLayering` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-DataSliceLayering.ps1` |
| `DataStoreDomainBoundary` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-DataStoreDomainBoundary.ps1` |
| `DualCarrierExclusion` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-DualCarrierExclusion.ps1` |
| `EdgeAsVertex` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Data\EdgeAsVertex.gate.psd1` |
| `EndpointKeyConsistency` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-EndpointKeyConsistency.ps1` |
| `FactStandard` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-FactStandard.ps1` |
| `FieldLineageClosure` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Data\FieldLineageClosure.gate.psd1` |
| `FrameworkActivation` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-FrameworkActivation.ps1` |
| `GraphDeclarationParity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-GraphDeclarationParity.ps1` |
| `GraphIndexDeclaration` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-GraphIndexDeclaration.ps1` |
| `GraphKeySingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-GraphKeySingleSource.ps1` |
| `GraphPathSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-GraphPathSingleSource.ps1` |
| `GraphSingleSource` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Data\GraphSingleSource.gate.psd1` |
| `GraphTombstoneRead` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-GraphTombstoneRead.ps1` |
| `ProductIdempotency` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Data\ProductIdempotency.gate.psd1` |
| `ReadIdentitySingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-ReadIdentitySingleSource.ps1` |
| `RelationGraphParity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-RelationGraphParity.ps1` |
| `RenderLayerStoreFree` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-RenderLayerStoreFree.ps1` |
| `SelectionContract` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-SelectionContract.ps1` |
| `SessionDuplication` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-SessionDuplication.ps1` |
| `SingleWriter` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-SingleWriter.ps1` |
| `SliceIntegrity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-SliceIntegrity.ps1` |
| `SqliteTablePolicySingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-SqliteTablePolicySingleSource.ps1` |
| `StorageWriteEntries` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-StorageWriteEntries.ps1` |
| `TableConvergenceSingleEntry` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-TableConvergenceSingleEntry.ps1` |
| `TableWriteDeclaration` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Data\Check-TableWriteDeclaration.ps1` |

## Declarations（14 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `ClinerulesReferences` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Declarations\Check-ClinerulesReferences.ps1` |
| `ComputeCoreSingle` | fast | 0 | Declaration | Boundary | `Environment\CentralTest\Tools\Gate\Declarations\Check-ComputeCoreSingle.ps1` |
| `DeclaredFlowConsumers` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-DeclaredFlowConsumers.ps1` |
| `EmptyReasonLiveness` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-EmptyReasonLiveness.ps1` |
| `FactFieldCoverage` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-FactFieldCoverage.ps1` |
| `FactManifest` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-FactManifest.ps1` |
| `FactProducerSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-FactProducerSingle.ps1` |
| `InitGuards` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-InitGuards.ps1` |
| `LogMessages` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-LogMessages.ps1` |
| `PortContextShapeEquality` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-PortContextShapeEquality.ps1` |
| `RuntimeMirror` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-RuntimeMirror.ps1` |
| `SyntheticVisible` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-SyntheticVisible.ps1` |
| `TemplateContract` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-TemplateContract.ps1` |
| `ThreadingLogKeys` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Declarations\Check-ThreadingLogKeys.ps1` |

## KeySpace（20 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `DeclarationClosure` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-DeclarationClosure.ps1` |
| `DispatchTraceSchema` | fast | 0 | Observability | Closure | `Environment\CentralTest\Tools\Gate\KeySpace\Observability\Check-DispatchTraceSchema.ps1` |
| `ExecutionOwnership` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-ExecutionOwnership.ps1` |
| `KeyAxisCompleteness` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyAxisCompleteness.ps1` |
| `KeyCorpusGolden` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyCorpusGolden.ps1` |
| `KeyDeclNoLogic` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyDeclNoLogic.ps1` |
| `KeyDeclSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyDeclSingleSource.ps1` |
| `KeyDomainStrict` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyDomainStrict.ps1` |
| `KeyIdentity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyIdentity.ps1` |
| `KeyOpsClosedSet` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyOpsClosedSet.ps1` |
| `KeyOwnerUnique` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyOwnerUnique.ps1` |
| `KeyParseAmbiguity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyParseAmbiguity.ps1` |
| `KeyParseSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyParseSingleSource.ps1` |
| `KeyPolicy` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyPolicy.ps1` |
| `KeyRoundTrip` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeyRoundTrip.ps1` |
| `KeySpaceCoverage` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeySpaceCoverage.ps1` |
| `KeySurfaceDistinguishable` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeySurfaceDistinguishable.ps1` |
| `KeySurfaceSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-KeySurfaceSingleSource.ps1` |
| `WireFabric` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-WireFabric.ps1` |
| `WorkFlowMethodKeySemantics` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\KeySpace\Check-WorkFlowMethodKeySemantics.ps1` |

## Meta（86 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `AgentHostAdapterSize` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-AgentHostAdapterSize.ps1` |
| `AgentUiFree` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-AgentUiFree.ps1` |
| `AntiPatternFamily` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-AntiPatternFamily.ps1` |
| `AssemblyClosure` | fast | 0 | Closure | Closure | `Environment\CentralTest\Tools\Gate\Meta\Check-AssemblyClosure.ps1` |
| `AxisVocabularyParity` | fast | 0 | Declaration | SingleSource | `Environment\CentralTest\Tools\Gate\Meta\Check-AxisVocabularyParity.ps1` |
| `BasePromptNotDirectEdit` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\BasePromptNotDirectEdit.gate.psd1` |
| `BuildClosure` | fast | 0 | Build | Closure | `Environment\CentralTest\Tools\Gate\Meta\Check-BuildClosure.ps1` |
| `BuildLayout` | fast | 0 | Build | Closure | `Environment\CentralTest\Tools\Gate\Meta\Check-BuildLayout.ps1` |
| `BulkThreshold` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\BulkThreshold.gate.psd1` |
| `CapsuleAdmission` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\CapsuleAdmission.gate.psd1` |
| `CapsuleRefsResolvable` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\CapsuleRefsResolvable.gate.psd1` |
| `CardBoundary` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-CardBoundary.ps1` |
| `ConfigPaths` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Meta\Check-ConfigPaths.ps1` |
| `ContextPartitionSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\ContextPartitionSingle.gate.psd1` |
| `ContractRegistry` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-ContractRegistry.ps1` |
| `DanglingRegistration` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-DanglingRegistration.ps1` |
| `DataClassComplete` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\DataClassComplete.gate.psd1` |
| `DeclarationLayout` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Meta\Check-DeclarationLayout.ps1` |
| `DeclaredBundle` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-DeclaredBundle.ps1` |
| `DropVisible` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\DropVisible.gate.psd1` |
| `EditSurfaceCodeFaceExclusive` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\EditSurfaceCodeFaceExclusive.gate.psd1` |
| `FallbackInventory` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-FallbackInventory.ps1` |
| `FeatureContract` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\FeatureContract.gate.psd1` |
| `FeatureDeclarationSentinel` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\FeatureDeclarationSentinel.gate.psd1` |
| `FeatureFrameDomainLeak` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\FeatureFrameDomainLeak.gate.psd1` |
| `FeatureSingleCompose` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\FeatureSingleCompose.gate.psd1` |
| `FeatureSingleWriter` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\FeatureSingleWriter.gate.psd1` |
| `FeatureSourceWritable` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\FeatureSourceWritable.gate.psd1` |
| `FeatureStructureSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\FeatureStructureSingle.gate.psd1` |
| `FrameDomainLeak` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-FrameDomainLeak.ps1` |
| `FullHistoryAuthorized` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\FullHistoryAuthorized.gate.psd1` |
| `GateBaselines` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-GateBaselines.ps1` |
| `GateFileIndex` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-GateFileIndex.ps1` |
| `GateRegistry` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-GateRegistry.ps1` |
| `GateTaxonomy` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-GateTaxonomy.ps1` |
| `GeneratedArtifactsDrift` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Meta\Check-GeneratedArtifactsDrift.ps1` |
| `GenerationFace` | full | 0 | Build | Drift | `Frame\PowerShellScript\Operation\DSL\Meta\Check-GenerationFace.ps1` |
| `HtmlOwnership` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-HtmlOwnership.ps1` |
| `HtmlWritePayloadSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-HtmlWritePayload.ps1` |
| `HtmlWriteReportSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-HtmlWriteReportSingle.ps1` |
| `IterationMatrix` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\IterationMatrix.gate.psd1` |
| `IterationReadiness` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\IterationReadiness.gate.psd1` |
| `IterationSingleSource` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\IterationSingleSource.gate.psd1` |
| `LandingVerdictSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-LandingVerdictSingle.ps1` |
| `LaunchContract` | fast | 0 | Launch | SingleSource | `Frame\PowerShellScript\Operation\DSL\Meta\Check-LaunchContract.ps1` |
| `LaunchEntrypoint` | fast | 0 | Launch | SingleSource | `Environment\CentralTest\Tools\Gate\Meta\Check-LaunchEntrypoint.ps1` |
| `LaunchExitCodes` | fast | 0 | Launch | Consistency | `Frame\PowerShellScript\Operation\DSL\Meta\Check-LaunchExitCodes.ps1` |
| `LaunchSmoke` | fast | 0 | Launch | Closure | `Frame\PowerShellScript\Operation\DSL\Meta\Check-LaunchSmoke.ps1` |
| `LaunchTrace` | fast | 0 | Launch | Consistency | `Frame\PowerShellScript\Operation\DSL\Meta\Check-LaunchTrace.ps1` |
| `LogBudget` | fast | 0 | Observability | Ratchet | `Environment\CentralTest\Tools\Gate\Meta\Check-LogBudget.ps1` |
| `NoProbeArtifacts` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-NoProbeArtifacts.ps1` |
| `NoTransientInPrompt` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\NoTransientInPrompt.gate.psd1` |
| `OperationLayerIsolation` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-OperationLayerIsolation.ps1` |
| `PrjBridgeDecoupling` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-BridgeDecoupling.ps1` |
| `ProjectReferences` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-ProjectReferences.ps1` |
| `PromptBudget` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\PromptBudget.gate.psd1` |
| `PromptPlanDeterministic` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\PromptPlanDeterministic.gate.psd1` |
| `PromptSelectionOnly` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\PromptSelectionOnly.gate.psd1` |
| `PsCapabilityFileOnly` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-PsCapabilityFileOnly.ps1` |
| `RefreshFetch` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-RefreshFetch.ps1` |
| `RoundResultSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\RoundResultSingle.gate.psd1` |
| `RoundStatusWriteSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\RoundStatusWriteSingle.gate.psd1` |
| `ScriptNoFixedSleep` | fast | 0 | Meta | Ratchet | `Frame\PowerShellScript\Operation\DSL\Agent\Meta\Check-ScriptNoFixedSleep.ps1` |
| `SectionWrite` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\SectionWrite.gate.psd1` |
| `SelectionSourceSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\SelectionSourceSingle.gate.psd1` |
| `SemanticCentralization` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-SemanticCentralization.ps1` |
| `SolutionUmbrella` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-SolutionUmbrella.ps1` |
| `TaskSpecIngress` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\TaskSpecIngress.gate.psd1` |
| `TestBuildFramework` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-TestBuildFramework.ps1` |
| `ThreadingLanePolicy` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\ThreadingLanePolicy.gate.psd1` |
| `ThreadingUiBlocking` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\ThreadingUiBlocking.gate.psd1` |
| `ThreadingUsage` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\ThreadingUsage.gate.psd1` |
| `TransferLineage` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\TransferLineage.gate.psd1` |
| `UiBudget` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-UiBudget.ps1` |
| `UiIncremental` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-UiIncremental.ps1` |
| `UiOwnership` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-UiOwnership.ps1` |
| `UiSingleWrite` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-UiSingleWrite.ps1` |
| `UiTelemetryFields` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\UiTelemetryFields.gate.psd1` |
| `UiThreadAffinity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Meta\Check-UiThreadAffinity.ps1` |
| `WorkspaceCreateNodeSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\WorkspaceCreateNodeSingle.gate.psd1` |
| `WorkspaceEditPanelSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\WorkspaceEditPanelSingle.gate.psd1` |
| `WorkspaceFeatureWiring` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\WorkspaceFeatureWiring.gate.psd1` |
| `WorkspaceOccupantSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\WorkspaceOccupantSingle.gate.psd1` |
| `WorkspaceRegionRole` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\WorkspaceRegionRole.gate.psd1` |
| `WorkspaceRenderPurity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\WorkspaceRenderPurity.gate.psd1` |
| `WriteBudgetNodes` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Meta\WriteBudgetNodes.gate.psd1` |

## Node（53 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `AgentFrameworkSingleSource` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-AgentFrameworkSingleSource.ps1` |
| `AgentOrchestrationFlow` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-AgentOrchestrationFlow.ps1` |
| `AgentRuntimeUIConfigFreshness` | fast | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-AgentRuntimeUIConfigFreshness.ps1` |
| `AssemblyVerdictClosure` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-AssemblyVerdictClosure.ps1` |
| `DbPageGatherWiring` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-DbPageGatherWiring.ps1` |
| `DomainRosterSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-DomainRosterSingleSource.ps1` |
| `DomainWireSingleSource` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-DomainWireSingleSource.ps1` |
| `EdgeSingleWriter` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-EdgeSingleWriter.ps1` |
| `EdgeStamp` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-EdgeStamp.ps1` |
| `FaceWhitelist` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-FaceWhitelist.ps1` |
| `FreshnessFamilySingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-FreshnessFamilySingleSource.ps1` |
| `GatherFieldMapping` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-GatherFieldMapping.ps1` |
| `GraphDeclarationDrift` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-GraphDeclarationDrift.ps1` |
| `GraphPortSurface` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-GraphPortSurface.ps1` |
| `MountCallSites` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-MountCallSites.ps1` |
| `MountDeclaration` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-MountDeclaration.ps1` |
| `MountFailurePosture` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-MountFailurePosture.ps1` |
| `MountRead` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-MountRead.ps1` |
| `MountSingleWriter` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-MountSingleWriter.ps1` |
| `NodeCollectPort` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeCollectPort.ps1` |
| `NodeDeclSingleSource` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeDeclSingleSource.ps1` |
| `NodeEdgeIntegrity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-NodeEdgeIntegrity.ps1` |
| `NodeFlowDomainMatch` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeFlowDomainMatch.ps1` |
| `NodeFramework` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeFramework.ps1` |
| `NodeGather` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeGather.ps1` |
| `NodeHierarchyRefs` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeHierarchyRefs.ps1` |
| `NodeIo` | fast | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeIo.ps1` |
| `NodeKeyAddress` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeKeyAddress.ps1` |
| `NodeLocConsistency` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeLocConsistency.ps1` |
| `NodeLocPlacement` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeLocPlacement.ps1` |
| `NodePortPurity` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodePortPurity.ps1` |
| `NodeReadSingleSource` | fast | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeReadSingleSource.ps1` |
| `NodeWriteBypass` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-NodeWriteBypass.ps1` |
| `NoJsonPayloadNewDomain` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-NoJsonPayloadNewDomain.ps1` |
| `NoRelationJoin` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-NoRelationJoin.ps1` |
| `NoRelationLiteral` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-NoRelationLiteral.ps1` |
| `NoRoleAttribution` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-NoRoleAttribution.ps1` |
| `ObservabilitySurface` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-ObservabilitySurface.ps1` |
| `ReferenceExclusion` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-ReferenceExclusion.ps1` |
| `ReferenceVocabulary` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-ReferenceVocabulary.ps1` |
| `RelationGather` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-RelationGather.ps1` |
| `RelationPlan` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-RelationPlan.ps1` |
| `RoundNodeShape` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-RoundNodeShape.ps1` |
| `RoundNodeSingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-RoundNodeSingle.ps1` |
| `SnapshotOverlaySingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-SnapshotOverlaySingle.ps1` |
| `StoreReadPayloadRecordForm` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-StoreReadPayloadRecordForm.ps1` |
| `StoreReadPortSingleTable` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-StoreReadPortSingleTable.ps1` |
| `TextClipSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-TextClipSingleSource.ps1` |
| `TopologyLineage` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-TopologyLineage.ps1` |
| `UsharpBaseNode` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-UsharpBaseNode.ps1` |
| `UsharpFirst` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-UsharpFirst.ps1` |
| `Wiring` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Node\Check-Wiring.ps1` |
| `WriteSurface` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Node\Check-WriteSurface.ps1` |

## Parsing（2 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `KeyGrammar` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Parsing\Check-KeyGrammar.ps1` |
| `RecognizerVocabulary` | full | 0 | — | — | `Frame\PowerShellScript\Modules\Parsing\Check-RecognizerVocabulary.ps1` |

## Process（39 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `ActionCatalogSingleSource` | fast | 0 | Contract | SingleSource | `Environment\CentralTest\Tools\Gate\Agent\Contract\Check-ActionCatalogSingleSource.ps1` |
| `AgentSemanticsLeak` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-AgentSemanticsLeak.ps1` |
| `AnalysisDocGrounding` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-AnalysisDocGrounding.ps1` |
| `AxisDispatchExact` | fast | 0 | — | SingleSource | `Environment\CentralTest\Tools\Gate\Process\Check-AxisDispatchExact.ps1` |
| `BatchLineEndings` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Process\Check-BatchLineEndings.ps1` |
| `BatchScope` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-BatchScope.ps1` |
| `CallGovernance` | fast | 0 | CallGovernance | Boundary | `Environment\CentralTest\Tools\Gate\Process\Check-CallGovernance.ps1` |
| `CommandSpecCoverage` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Process\Check-CommandSpecCoverage.ps1` |
| `ContainerSemantics` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-ContainerSemantics.ps1` |
| `DeclarationCapability` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-DeclarationCapability.ps1` |
| `DeclaredAssertionBinding` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Process\Check-DeclaredAssertionBinding.ps1` |
| `DimensionReduction` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Process\Check-DimensionReduction.ps1` |
| `DomainManifestRequired` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Process\Check-DomainManifestRequired.ps1` |
| `EngineAssemblyPlan` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-EngineAssemblyPlan.ps1` |
| `EntityExistenceSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-EntityExistenceSingleSource.ps1` |
| `EntrySingle` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-EntrySingle.ps1` |
| `FragmentBoundary` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-FragmentBoundary.ps1` |
| `FrameFactCoverage` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-FrameFactCoverage.ps1` |
| `GateViolationDelta` | full | 0 | CallGovernance | Boundary | `Environment\CentralTest\Tools\Gate\Process\Check-GateViolationDelta.ps1` |
| `HistorySemantics` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-HistorySemantics.ps1` |
| `InvokeEntrypoints` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-InvokeEntrypoints.ps1` |
| `JudgmentParity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-JudgmentParity.ps1` |
| `JudgmentPoints` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-JudgmentPoints.ps1` |
| `LogTemplateBinding` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Process\Check-LogTemplateBinding.ps1` |
| `OperationContract` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-OperationContract.ps1` |
| `OrchestrationKernel` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-OrchestrationKernel.ps1` |
| `PreflightCost` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-PreflightCost.ps1` |
| `ReadModelSingleSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-ReadModelSingleSource.ps1` |
| `RenderNoStringConcat` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-RenderNoStringConcat.ps1` |
| `RunConvergence` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-RunConvergence.ps1` |
| `SpecExempt` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-SpecExempt.ps1` |
| `SurfaceRenderBoundary` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-SurfaceRenderBoundary.ps1` |
| `TestDoubleParity` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-TestDoubleParity.ps1` |
| `TextKernelPurity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-TextKernelPurity.ps1` |
| `UiSingleEntry` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Process\Check-UiSingleEntry.ps1` |
| `VerifyProportionality` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-VerifyProportionality.ps1` |
| `VerifySingleShot` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Process\Check-VerifySingleShot.ps1` |
| `VmKernelReferenceBoundary` | full | 0 | Boundary | Boundary | `Environment\CentralTest\Tools\Gate\Agent\Boundary\Check-VmKernelReferenceBoundary.ps1` |
| `WaitProbeEcho` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Process\Check-WaitProbeEcho.ps1` |

## Spec（5 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `SpecBoundary` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Spec\Check-SpecBoundary.ps1` |
| `SpecGeneratedBoundary` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Spec\Check-SpecGeneratedBoundary.ps1` |
| `SpecOnly` | full | 0 | — | — | `Environment\CentralTest\Tools\Gate\Test-SpecOnlyGate.ps1` |
| `SpecPortLedger` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Spec\Check-SpecPortLedger.ps1` |
| `SpecToolingContract` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Spec\Check-SpecToolingContract.ps1` |

## TestLayout（12 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `TestFileOwned` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestFileOwned.ps1` |
| `TestIncremental` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestIncremental.ps1` |
| `TestIncrementGuard` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestIncrementGuard.ps1` |
| `TestLayoutDebt` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestLayoutDebt.ps1` |
| `TestLayoutOverride` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestLayoutOverride.ps1` |
| `TestNamingVariant` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestNamingVariant.ps1` |
| `TestPathMirror` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestPathMirror.ps1` |
| `TestProductFreshness` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestProductFreshness.ps1` |
| `TestRunFaceAligned` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestRunFaceAligned.ps1` |
| `TestSourceArtifactConsistency` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestSourceArtifactConsistency.ps1` |
| `TestSourceReachable` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestSourceReachable.ps1` |
| `TestSpecsSource` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\TestLayout\Check-TestSpecsSource.ps1` |

## Ui（41 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `BootRouteAuthority` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Ui\Hosting\Check-BootRouteAuthority.ps1` |
| `CommandOutcomeSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-CommandOutcomeSingle.ps1` |
| `CrossCarrierEvidence` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\CrossCarrierEvidence.gate.psd1` |
| `CrossCarrierParity` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\CrossCarrierParity.gate.psd1` |
| `FrameCarrierLeak` | fast | 0 | Boundary | Boundary | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-FrameCarrierLeak.ps1` |
| `FrameDisposition` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-FrameDisposition.ps1` |
| `FramePlanCompleteness` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-FramePlanCompleteness.ps1` |
| `PixelWriterSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-PixelWriterSingle.ps1` |
| `SurfaceCacheLedger` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Spec\Ui\SurfaceCacheLedger.gate.psd1` |
| `SurfaceCardFaceSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Check-SurfaceCardFaceSingle.ps1` |
| `SurfaceCarrierNeutral` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Ui\SurfaceCarrierNeutral.gate.psd1` |
| `SurfaceChainSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfaceChainSingle.ps1` |
| `SurfaceContractSingleSource` | full | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfaceContractSingleSource.ps1` |
| `SurfaceDeclarationParity` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Ui\Check-SurfaceDeclarationParity.ps1` |
| `SurfaceFieldSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfaceFieldSingle.ps1` |
| `SurfaceFrameBudget` | full | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Spec\Ui\SurfaceFrameBudget.gate.psd1` |
| `SurfaceFrameLedger` | full | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfaceFrameLedger.ps1` |
| `SurfaceFrameSingleProducer` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Check-SurfaceFrameSingleProducer.ps1` |
| `SurfaceLightSingleSample` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Spec\Ui\SurfaceLightSingleSample.gate.psd1` |
| `SurfaceLogTemplates` | full | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Check-SurfaceLogTemplates.ps1` |
| `SurfaceMaterialGeneric` | full | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfaceMaterialGeneric.ps1` |
| `SurfaceMaterialPublish` | full | 0 | Presentation | SingleSource | `Frame\PowerShellScript\Operation\DSL\Ui\Check-SurfaceMaterialPublish.ps1` |
| `SurfaceNodeMatrix` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfaceNodeMatrix.ps1` |
| `SurfaceNoPerControlTimer` | full | 0 | Presentation | Boundary | `Environment\CentralTest\Tools\Gate\Spec\Ui\SurfaceNoPerControlTimer.gate.psd1` |
| `SurfacePointerSingleSource` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Check-SurfacePointerSingleSource.ps1` |
| `SurfacePresentSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfacePresentSingle.ps1` |
| `SurfaceRenderHostSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfaceRenderHostSingle.ps1` |
| `SurfaceRoleCoverage` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Ui\Check-SurfaceRoleCoverage.ps1` |
| `SurfaceSceneSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfaceSceneSingle.ps1` |
| `SurfaceSecondImplementation` | fast | 0 | — | — | `Environment\CentralTest\Tools\Gate\Spec\Ui\SurfaceSecondImplementation.gate.psd1` |
| `SurfaceShadowSoft` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Spec\Ui\SurfaceShadowSoft.gate.psd1` |
| `SurfaceSinglePlacement` | full | 0 | Presentation | Boundary | `Frame\PowerShellScript\Operation\DSL\Ui\Check-SurfaceSinglePlacement.ps1` |
| `SurfaceSingleSource` | full | 0 | Presentation | SingleSource | `Frame\PowerShellScript\Operation\DSL\Ui\Check-SurfaceSingleSource.ps1` |
| `SurfaceSlotDeclaration` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-SurfaceSlotDeclaration.ps1` |
| `UiAcceptance` | full | 0 | Presentation | Closure | `Environment\CentralTest\Tools\Gate\Ui\Check-UiAcceptance.ps1` |
| `UiBundleSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-UiBundleSingle.ps1` |
| `UiConfigFreshness` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-UiConfigFreshness.ps1` |
| `UiDecisionSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-UiDecisionSingle.ps1` |
| `UiPipelineParity` | fast | 0 | Presentation | Consistency | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-UiPipelineParity.ps1` |
| `UiVocabularySingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\Surface\Check-UiVocabularySingle.ps1` |
| `VisualFrameSingle` | fast | 0 | Presentation | SingleSource | `Environment\CentralTest\Tools\Gate\Ui\VisualFrame\Check-VisualFrameSingle.ps1` |

## Usharp（7 件）

| Gate | Tier | Expect | Family | Form | 脚本 |
|---|---|---|---|---|---|
| `DeclarativeSurface` | fast | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Usharp\Check-DeclarativeSurface.ps1` |
| `FsSinkEntry` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Usharp\Check-FsSinkEntry.ps1` |
| `HtmlViewerVocabulary` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Usharp\Check-HtmlViewerVocabulary.ps1` |
| `ToolFaceDeclaration` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Usharp\Check-ToolFaceDeclaration.ps1` |
| `UsharpDocForm` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Usharp\Check-UsharpDocForm.ps1` |
| `UsharpGetParity` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Usharp\Check-UsharpGetParity.ps1` |
| `UsharpJoint` | full | 0 | — | — | `Frame\PowerShellScript\Operation\DSL\Usharp\Check-UsharpJoint.ps1` |

<!-- PROTO_AUTO:gateIndex:END -->
