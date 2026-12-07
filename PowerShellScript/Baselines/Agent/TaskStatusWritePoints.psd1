@{
    # 任务状态写点清单（W7.1 单一真源）：状态事实唯一入口 = 提交端口；行 patch 是唯一的池内写残余。
    Schema = 'task-status-write-points-v1'
    Mode = 'enforce'
    ExpectedStateCommitCalls = 1      # TaskRowWriteService._stateCommit.CommitAsync
    ExpectedRowPatchCalls = 1         # TaskRowWriteService._pool.WriteStatusAsync（仅 fields != null）
    DirectWriteMarker = 'task_row_status_direct_write'   # 终态：全仓 0 命中
}
