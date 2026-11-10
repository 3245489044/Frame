@{
    Schema = 'gate-baseline-v1'
    Gate   = 'SurfaceLogTemplates'
    MinIds = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }

    # L3 覆盖基线的豁免项（Debt）：当前已存在、但尚未在任一 *log_messages.json 中登记的发射点 id。
    # 用途：把「未登记模板」从运行期静默降级，改为构建/测试期失败；存量缺口在此显式记账，只封新增。
    # 销账方式：为 id 补登记模板（或确认它属于其他模块词表并移入对应检查）后，删除对应行。
    # 禁止：为了让新 id 过门禁而往这里加行（新 id 必须先登记模板）。
    LegacyUnregistered = @{
        'capability_dropped' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'card.flight.begin' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'card.flight.cancel' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'card.flight.capture' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'card.flight.degrade.capture' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'card.flight.degraded' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'card.flight.end' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'card.flight.end.unknown' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'card.flight.writeback.failed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'card.flight.writeback.skipped' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'CompositeValueWriter_SetValue_no_supported_writer' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ConfigLoadRender_ConfigLoadFailed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ConfigLoadRender_Exception' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ConfigLoadRender_IdempotentSkip' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ConfigLoadRender_NoContentHostReadOnly' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ContractValidator_ValidationErrors' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ContractValidator_ValidationWarnings' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ControlConfigTarget_BuildAccessorCache_skip' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ControlRegistryAwareFinder_EntityTreeNotReady_fallback_treewalk' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ControlRegistryAwareFinder_FindByName_not_found_in_entity' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ControlRegistryAwareFinder_FindInForm_not_found_in_entity_tree' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ControlStaticData_dropped_no_applier' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'CsgEntryPoint_CollectComponentData_missing_ControlInfoComponent' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EcsEventBus_Dispatch_completion_consumed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EcsEventBus_Dispatch_failure_status_landed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EcsEventBus_Dispatch_failure_status_unlanded' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EcsEventBus_Dispatch_output_deferred' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EcsEventBus_Dispatch_output_retried' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EcsInputPort_ApplyDataChange_failed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EcsStateAccessor_PublishValueChange_failed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EcsStateAccessor_SetValue_coalesced' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EcsStateAccessor_SetValue_no_control' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'engine.batch' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'engine.batch.fallback' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'engine.texture.publish' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'EntityTreeService_FindEntityByName_found' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'FontFallback' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'FrontEndDrivenEventBindingLogger_FlattenData_skip' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'HostBindingRegistrar_Override' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'HostMountService_AdapterMissing' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'HostMountService_AddControlFailed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'InitCommandExecutor_error' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'InitCommandExecutor_function_failed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'InitCommandExecutor_output_no_accessor' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'InitCommandExecutor_output_skipped' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'InitCommandExecutor_workflow_failed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'InitCommandGate_replay_failed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'InputCapturePort_SubscribeValueChanged_unsupported' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'RenderCollectStage_zero_count_degraded' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'RenderValidationStage_validator_exception' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ScopeLifecycleAdapter_lifecycle_hook_error' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ScopeLifecycleAdapter_render_host_closed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinAppearance_ContractViolation' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinAppearance_PointerLight' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_backdrop_snapshot_failed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_custom_paint_unavailable' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_doublebuffer_unavailable' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_face_degraded' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_fallback_below_minimum' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_frame_host_unavailable' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_issues' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_material_unresolved' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_paint_count' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_property_stroke_unavailable' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SkinDecorator_unsupported' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'SurfaceDescriptorSource_unbound' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ui.activity_clock.start' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ui.activity_clock.stop' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ui.activity_clock.tick_failed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ui.drag.begin' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ui.drag.cancel' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'ui.drag.end' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'UiJsonAssist' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'WinFormApplier_ApplyFailed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'WinFormApplier_Skip_Disposed' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
        'WinFormsOutputPort_Skip_InvalidTargetPanel' = @{ Origin = 'Debt'; DueWhen = '2026-12-31' }
    }
}
