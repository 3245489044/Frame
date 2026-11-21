@{
    # ===== 流 ↔ 聚拢视图对齐（门禁 FlowViewParity 的唯一数据源）=====
    # 语义：一次「流运行」读取的数据面必须写成声明（view 的 needs / 上游 step 的 outports），
    #   否则该入参就是「自由变量」——只能靠人记，编译期无人判（判据见 Check-FlowViewParity.ps1）。
    # 链接真源 = Config 声明面（本文件不再承载链接，防双真源）：
    #   [Flow] X: … | view=<viewKey>                      —— 该流的上下文由哪个视图提供
    #   [Node] N: … | in=<入参>:<来源>,…                  —— 来源 ∈ {caller, upstream, <view need 名>}
    # 本文件只承载：扫描面下限、零豁免函数集、未绑定流棘轮（Origin=Debt ⇒ 必须带 DueWhen）。
    # 纪律：canonical = 小写 + `_`→`-`；禁同义词推断（映射必须显式写在 [Node] in= 里）。
    Schema = 'flow-view-parity-v1'

    # 正对照下限（面坍缩 ⇒ 判据不可信）：实测 46 flow / 22 view（2026-11-21）
    MinFlows = @{ Value = 46; Origin = 'Derived' }
    MinViews = @{ Value = 22; Origin = 'Derived' }

    # 集合端口保留标记（如 nodes.*）：不是具名键，跳过具名对账
    ReservedPortTokens = @('nodes.*')

    # 零豁免函数集：消费上下文数据面的函数所在流必须有 view 链接（不得以基线容留）
    RequireBindingForFns = @('context_prompt')

    # 未绑定流（只降不升）：新增未登记 ⇒ 红；登记项在扫描面消失 ⇒ 红（须同批销账）。
    UnboundFlows = @(
        @{ Key = 'Projects/Plug/Agent/Config/workflows/attribution/attribution.ushar#NodeAttribution'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/attribution/round-attribution.ushar#RoundAttribution'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/attribution/session-attribution.ushar#SessionNodeAttribution'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/attribution/session-productions.ushar#SessionProductions'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/capability/capability-forge.ushar#CapabilityForge'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/capability/cost-accounting.ushar#CostAccounting'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/capability/ps-action.ushar#PsAction'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/context/context-projection.ushar#ContextProject'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/context/read-in.ushar#ResourceReadIn'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/context/signal-intake.ushar#SignalIntake'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/foundation/work.ushar#WorkFoundation'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/governance/RuntimeGovernance.ushar#RoundExecute'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/governance/RuntimeGovernance.ushar#RoundLease'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/governance/RuntimeGovernance.ushar#RoundRun'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/governance/RuntimeGovernance.ushar#RuntimeRun'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/graph/graph-rebuild.ushar#GraphRebuild'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/graph/relation-apply.ushar#RelationApply'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/history/history-append.ushar#HistoryAppend'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/history/history-compose.ushar#HistoryCompose'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/history/history-detach.ushar#HistoryDetach'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/history/history-merge.ushar#HistoryMerge'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/history/history-ops.ushar#HistoryOps'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/history/history-segment.ushar#HistorySegment'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/region/agent-run-region.ushar#AgentRunRegion'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/region/agent-run-region.ushar#AgentRunRound'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/region/agent-run-trunk.ushar#AgentRunTrunk'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/region/conversation-send-region.ushar#ConversationSendRegion'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/region/conversation-send-region.ushar#ConversationSendRound'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/session/agent-loop.ushar#AgentLoop'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/session/collect-analyze-act.ushar#CollectAnalyzeAct'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/session/session-answer.ushar#SessionAnswer'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/session/session-cline.ushar#SessionCline'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/session/session-history.ushar#SessionHistory'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/session/session-lifecycle.ushar#SessionLifecycle'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/session/stateless-answer.ushar#StatelessAnswer'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/task/task-advance.ushar#TaskAdvance'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/task/task-compose.ushar#TaskCompose'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/task/task-lifecycle.ushar#TaskLifecycle'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/task/task-provision.ushar#TaskProvision'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/transfer/result-writeback.ushar#ResultWriteback'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/transfer/tool-face.ushar#ToolFaceAssembly'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/transfer/transfer-contribute.ushar#TransferContribute'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/transfer/transfer-dispatch.ushar#TransferDispatch'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
        @{ Key = 'Projects/Plug/Agent/Config/workflows/ui/ui-declaration.ushar#UiDeclaration'; Reason = 'no-view-binding'; Origin = 'Debt'; DueWhen = 'P2：流运行期吃 Gather 后销账' }
    )
}

