@{
    # 任务状态写点清单（W7.1 单一真源）：状态事实唯一入口 = 提交端口；行 patch 已并入协调器。
    Schema = 'task-status-write-points-v1'
    ExpectedStateCommitCalls = 1      # TaskRowWriteService._stateCommit.CommitAsync
    ExpectedRowPatchCalls = 0         # 禁 TaskRowWriteService 直调 _pool.WriteStatusAsync
    ExpectedRowUpdateCalls = 1        # TaskRowWriteService._pool.UpdateRowAsync（协调器 Upsert）
    DirectWriteMarker = 'task_row_status_direct_write'   # 终态：全仓 0 命中
}
