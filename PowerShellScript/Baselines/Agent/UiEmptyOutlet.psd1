@{
    # ===== 空态出口基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Declarations\Check-EmptyReasonLiveness.ps1）=====
    # 语义：空态文案只允许两种来源 —— ① 受控原因码（UiReasonCodes → UiReasonCatalog.Text）
    #   ② 结构空态（无失败语义，如「无节点数据」）且在此逐条登记。
    #   新增条目 = 改基线（可见审阅）；删除条目须同批销账（基线残留 ⇒ 红）。
    Schema = 'gate-baseline-v1'
    Gate   = 'EmptyReasonLiveness'

    DeclaredEmptyKeys = @{
        Value = @(
            'Ui\Views\Projection\ActorObservationViewProjector.cs|text_empty_actor'
            'Ui\Views\Rendering\ConversationPageRenderer.cs|text_empty_node_readonly'
            'Ui\Views\Rendering\ConversationPageRenderer.cs|text_empty_history_region'
            'Ui\Views\Rendering\ConversationPageRenderer.cs|text_empty_task_list'
            'Ui\Views\Rendering\ConversationRendererFactory.cs|text_empty_session'
        )
        Origin = 'Derived'
        DueWhen = ''
    }
}
