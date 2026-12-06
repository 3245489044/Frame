@{
    # ===== LogBudget 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Meta\Check-LogBudget.ps1）=====
    # 语义：以「已捕获日志」为输入的棘轮——总字节/单键字节只降不升；失败全文副本 ≤1；
    #       同 key+identity+version 的 Info 行 ≤1；日志中新出现的键必须先在此声明预算。
    #
    # 实测口径：Environment\CentralTest\Tools\Observe\Measure-LogVolume.ps1（只读单文件）
    #   · 字节 = UTF-8 行文本字节数（不含行终止符）
    #   · 行格式 A/B/C（见测量脚本头注）；`(unparsed)` = 横幅/分隔线等无键行，不计入 B5
    #
    # 样本来源说明（重要）：
    #   目标场景（2026-11-30 13:44 的那次失败运行）日志为 LOG_OUTPUT_MODE=console，未落盘；
    #   当前仓库内唯一可复算的四段式捕获日志 = Data\Tests\layout-firstshow.out.txt。
    #   本基线以该文件实测冻结（TotalBytes/KeyBytes 均为实测，非估算）。
    #   待目标场景日志可捕获后，按下列命令重测并整表替换（只降不升）：
    #     pwsh -NoProfile -File Environment\CentralTest\Tools\Observe\Measure-LogVolume.ps1 -LogPath <log> -Json
    Schema = 'gate-baseline-v1'
    Gate   = 'LogBudget'

    Sample = @{
        Scenario   = 'captured-console-run'
        Source     = 'Data\Tests\layout-firstshow.out.txt'
        CapturedAt = '2026-11-11T13:41:56+08:00'
        MeasuredBy = 'Environment\CentralTest\Tools\Observe\Measure-LogVolume.ps1'
        TotalBytes = @{ Value = 81886; Origin = 'Derived'; DueWhen = '' }
        TotalLines = @{ Value = 320; Origin = 'Derived'; DueWhen = '' }
        Note       = '目标失败运行日志未落盘；本样本为仓库内唯一可复算的四段式捕获日志。磁盘 82526 B（含 320×CRLF=640 B），测量口径不含行终止符 ⇒ TotalBytes=81886 B。'
    }

    Budgets = @{
        # B1：单次运行日志总字节（只降不升）
        TotalBytes = @{ Value = 81886; Origin = 'Derived'; DueWhen = '' }

        # B3：同一失败全文在日志文本中的副本上限（全文只应落 artifact 一次）
        FailureCopyLimit = @{ Value = 1; Origin = 'Verdict'; DueWhen = 'L1 失败信封单源落地后复核' }
        FailureMarkers   = @{
            Value   = @('CTX_PLAN_ACT_SRC_A')
            Origin  = 'Verdict'
            DueWhen = 'L1 落地后按实际 failureId 复核；无失败场景时该判据跳过'
        }

        # B4：同 key + identity + version 的 Info 行上限（version=absent 的重复视为缺陷）
        DuplicateInfoLimit = @{ Value = 1; Origin = 'Verdict'; DueWhen = 'L2 重复发射门闩落地后维持 1' }

        # B5 档位：enforce=新增键未声明预算即判红；report=迁移期只列清单（必须带 DueWhen）
        B5Mode = @{ Value = 'report'; Origin = 'Verdict'; DueWhen = 'N0 首次捕获后按 Measure-LogVolume 重冻 KeyBytes，然后翻 enforce' }

        # B6 档位：enforce=高基数键未声明基数即判红；report=迁移期只列清单（必须带 DueWhen）
        B6Mode = @{ Value = 'report'; Origin = 'Verdict'; DueWhen = '消费方按 F5 声明 dedup/aggregate 后翻 enforce' }
        B6MaxLinesPerKey = @{ Value = 8; Origin = 'Verdict'; DueWhen = '同场景复跑后按实测收紧' }

        # B0 捕获面正对照：TotalLines 低于下限 ⇒ 不可判定（exit 2），禁把残片当样本。
        B0MinLines = @{ Value = 80; Origin = 'Verdict'; DueWhen = '同场景复跑后按实测收紧' }
        B0RequireCaptureCounters = @{ Value = $true; Origin = 'Verdict'; DueWhen = 'B0 对账行落地后维持 true' }

        # B7 单文件上限（轮转后不应超；运行时上限 = WF_LOG_MAX_FILE_BYTES，缺省 32 MiB）
        B7MaxFileBytes = @{ Value = 33554432; Origin = 'Verdict'; DueWhen = '按实测最大单 run 日志调整' }
        B7KeepRuns = @{ Value = 20; Origin = 'Verdict'; DueWhen = '按磁盘预算调整' }

        # B2/B5：单键预算表（日志中出现的键必须在此声明；Value = UTF-8 字节上限）
        KeyBytes = @{
            '(unparsed)' = @{ Value = 2187; Lines = 39; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'AdmissionGate_configured' = @{ Value = 792; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'AgentComposition_phase_summary' = @{ Value = 494; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'AgentComposition_sealed' = @{ Value = 229; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'AgentConfig_Reconcile_issues' = @{ Value = 625; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'AgentExecutors_registered' = @{ Value = 179; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'AgentFramework_IntentExecutionAssembly' = @{ Value = 182; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'AgentGraphComposition_contract_field_declared' = @{ Value = 255; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'AgentGraphComposition_node_port_declared' = @{ Value = 191; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'AgentGraphComposition_product_graph_declared' = @{ Value = 168; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'AgentGraphComposition_relation_skipped' = @{ Value = 557; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'AgentGraphComposition_topology_lineage' = @{ Value = 178; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'ConfigDrivenControlFactory_splitter_restored' = @{ Value = 380; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
            'ConversationHosting_readEngine_attached' = @{ Value = 210; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'cost_cache_event' = @{ Value = 775; Lines = 4; InfoLines = 4; Origin = 'Derived'; DueWhen = '' }
            'decl.compile.summary' = @{ Value = 880; Lines = 3; InfoLines = 3; Origin = 'Derived'; DueWhen = '' }
            'decl.orphan-impl-report' = @{ Value = 605; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'FrameworkExecutor_Start' = @{ Value = 115; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'FrameworkInitializer_appearance_started' = @{ Value = 170; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'FrameworkInitializer_user_state_registered' = @{ Value = 182; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'GatherPoints_health' = @{ Value = 120; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'GatherViews_decl_loaded' = @{ Value = 261; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'GovernanceBootstrap_warmed' = @{ Value = 228; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'GovernanceRules_declared_loaded' = @{ Value = 306; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'GovernanceSpecLoader_declared_loaded' = @{ Value = 338; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'Launcher_AgentLoadSurface' = @{ Value = 261; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'Layout_Band_Overflow' = @{ Value = 1410; Lines = 3; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'LimitHosting_configured' = @{ Value = 189; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'LogHtmlViewSink_attached' = @{ Value = 222; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'MainForm_AgentReadiness' = @{ Value = 364; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'MainForm_Boot_from_config' = @{ Value = 115; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'MainForm_OnLoad_phase' = @{ Value = 841; Lines = 6; InfoLines = 6; Origin = 'Derived'; DueWhen = '' }
            'MainForm_OnLoad_success' = @{ Value = 170; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'MainForm_restore_bounds' = @{ Value = 174; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'McpFoldProvider_tools_unavailable' = @{ Value = 942; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'NodeFrameworkHosting_DomainsAssembledSummary' = @{ Value = 278; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'NodeFrameworkHosting_DomainsAssemblyFailed' = @{ Value = 448; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'NodeGatherHosting_DeclarationMissing' = @{ Value = 830; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'NodeGatherHosting_DispatcherRegistered' = @{ Value = 161; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'PortContextAssembly_registered' = @{ Value = 816; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'PostInitHooks_completed' = @{ Value = 530; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'PresentationDeclaration_loaded' = @{ Value = 121; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'PrjBridge_deployment_violation' = @{ Value = 502; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'raw.device.output' = @{ Value = 24389; Lines = 55; InfoLines = 52; Origin = 'Derived'; DueWhen = '' }
            'RenderDeclarationCatalog_loaded' = @{ Value = 754; Lines = 4; InfoLines = 4; Origin = 'Derived'; DueWhen = '' }
            'RenderDeclarationGather_loaded' = @{ Value = 190; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'ScopeReplacementLedger_begin' = @{ Value = 339; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
            'ScopeReplacementLedger_end' = @{ Value = 331; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
            'SkinAppearance_PointerLight' = @{ Value = 819; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'SkinDecorator_fallback_below_minimum' = @{ Value = 484; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'SkinDecorator_frame_host_unavailable' = @{ Value = 876; Lines = 4; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'SkinDecorator_material_unresolved' = @{ Value = 772; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'SkinDecorator_paint_count' = @{ Value = 1556; Lines = 6; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'SkinDecorator_paint_failed' = @{ Value = 387; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'SkinDecorator_property_stroke_unavailable' = @{ Value = 912; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'SkinDiagnostics_anchor_probe' = @{ Value = 254; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'SkinDiagnostics_light_push' = @{ Value = 543; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
            'SkinDiagnostics_light_sample_degraded' = @{ Value = 504; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
            'StorageBundleEdgeCatalog' = @{ Value = 116; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'StorageBundleFingerprint' = @{ Value = 313; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'StorageBundleLevelingWired' = @{ Value = 212; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'StorageBundleUnregisteredDatabase' = @{ Value = 168; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            # 按模板+最长取值推导（模板 ~100 字 + 区间/原因 ~30 字），待目标场景日志可捕获后按实测收紧。
            'ExecutionSkippedSummary' = @{ Value = 360; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'SubAgentHosting_attached' = @{ Value = 191; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'surface-anchor-unbound' = @{ Value = 466; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'surface-frame-module-unavailable' = @{ Value = 208; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'surface-frame-session-open' = @{ Value = 160; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'surface.backdrop.layer.summary' = @{ Value = 1117; Lines = 5; InfoLines = 5; Origin = 'Derived'; DueWhen = '' }
            'surface.frame.composed' = @{ Value = 1868; Lines = 5; InfoLines = 5; Origin = 'Derived'; DueWhen = '' }
            # 2026-12-06 前端帧日志降噪：首次登记即设上限，P0 复跑后按实测收紧（只降不升）。
            'surface.frame.advance.v2' = @{ Value = 9870; Lines = 18; InfoLines = 18; Origin = 'Derived'; DueWhen = 'P0 复跑后按实测收紧' }
            'surface.frame.account.v2' = @{ Value = 9151; Lines = 8; InfoLines = 7; Origin = 'Derived'; DueWhen = 'P0 复跑后按实测收紧' }
            'surface.frame.timing.stage' = @{ Value = 4586; Lines = 4; InfoLines = 4; Origin = 'Derived'; DueWhen = 'P0 复跑后按实测收紧' }
            'surface.frame.screen_eval' = @{ Value = 557; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = 'P0 复跑后按实测收紧' }
            'surface.frame.degraded' = @{ Value = 369; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'surface.frame.host_ready' = @{ Value = 173; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'surface.light.pump_reason' = @{ Value = 133; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'surface.light.pump_started' = @{ Value = 139; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'surface.paint.snapshot-missing' = @{ Value = 1220; Lines = 8; InfoLines = 8; Origin = 'Derived'; DueWhen = '' }
            'SurfaceThemeBinding_bound' = @{ Value = 306; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
            'SurfaceThemeBinding_glass_injected' = @{ Value = 412; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
            'SurfaceThemeBinding_theme_push_failed' = @{ Value = 18890; Lines = 85; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'SurfaceThemeBinding_theme_pushed' = @{ Value = 746; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
            'UiLayoutStateStore_registration_skipped' = @{ Value = 162; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'UIToolbox_LoadJsonConfigList_completed' = @{ Value = 133; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'UIToolbox_RegisterAll_completed' = @{ Value = 196; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
            'VisibilityContract_summary_structural' = @{ Value = 424; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'VisibilityContract_summary_violated' = @{ Value = 198; Lines = 1; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'VisibilityContract_violated' = @{ Value = 811; Lines = 2; InfoLines = 0; Origin = 'Derived'; DueWhen = '' }
            'VmProgram_AttachStart' = @{ Value = 135; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'VmProgram_VerificationDeferred' = @{ Value = 277; Lines = 1; InfoLines = 1; Origin = 'Derived'; DueWhen = '' }
            'WorkflowFunctionLibrary_RegisterAll_completed' = @{ Value = 252; Lines = 2; InfoLines = 2; Origin = 'Derived'; DueWhen = '' }
        }
    }
}
