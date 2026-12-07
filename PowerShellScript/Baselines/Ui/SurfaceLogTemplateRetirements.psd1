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
        @{
            MsgId = 'surface.frame.advance.v2'
            Reason = '逐拍判定改为协议 episode 迁移与窗口有界账本；常规 Advance/Hold/重复 Halt 不再构造日志 DTO。'
            Evidence = 'SurfaceRefreshHost.cs 唯一 episode 发射点 EmitEpisode；SurfaceFrameAdvanceProtocol.Evaluate/Snapshot/ExportTrace；设计文档 Docs/analysis/2026/12/12.7/2026-12-07-帧推进观测链-事件段与窗口账本-框架重构设计.md。旧键全仓 *.cs 零出现。'
        }
        @{
            MsgId = 'surface.frame.halt'
            Reason = '停帧 entered/recovered 语义并入 surface.frame.episode，消除同一停止的 advance/halt 双写与声明式 60 秒去重。'
            Evidence = 'SurfaceFrameAdvanceResult.Event（Started/Recovered/Halted/VisibilityChanged）与 Halt.AgeMs/Transitions/Repeated；旧键全仓 *.cs 零出现。'
        }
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
        @{
            MsgId = 'SkinDecorator_backdrop_snapshot_failed'
            Reason = '唯一发射点已随 WinFormsBackdropSource.cs 删除（背板采集重写为 SurfaceWindowBackdropSource + SurfaceBackdropCodes 受控码），全仓零发射。'
            Evidence = '检索范围 = D:\Project\Main\Frame\CsharpPrj 下全部 *.cs（排除 obj/bin/BuildOutput），命令 `Get-ChildItem -Recurse -Include *.cs | Select-String -SimpleMatch ''"SkinDecorator_backdrop_snapshot_failed"''` → 0 命中；原登记 trigger `Paint/WinFormsBackdropSource.cs:35` 连路径都缺 `Ports/` 段（该文件实际在 `Paint/Ports/`），说明该 trigger 从未被路径可达性校验过。'
        }
        @{
            MsgId = 'FunctionExecutedRender_scope_unresolved'
            Reason = '「布局二次渲染消除」线把「RenderingAffinity=None」与「空 scope 未解析」两类事实拆开后，原共用出口不再发射：None 走 FunctionExecutedRender_declined（Debug），空 scope 由同一条 declined 的 reason 承载。保留模板只会让每个启动多 1 个孤儿，故删除并在此登记，登记清单改 status=reserved 留墓碑。'
            Evidence = '全仓 *.cs 零出现：`Get-ChildItem -Recurse -Include *.cs | Select-String -SimpleMatch ''"FunctionExecutedRender_scope_unresolved"''` → 0 命中（唯一命中是 Docs 下的分析文档）；现行发射点 FunctionExecutedRenderBridge.cs:155 `Log("FunctionExecutedRender_declined", …)`。'
        }
        @{
            MsgId = 'surface.capture.marshal'
            Reason = '本批把「采集封送」按量纲分账：waitMs（旧口径=整段往返）改为 queueMs，并新增 execMs/roundTripMs 与五个恒定随行字段。同名同键会让新旧行静默不可比，故由 surface.capture.marshal.timing 承载；旧键删除，避免同一事实长期两键并存并给孤儿棘轮加数。'
            Evidence = '现行发射点 SurfaceRefreshHost.cs:2156 `Log("surface.capture.marshal.timing", …)`，WaitBound 标签同步改于 :172；全仓 *.cs 带右引号检索 "surface.capture.marshal" → 0 命中（剩余命中均为 .timing / ._timeout 前缀）。'
        }
        @{
            MsgId = 'surface.capture.marshal_timeout'
            Reason = '超时行的 waitMs 由「整段往返」改为「纯排队」并新增 workStarted，占位符与量纲同时变；按 L2 冻结判据（HandlersService.cs:173-176）不原地增补，改由 surface.capture.marshal_timeout.queue 承载，旧键删除并合并（历史行判读口径写在新键 registry note）。'
            Evidence = '现行发射点 SurfaceRefreshHost.cs:2079 `Log("surface.capture.marshal_timeout.queue", …)`；全仓 *.cs 带右引号检索 "surface.capture.marshal_timeout" → 0 命中。'
        }
        # ── 2026-11-30 UI 帧内核剩余项（B1-B3）：九个键并入 ui_frame_facts ──
        @{
            MsgId = 'Layout_timing_summary'
            Reason = '布局耗时总账改由事务事实账承载（ui_frame_facts 的 layoutMs/planMs/appliedMs）；逐类型明细仍留 Debug 键 Layout_timing_by_type。'
            Evidence = 'PerfTrace.TypeTimingAccumulator.Emit 的汇总发射与 LayoutProjector 的投影汇总发射均已删除；全仓 *.cs 检索 "Layout_timing_summary" → 0 命中（排除 Docs/历史分析）。'
        }
        @{
            MsgId = 'LayoutProjection_summary'
            Reason = '投影汇总（passes/targets/totalChanged/converged/leafCalibrations）改为事务事实账字段；零产出行不再单独落盘。'
            Evidence = 'LayoutProjector.EmitProjectionSummary 与三处调用已删除，LastProjectionStats 经 UiKernelEntry.RecordProjection 进事实账；全仓 *.cs 检索 "LayoutProjection_summary" → 0 命中。'
        }
        @{
            MsgId = 'SkinDecorator_material_summary'
            Reason = '材质判定批汇总并入事务事实账（degraded/degradedByReason/degradedSamples）；逐控件判定不再按批复述。'
            Evidence = 'SkinDecorator.Material 的 MaterialDecisionBatch/FlushMaterialSummary 及三处调用已删除；全仓 *.cs 检索 "SkinDecorator_material_summary" → 0 命中。'
        }
        @{
            MsgId = 'SkinDecorator_face_degraded'
            Reason = '玻璃仿真丢失 / alpha 压平的逐控件降级改为事实账原因码（degradedByReason）；越过最低档仍用专用键 fallback_below_minimum。'
            Evidence = 'LogFaceDegradation 的非 below-minimum 分支已删；全仓 *.cs 检索 "SkinDecorator_face_degraded" → 0 命中。'
        }
        @{
            MsgId = 'SkinDiagnostics_light_sample_degraded'
            Reason = '光样降级原因码并入事实账 degradedByReason；计数与 last-wins 明细仍由 LightDegradedCounts 保留。'
            Evidence = 'SkinDiagnostics.RecordLightDegraded 不再 EmitOnShape；全仓 *.cs 检索 "SkinDiagnostics_light_sample_degraded" → 0 命中。'
        }
        @{
            MsgId = 'SkinDiagnostics_light_push'
            Reason = '锚点推送成功事实并入事实账 anchorInside/anchorLanded/anchorFallback；失败仍由 light_push_failed 承载（证据不删）。'
            Evidence = 'SkinDiagnostics.RecordLightPush 只在 ok=false 时落 WARN；全仓 *.cs 对 `Log("SkinDiagnostics_light_push"` 精确检索 → 0（剩余均为 _failed）。'
        }
        @{
            MsgId = 'SkinDiagnostics_anchor_probe'
            Reason = '一次性锚点坐标诊断并入事实账 anchorCoords（不再单独一行）。'
            Evidence = 'SkinDiagnostics.RecordAnchorProbe 改为写锚点终态；全仓 *.cs 检索 "SkinDiagnostics_anchor_probe" → 0 命中。'
        }
        @{
            MsgId = 'SkinDiagnostics_carrier_out_of_bounds'
            Reason = '载体越界并入事实账 anchorInside=false + anchorFallback=carrier-out-of-bounds（同一行解释）。'
            Evidence = 'SkinDiagnostics.RecordCarrierOutOfBounds 不再 EmitOnShape；全仓 *.cs 检索 "SkinDiagnostics_carrier_out_of_bounds" → 0 命中。'
        }
        @{
            MsgId = 'surface-anchor-unbound'
            Reason = '无光帧锚点回退原因码并入事实账 anchorFallback（不再逐 viewer 落行）。'
            Evidence = 'SurfaceThemeRuntime.Light.PushOneOnUi 改调 SkinDiagnostics.RecordAnchorUnbound；全仓 *.cs 检索 "surface-anchor-unbound" → 0 命中。'
        }
        # ── 2026-12-02 量测口径收敛：逐次合成样本并入 compose.segments ──
        @{
            MsgId = 'surface.frame.compose.sample'
            Reason = 'B0 的逐次合成样本与 surface.frame.compose.segments 是同一批数字（同一 composeClock、同一分段变量、同一 gc/alloc 取点），两行并存只会让分位与对账各读一套。收敛为单行：SURFACE_FRAME_SAMPLES=1 时 compose.segments 逐帧必发即为逐次样本；其余情况沿用既有首发/过阈节流。'
            Evidence = 'SurfaceFrameComposer.Delivery.cs 的 sample 发射块已删除；全仓 *.cs 检索 "surface.frame.compose.sample" → 0 命中（唯一剩余为 Docs 分析文档）。取代者 = SurfaceFrameComposer.Compose 出口的 SurfaceLogEmission.FrameSegmentsKey 分支。'
        }
    )

    RetiredPlaceholders = @(
        @{
            MsgId               = 'surface.frame.host_ready'
            RemovedPlaceholders = @()
            AddedPlaceholders   = @('presentIntent', 'presentModel')
            NewTemplate         = '[表面] 帧宿主就绪 — window={window}, tickMs={tickMs}, uiThread={uiThread}, messageLoop={messageLoop}, presentIntent={presentIntent}, presentModel={presentModel}'
            Reason              = '就绪行原本只报 window/tickMs/uiThread/messageLoop，「窗口申请的呈现路径」与「实际生效的像素所有者」这两个**正交**事实在日志面不可见，只能靠 surface-volume:verified 反推。发射点已同时补出 presentIntent/presentModel，模板必须同步带出，否则载荷被静默丢弃（检查7 正向：多传字段会被丢弃）。仅新增两个占位符，既有措辞与字段顺序未变，RemovedPlaceholders 为空。'
            Evidence            = 'SurfaceRefreshHost.cs:668-678（Ensure 内的 host_ready 发射点：presentIntent = `host._composedIntent ? "composed" : "legacy"`，presentModel = `((SurfacePresentModel)Volatile.Read(ref host._presentModel)).ToString().ToLowerInvariant()`）；取值域均为 composed | legacy。'
            Decided             = '2026-11-13'
        },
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
        @{
            MsgId              = 'frame.pipeline.timing'
            RemovedPlaceholders = @('pointerPublishes', 'lateDelivered', 'lateDropped')
            AddedPlaceholders   = @('produced', 'pointerPublishesDelta', 'lateDeliveredDelta', 'lateDroppedDelta')
            NewTemplate        = '[帧管线] 分段耗时 — window={window}, frame={frame}, produced={produced}, trigger={trigger}, gatherMs={gatherMs}, composeMs={composeMs}, emitMs={emitMs}, deliverMs={deliverMs}, cycleMs={cycleMs}, cards={cards}, pointerPublishesDelta={pointerPublishesDelta}, lateDeliveredDelta={lateDeliveredDelta}, lateDroppedDelta={lateDroppedDelta}, emptySuppressed={emptySuppressed}'
            Reason             = '① frame=0 是「本拍未完成合成」的哨兵而非帧号 0，改由显式 produced 承载；② 三个累计计数在空拍行与上一帧行逐字相同，被读成帧级事实，改为「距上一条已落盘行」的增量（改名 -Delta 以免同名字段跨版本两义）。'
            Evidence           = 'SurfaceRefreshHost.cs:1352-1368 EmitCycleTiming 载荷；startup-trace-1627 L144/L146/L161 三行 pointerPublishes=11, lateDelivered=2 逐字相同（窗口累计），L128/L146/L161 frame=0 即未产帧。'
            Decided            = '2026-11-13'
        }
        @{
            MsgId              = 'frame.pipeline.compose.thread'
            RemovedPlaceholders = @('composeMs')
            AddedPlaceholders   = @()
            NewTemplate        = '[帧管线] 合成线程归属 — window={window}, frame={frame}, uiThreadId={uiThreadId}, composeThreadId={composeThreadId}'
            Reason             = 'composeMs 与 frame.pipeline.timing 的 composeMs 是同一帧的同一个值（逐字相同），本键只保留线程身份，避免「两处独立测量」的错觉。'
            Evidence           = 'SurfaceRefreshHost.cs:1462-1474 EmitComposeThreadEvidence 载荷仅 window/frame/uiThreadId/composeThreadId；startup-trace-1627 L124/L125 两行 composeMs 均为 2713.7。'
            Decided            = '2026-11-13'
        }
        @{
            MsgId              = 'SkinDecorator_material_summary'
            RemovedPlaceholders = @()
            AddedPlaceholders   = @('scope', 'folded')
            NewTemplate        = '[装饰器] 材质判定汇总（一次遍历一条，替代逐控件明细；内容未变则折叠） — scope={scope}, total={total}, applicable={applicable}, notApplicable={notApplicable}, pending={pending}, unresolved={unresolved}, resolved={resolved}, byType={byType}, byMaterial={byMaterial}, backdropMaterials={backdropMaterials}, backdropLayers={backdropLayers}, folded={folded}'
            Reason             = '汇总缺折叠闸：同一棵确定性子树无变更时被重复遍历，产出逐字段相同的汇总（不是同一批重发）。新增 scope（收口点）与 folded（折叠数回填），键 = scope|total|resolved|byType|byMaterial。'
            Evidence           = 'SkinDecorator.Material.cs FlushMaterialSummary；startup-trace-1627 L84(17.487) 与 L127(20.240) 字段逐个相同（total=16, applicable=10, notApplicable=6, byType=Button=5,EngineRenderControl=1,Label=6,Panel=4），两次采集相隔 2.75s，1s 窗口挡不住，故按键内容折叠。'
            Decided            = '2026-11-13'
        }
        # ── 字段改名（原字段名承载错误语义）：只改字段名，事实与顺序不动 ──
        @{
            MsgId              = 'surface.frame.compose.segments'
            RemovedPlaceholders = @('totalMs', 'cardsEngineMs')
            AddedPlaceholders   = @('segmentsSumMs', 'cardsPrimaryMs')
            NewTemplate        = '[帧管线] 合成分段耗时 — window={window}, frame={frame}, segmentsSumMs={segmentsSumMs}, pageMs={pageMs}, cardsPrimaryMs={cardsPrimaryMs}, cardsCpuMs={cardsCpuMs}, buildFaceMs={buildFaceMs}, fingerprintMs={fingerprintMs}, prepMs={prepMs}, cardLoopMs={cardLoopMs}, cardsRendered={cardsRendered}, cardsBatched={cardsBatched}, batchMs={batchMs}, tailMs={tailMs}, residualMs={residualMs}, gc0={gc0}, gc2={gc2}, allocKB={allocKB}'
            Reason             = '两个字段名承载错误语义：totalMs 实为「本方法内部各分段之和」（计时起点在 Compose 内部，不含调用方开销），却与 frame.pipeline.timing 的 composeMs（包住整个 Compose 调用的墙钟）同名，同一帧差 10.36ms 无法归因 ⇒ 改名 segmentsSumMs；cardsEngineMs 实为 Pick(...) 选中的主后端产面耗时，backend=cpu 时它是 CPU 产面成本而不是引擎成本 ⇒ 改名 cardsPrimaryMs。'
            Evidence           = 'SurfaceFrameComposer.cs Compose：segmentsMs = composeClock.Elapsed（起点在方法内）；cardsPrimaryMs 只在 backend.TryRender 一处累加，而 backend = Pick(...) 可为 Cpu。'
            Decided            = '2026-11-13'
        }
        @{
            MsgId              = 'surface.backdrop.layer.summary'
            RemovedPlaceholders = @('unchanged')
            AddedPlaceholders   = @('folded')
            NewTemplate        = '[表面] 分层背板汇总 — frame={frame}, cards={cards}, emitted={emitted}, folded={folded}, lowerNonEmpty={lowerNonEmpty}, version={version}, window={window}'
            Reason             = 'unchanged 实为「被折叠进 summary 的卡数」：非异常卡无条件 +1，与像素是否变化无关 ⇒ 改名 folded；要判「下层是否真变」必须另看裁片签名，不得复用本字段。'
            Evidence           = 'SurfaceFrameComposer.cs Compose：abnormal = cropDegraded is not null || face is null || (composite is not null && !putSucceeded)，其 else 分支执行 layerFolded++ 并写入本字段。'
            Decided            = '2026-11-13'
        },
        @{
            MsgId              = 'surface-frame-view-unavailable'
            RemovedPlaceholders = @('reason', 'action')
            AddedPlaceholders   = @('available', 'sourcePath', 'fingerprint', 'diagnostic')
            NewTemplate        = '[表面] 帧视图声明不可用 — view={view}, available={available}, sourcePath={sourcePath}, fingerprint={fingerprint}, diagnostic={diagnostic}'
            Reason             = 'fde 旧副本是陈旧模板（view/reason/action），从未由 fde 发射；Agent 发射的 5 字段版本才是真实载荷。本批把发射点收敛到 Frame（SurfaceFrameSourceDiagnostics），模板与载荷统一为声明事实五字段。'
            Evidence           = 'SkinDecoratorState.EnsureFrameSources → SurfaceFrameSourceDiagnostics.Report 载荷 new { view, available, sourcePath, fingerprint, diagnostic }；旧 reason/action 在全仓 .cs 零供值。'
            Decided            = '2026-11-30'
        },
        @{
            MsgId              = 'frame.pipeline.health'
            RemovedPlaceholders = @('composedDeliveries', 'delivered', 'emptyPresents')
            AddedPlaceholders   = @('emptyGeometryMismatch', 'emptyNoClient', 'emptyNoContent', 'emptyNoHost', 'emptyNoSnapshot', 'frameDispatched', 'framePresented')
            NewTemplate        = '[帧管线] 每拍结论 — window={window}, outcome={outcome}, produced={produced}, frameDispatched={frameDispatched}, trigger={trigger}, durationMs={durationMs}, fingerprint={fingerprint}, failure={failure}, failureDetail={failureDetail}, gatherLate={gatherLate}, gatherOverrunMs={gatherOverrunMs}, lateGatherBeats={lateGatherBeats}, lateGatherDelivered={lateGatherDelivered}, framePresented={framePresented}, presentRequests={presentRequests}, composedPresents={composedPresents}, emptyNoHost={emptyNoHost}, emptyNoSnapshot={emptyNoSnapshot}, emptyNoContent={emptyNoContent}, emptyGeometryMismatch={emptyGeometryMismatch}, emptyNoClient={emptyNoClient}, capturedCards={capturedCards}'
            Reason             = '同名异义拆分：delivered 实为「帧已派发到上屏段」，composedDeliveries 实为「上屏段真的贴出像素」；旧名让 delivered=true 与 composedDeliveries=0 同行互斥（2026-11-30 日志 L51）。emptyPresents 是空交付出口之和，求和后无法定位断点 ⇒ 拆成 NoHost/NoSnapshot/NoContent/GeometryMismatch/NoClient（几何不一致原与「真的无内容」共用 EmptyNoContent，无法判读）。'
            Evidence           = 'SurfaceRefreshHost.cs EmitCycleHealthRow：frameDispatched = report.Delivered；framePresented = present.Delivered；五出口取 PresentLedger.EmptyNoHost/EmptyNoSnapshot/EmptyNoContent/EmptyGeometryMismatch/EmptyNoClient；emptyGeometryMismatch 唯一写点 = SurfacePresentHost.EnsureComposite 的几何判据分支。'
            Decided            = '2026-11-30'
        },
        @{
            MsgId              = 'surface.compose.geometry_mismatch'
            RemovedPlaceholders = @('captured', 'live')
            AddedPlaceholders   = @('compared', 'mismatched', 'samples', 'total')
            NewTemplate        = '[表面] 合成几何不一致（快照采集几何 ≠ 当前控件几何；本拍不合成、不发布，控件按代次守卫自绘） — window={window}, frame={frame}, compared={compared}, mismatched={mismatched}, total={total}, cards={cards}, samples={samples}'
            Reason             = '旧字段 captured/live 是两个求和哈希：两侧换算口径不一致（发布侧多乘 96）使判据恒假，且哈希无法指出是哪张卡位移；改为逐卡同键集比较后，行内给出参与数/不一致数/累计数与差集样本（键 + 两侧 DIP 矩形），并把文案从「切片按已发布几何裁」更正为「本拍不合成、不发布」。'
            Evidence           = 'SurfaceGeometryCompare.Compare（逐卡比较 snapshot.Cards[key].Bounds 与 CardPx/Scale）；SurfacePresentHost.EnsureComposite 的几何分支；日志限频窗口 5s，total = GeometryMismatchCount 累计值。'
            Decided            = '2026-11-30'
        },
        @{
            MsgId              = 'surface.frame.composed'
            RemovedPlaceholders = @('backend', 'engineReady', 'planDegradationKinds', 'planDegradations')
            AddedPlaceholders   = @('engineAvailable', 'frameBackend')
            NewTemplate        = '[表面] 帧已合成 — window={window}, generation={generation}, cards={cards}, frameBackend={frameBackend}, ambient={ambient}, quality={quality}, engineAvailable={engineAvailable}, degradations={degradations}, degradationKinds={degradationKinds}, degradationSubjects={degradationSubjects}, glass={glass}, glassReason={glassReason}, glassRealized={glassRealized}, glassFidelity={glassFidelity}, blur={blur}'
            Reason             = 'backend={backend} 与 engineReady={engineReady} 同行被读成「引擎就绪即走引擎」，实际两者可合法并存（backend=cpu 是该帧实际后端，engineReady 是能力就绪）⇒ 改名 frameBackend / engineAvailable；planDegradations/planDegradationKinds 按声明算出的预期降级，没有任何消费者（像素与判据都由帧级 degradations 决定）⇒ 删除。'
            Evidence           = 'SurfaceFrameComposer.cs Compose 的 composed 载荷；2026-11-30 日志 L50/L57 两帧 planDegradations=31 与 planDegradationKinds 逐字相同。'
            Decided            = '2026-11-30'
        },
        @{
            MsgId              = 'ui_frame_facts'
            RemovedPlaceholders = @('converged', 'passes')
            AddedPlaceholders   = @('layoutConverged', 'layoutPasses', 'layoutRemaining', 'layoutScope', 'projectionPasses', 'projectionStable')
            NewTemplate        = '[UI] 帧事实（单事务终裁；明细见 Debug 键）— scope={scope}, controls={controls}, projected={projected}, changed={changed}, degraded={degraded}, layoutMs={layoutMs}, planMs={planMs}, appliedMs={appliedMs}, layoutScope={layoutScope}, layoutPasses={layoutPasses}, layoutRemaining={layoutRemaining}, layoutConverged={layoutConverged}, projectionPasses={projectionPasses}, targets={targets}, totalChanged={totalChanged}, projectionStable={projectionStable}, leafCalibrations={leafCalibrations}, degradedByReason={degradedByReason}, degradedSamples={degradedSamples}, themeChanged={themeChanged}, themeBytes={themeBytes}, themeViewers={themeViewers}, themeGlass={themeGlass}, anchorInside={anchorInside}, anchorLanded={anchorLanded}, anchorFallback={anchorFallback}, anchorCoords={anchorCoords}'
            Reason             = 'converged 与 passes 原先取自 LayoutProjectionStats，与 LayoutSystem 的 LayoutVerdict 是两个判据，曾同 scope 先报 remaining=33/passes=0 再报 converged=true（2026-11-30 日志 L27/L29）⇒ 收敛结论只保留 LayoutVerdict 投影（layoutScope/Passes/Remaining/Converged），投影度量改名 projectionPasses/projectionStable，禁同名两义。'
            Evidence           = 'UiKernelEntry.EmitFrameFacts 读 observed.LayoutVerdict；写入口 LayoutSystem.cs 的 LayoutVerdict.Of 后 UiKernelEntry.RecordLayoutVerdict。'
            Decided            = '2026-11-30'
        },
        # ── 2026-12-02 量测口径收敛（B0）：删重复采集 / 拆嵌套 / 作用域显名 ──
        @{
            MsgId              = 'surface.frame.timing.stage'
            RemovedPlaceholders = @('pumpCacheHits', 'pumpCards', 'pumpSubmits', 'composeGap')
            AddedPlaceholders   = @('p50PaintExclusiveMs', 'p95PaintExclusiveMs', 'windowComposeGap', 'droppedSamples')
            NewTemplate        = '[表面] 帧阶段耗时基线 — window={window}, scenario={scenario}, elapsedMs={elapsedMs}, generation={generation}, p50IntervalMs={p50IntervalMs}, p95IntervalMs={p95IntervalMs}, p50ComposeMs={p50ComposeMs}, p95ComposeMs={p95ComposeMs}, p50UiMs={p50UiMs}, p95UiMs={p95UiMs}, p50BackdropMs={p50BackdropMs}, p95BackdropMs={p95BackdropMs}, p50BlurMs={p50BlurMs}, p95BlurMs={p95BlurMs}, p50ComposeWindowMs={p50ComposeWindowMs}, p95ComposeWindowMs={p95ComposeWindowMs}, p50PresentWindowMs={p50PresentWindowMs}, p95PresentWindowMs={p95PresentWindowMs}, p50EmulatedFaceMs={p50EmulatedFaceMs}, p95EmulatedFaceMs={p95EmulatedFaceMs}, p50PaintMs={p50PaintMs}, p95PaintMs={p95PaintMs}, p50PaintExclusiveMs={p50PaintExclusiveMs}, p95PaintExclusiveMs={p95PaintExclusiveMs}, p50SubmitMs={p50SubmitMs}, p95SubmitMs={p95SubmitMs}, p50ReadbackMs={p50ReadbackMs}, p95ReadbackMs={p95ReadbackMs}, p50CopyMapMs={p50CopyMapMs}, p95CopyMapMs={p95CopyMapMs}, copyBytesBackdrop={copyBytesBackdrop}, copyBytesCompose={copyBytesCompose}, copyBytesPresent={copyBytesPresent}, copyBytesEmulated={copyBytesEmulated}, copyBytesReadback={copyBytesReadback}, allocBytes={allocBytes}, composeCount={composeCount}, deliveredCount={deliveredCount}, windowComposeGap={windowComposeGap}, degradeReasons={degradeReasons}, droppedSamples={droppedSamples}, emulatedFaceCount={emulatedFaceCount}, blurCalls={blurCalls}, blurPixels={blurPixels}, paintControls={paintControls}, presentWindows={presentWindows}, presentRegions={presentRegions}'
            Reason             = '① pumpCards/pumpCacheHits/pumpSubmits 与 surface.frame.account 的进程级泵计数逐拍重复，同一笔账两处报 ⇒ 从 stage 行删除，只留 account 一处；② 原名 composeGap 在 account 是进程口径（composed−freshDelivered）、在 stage 是窗口口径（本窗口 composeCount−deliveredCount），同名两义 ⇒ stage 改 windowComposeGap、account 改 processComposeGap；③ paint 是父阶段（含模拟面回退），阶段之和不能对账 ⇒ 新增 paintExclusive（= paint − emulatedFace），使 paint = paintExclusive + emulatedFace 可加闭合；④ 容量满丢样本原先不可见 ⇒ 新增 droppedSamples。'
            Evidence           = 'SurfaceRefreshHost.cs EmitFrameAccountCore 的 stage 载荷；SurfaceFrameStageAccount.RecordPaintExclusive 由 SurfacePaintSession.Paint 的 finally 供值（totalMs − 本次模拟面累计耗时）；Drain(windowId) 只清该窗口。pumpCards/pumpCacheHits/pumpSubmits 的供值方 SurfaceEngineFramePump.CardBeats/CacheHits/RenderRequests 仍由 surface.frame.account 读取。'
            Decided            = '2026-12-02'
        },
        @{
            MsgId              = 'surface.frame.account'
            RemovedPlaceholders = @('composeGap', 'composeGapReused')
            AddedPlaceholders   = @('processComposeGap', 'processComposeGapReused')
            NewTemplate        = '[表面] 帧账周期 — window={window}, counterScope={counterScope}, elapsedMs={elapsedMs}, advance={advance}, hold={hold}, halt={halt}, composeEntries={composeEntries}, composed={composed}, composeSkips={composeSkips}, composeAborted={composeAborted}, pumpBeats={pumpBeats}, pumpCards={pumpCards}, pumpCacheHits={pumpCacheHits}, pumpBoundaries={pumpBoundaries}, pumpSubmits={pumpSubmits}, frameDelivered={frameDelivered}, freshDelivered={freshDelivered}, presentEntries={presentEntries}, paintedBlits={paintedBlits}, presentRequests={presentRequests}, processComposeGap={processComposeGap}, processComposeGapReused={processComposeGapReused}, composeOpen={composeOpen}, composeOpenOldest={composeOpenOldest}, composeOpenNewest={composeOpenNewest}, composeGeneration={composeGeneration}, presentGeneration={presentGeneration}, composedGenerations={composedGenerations}, supersededGenerations={supersededGenerations}, fingerprintSame={fingerprintSame}, deliverySuperseded={deliverySuperseded}, glassOn={glassOn}, glassOff={glassOff}, glassOffReasons={glassOffReasons}, glassSlots={glassSlots}'
            Reason             = 'composeGap 在 account 行是进程级静态量的差（composed − freshDelivered），在 timing.stage 行是窗口级计数的差，同名不同口径会被读成同一指标 ⇒ 本行显名 processComposeGap/processComposeGapReused，与 stage 的 windowComposeGap 区分。仅改名，事实与取数不变。'
            Evidence           = 'SurfaceRefreshHost.cs EmitFrameAccountCore 载荷：processComposeGap = composed − SurfaceFrameHealth.FreshDeliveredFrames（均为进程静态累计）；processComposeGapReused = frameDelivered − FreshDeliveredFrames。'
            Decided            = '2026-12-02'
        },
        @{
            MsgId              = 'surface.frame.account.v2'
            RemovedPlaceholders = @()
            Reason             = '周期打印禁令：帧账改为主动采样（随 SurfaceFrameHealth 快照按需返回），不再存在定时器驱动的周期发射；整键退役。'
            Evidence           = 'SurfaceRefreshHost.BuildFrameAccountDetail（拉取式、无 Timer）/ SurfaceFrameHealth.SnapshotDetailFor；发射点已删除。'
            Decided            = '2026-12-07'
        },
        @{
            MsgId              = 'surface.frame.account'
            RemovedPlaceholders = @()
            Reason             = '上一代周期帧账键已被 surface.frame.account.v2 取代且无发射点；随主动采样改造一并退役，避免孤儿声明。'
            Evidence           = 'git grep surface.frame.account CsharpPrj：仅声明与文档引用，无源码发射点。'
            Decided            = '2026-12-07'
        },
        @{
            MsgId              = 'surface.frame.timing.stage'
            RemovedPlaceholders = @()
            Reason             = '周期打印禁令：阶段账 p50/p95 改为主动采样（SurfaceFrameStageAccount.Peek 并入健康快照），不再按 10s 周期发射。'
            Evidence           = 'SurfaceRefreshHost.StageDetail（Peek 只读）/ SurfaceFrameStageAccount.Peek 新增；Drain 发射路径删除。'
            Decided            = '2026-12-07'
        }
    )
}
