@{
    # 四视图投影清单（W3 单一真源）：每视图恰 1 个 projector；装配点恰 1（组合根）。
    Schema = 'projection-inventory-v1'
    Mode = 'enforce'
    ExpectedProjectors = 4
    ExpectedCreateHost = 2   # 1 定义（WorkflowViewProjections）+ 1 组合根调用（AgentOperationSegment）
    Views = @('TaskView', 'NodeView', 'HistoryView', 'ClineTranscript')
}
