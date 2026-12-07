@{
    # 账本清单（W2 单一真源）：每域 canonical = 1；其余角色只允许 Snapshot / Projection / Index / Observation。
    # 判据载体 = 表名 + 写点（源码事实）；角色变更必须同批更新本文件（门禁 Check-LedgerSingle L2 对账）。
    Schema = 'ledger-inventory-v1'
    Mode = 'enforce'

    Domains = @(
        @{ Name = 'data'; Canonical = 'slice_*'; Role = 'Canonical'; WritePoints = @('SliceAppender') }
        @{ Name = 'task'; Canonical = 'workflow.event'; Role = 'Canonical'; WritePoints = @('SliceWorkflowStatePort') }
        @{ Name = 'node'; Canonical = 'workflow.event'; Role = 'Canonical'; WritePoints = @('SliceWorkflowStatePort') }
        @{ Name = 'history'; Canonical = 'workflow.event'; Role = 'Canonical'; WritePoints = @('SliceWorkflowStatePort') }
        @{ Name = 'conversation'; Canonical = 'workflow.event'; Role = 'Canonical'; WritePoints = @('SliceWorkflowStatePort') }
        @{ Name = 'commit-log'; Canonical = 'data_change_index'; Role = 'Canonical'; WritePoints = @('SliceDataChangeLog') }
        @{ Name = 'commit-log-legacy'; Canonical = 'data_change_log'; Role = 'Retired'; WritePoints = @() }
        @{ Name = 'task-snapshot'; Canonical = 'ur_tasks'; Role = 'Snapshot'; WritePoints = @('TaskSnapshotStatusService') }
        @{ Name = 'node-snapshot'; Canonical = 'ur_nodes'; Role = 'Snapshot'; WritePoints = @('NodeDomainPort') }
        # W8-3：历史/会话旧载体只作快照（W7.3 停写后转为归档/只读；canonical 仍是 workflow.event）。
        @{ Name = 'history-snapshot'; Canonical = 'ur_histories'; Role = 'Snapshot'; WritePoints = @('SqliteHistoryStore') }
        @{ Name = 'session-log-snapshot'; Canonical = 'ur_session_logs'; Role = 'Snapshot'; WritePoints = @('SqliteSessionTranscriptStore') }
        @{ Name = 'action-ledger'; Canonical = 'agent_action'; Role = 'Observation'; WritePoints = @('SliceActionSink') }
    )

    # W2 退场登记：commit-log 由 Index 退为「派生只读视图」的判据与期限（缺项 ⇒ 视为无判据）。
    Retirement = @(
        @{
            Item = 'commit-log-independent-write'
            Criterion = "search-repo 'AppendPendingAsync' 在 Agent src 的写点 = 0"
            FlipBy = @{ Date = '2026-12-31'; Owner = 'agent-workflow'; Reason = 'W2 读面切换到 slice 派生索引' }
        }
    )
}
