@{
    # ── 日志模板退役登记（授权「删除已发布键/占位符」的唯一入口）──────────────────────
    # 背景：两条门禁都把「已发布模板」视为不可删/不可改（防历史日志判读失真）：
    #   · Check-SurfaceLogTemplates  L2：fde 词表相对 git HEAD 删除键或改占位符即判红；
    #   · Check-LogMessages          检查11：fde 相对 HEAD 删除键即判红。
    # 但「零发射点的死登记」与「发射点从不供值的占位符」必须能被清理，否则基线与棘轮只能
    # 靠不断放宽来维持假绿。故把删除动作收敛到本文件：逐 id / 逐占位符登记理由与证据，
    # 两条门禁命中时打印审计行放行，未登记的一律照旧判红。
    #
    # 判据（每条必须同时满足，缺一即不放行）：
    #   RetiredIds：
    #     1. 该键在当前 fde 词表中已删除；
    #     2. 全仓 *.cs 文本零出现（无发射点，含 Trace/tuple 等非 .Log 形态）；
    #     3. Reason 写明「为何可删」，Evidence 给出检索口径或取代者位置。
    #   RetiredPlaceholders：
    #     1. 与 HEAD 模板相比，删除的占位符集合 == RemovedPlaceholders（逐字段列明）；
    #     2. 新模板与 NewTemplate **逐字一致**（不做范围豁免、不做模式匹配）；
    #     3. Evidence 给出「发射点从不提供该字段」的代码位置。
    Schema  = 'gate-baseline-v1'
    Gate    = 'SurfaceLogTemplateRetirements'
    Decided = '2026-11-13'

    RetiredIds = @(
        # ── 被改名/同族键取代（3 条 SurfaceAppearanceSwitch_*）──
        @{
            MsgId = 'SurfaceAppearanceSwitch_unknown_profile'
            Reason = '外观档切换拒绝分支已改名为 SurfaceAppearanceSwitch_profile_not_declared（同一调用点按 source 区分显式/请求档）。'
            Evidence = 'SurfaceAppearanceSwitch.cs:123 `Log("SurfaceAppearanceSwitch_profile_not_declared", …)`；旧键全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'SurfaceAppearanceSwitch_requested_profile_invalid'
            Reason = '请求档不可用分支已并入 SurfaceAppearanceSwitch_profile_not_declared（source=requested）。'
            Evidence = 'SurfaceAppearanceSwitch.cs:120-129；旧键全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'SurfaceAppearanceSwitch_no_profile'
            Reason = '声明无可用档分支已改名为 SurfaceAppearanceSwitch_no_declared_profile。'
            Evidence = 'SurfaceAppearanceSwitch.cs:138 `Log("SurfaceAppearanceSwitch_no_declared_profile", …)`；旧键全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'SkinDecorator_custom_paint_unavailable'
            Reason = '自绘外壳缺 draw 材质分支已改名为 SkinDecorator_paint_free_unavailable（同族现行键仍在词表）。'
            Evidence = 'fde_log_messages.json 现存 SkinDecorator_paint_free_unavailable；旧键全仓 .cs 文本零出现。'
        }
        # ── 被拆分/替代的旧聚合键（4 条）──
        @{
            MsgId = 'EcsEventBus_Enqueue'
            Reason = '入队事实由 EcsEventBus_Dispatch_start 承担；旧聚合键无发射点。'
            Evidence = 'EcsEventBus.cs 仅发射 EcsEventBus_Dispatch_start/completed/output_* 族；旧键全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'EcsEventBus_Dispatch_output_decision'
            Reason = '输出决策已拆为 output_empty / output_skip / output_plan_unlanded / output_no_target 四条独立键，旧聚合键无发射点。'
            Evidence = 'EcsEventBus.cs 现存四条拆分键的发射点；旧键全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'SurfaceRefresh_ensure_unresolved'
            Reason = '刷新失败已统一走 surface.refresh.failed（带 stage/scope/subject/retryClass/fatalToDevice）。'
            Evidence = 'SurfaceFrameRefreshRenderer.cs:546-547；旧键全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'UILogger_LogMessage'
            Reason = '通用 {message} 旧口，与现行按类目分键的口径冲突；无发射点。'
            Evidence = '全仓 .cs 文本零出现（UILogger 现按业务键发射）。'
        }
        # ── 旧管线/未落地守卫的遗留键（7 条）──
        @{
            MsgId = 'LayoutScheduler_reflow_storm'
            Reason = '重排风暴护栏未落地；LayoutScheduler 实际只发射 work_failed / drain_budget_exhausted / drain_reschedule_giveup / scope_isolated / scope_revived。'
            Evidence = 'LayoutScheduler.cs 的 Trace(…) 调用点仅上述 5 个 id；旧键全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'surface.gather.fallback'
            Reason = '帧事实降级旧键；现行采集失败走 surface-frame-* 族，旧键无发射点。'
            Evidence = '全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'RenderStageRunner_sync_over_async_on_ui'
            Reason = 'UI 线程同步等待渲染管线的契约破坏守卫无发射点（渲染阶段已收敛到 RenderPipelineComposition 诊断）。'
            Evidence = '全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'surface.paint.failed'
            Reason = '旧 Paint 管线词表；现行绘制面走 SkinAppearance_* / SurfaceFrame* 诊断键。'
            Evidence = '全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'surface.paint.skipped'
            Reason = '旧 Paint 管线词表；同上。'
            Evidence = '全仓 .cs 文本零出现。'
        }
        @{
            MsgId = 'surface.decor.undeclared'
            Reason = '该键只作为 SurfaceReason 的读侧别名存在，从未作为日志 id 发射（唯一出现处是原因映射表）。'
            Evidence = 'SurfaceReason.cs:306 `Add(map, "surface.decor.undeclared", SurfaceReason.DecorUndeclared)`；无 .Log/.Trace 发射点。'
        }
    )

    RetiredPlaceholders = @(
        @{
            MsgId              = 'EcsEventBus_Dispatch_output_appended'
            RemovedPlaceholders = @('appended')
            AddedPlaceholders   = @()
            NewTemplate        = 'ECS 事件输出追加写（outputMode=append，终端语义）— opId={opId}, controlName={controlName}, functionName={functionName}, outputTarget={outputTarget}'
            Reason             = '发射点从不提供 appended，旧模板每行渲染 {appended:unbound}。'
            Evidence           = 'EcsEventBus.cs:575-576 payload 仅 opId/controlName/functionName/outputTarget。'
            Decided            = '2026-11-13'
        }
        @{
            MsgId              = 'EcsEventBus_Dispatch_scope_mismatch'
            RemovedPlaceholders = @('eventName')
            AddedPlaceholders   = @()
            NewTemplate        = 'ECS 事件分发拒绝跨作用域命中（严格模式）— controlName={controlName}, activeScope={activeScope}, hitScope={hitScope}'
            Reason             = '发射点从不提供 eventName，旧模板每行渲染 {eventName:unbound}。'
            Evidence           = 'ScopeContext.cs:113-114 payload 仅 controlName/activeScope/hitScope。'
            Decided            = '2026-11-13'
        }
        @{
            MsgId              = 'SurfaceAppearanceSwitch_consumer_failed'
            RemovedPlaceholders = @('consumer', 'error')
            AddedPlaceholders   = @('message')
            NewTemplate        = '[皮肤] 切档后的消费方处理失败（不回滚切档结果） — profile={profile}, message={message}'
            Reason             = '发射点只提供 profile 与 message；旧模板要求 consumer/error，每行渲染两个 unbound，且 message 被静默丢弃。'
            Evidence           = 'SurfaceAppearanceSwitch.cs:310 `new { profile, message = ex.Message }`。'
            Decided            = '2026-11-13'
        }
    )
}
