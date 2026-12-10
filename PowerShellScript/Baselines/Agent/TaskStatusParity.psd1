@{
    # 任务状态词表对账基线（TaskStatusParity）：终态集合 + HSM 终态→池终态映射 + 词表闭集。
    # 判据载体 = 源码静态事实（枚举成员 / 矩阵 label / HSM terminal:true / 删除回执字面量）。
    Schema = 'task-status-parity-v1'

    EnumFile = 'Frame\CsharpPrj\Share\Orchestration\TaskStatusPool\TaskPool\TaskExecutionStatus.cs'
    SemanticsFile = 'Frame\CsharpPrj\Share\Orchestration\TaskStatusPool\TaskPool\TaskStatusSemantics.cs'
    PoolFile = 'Frame\CsharpPrj\Share\Orchestration\TaskStatusPool\TaskPool\TaskPool.cs'
    SnapshotServiceFile = 'Frame\CsharpPrj\Share\Orchestration\TaskStatusPool\TaskPool\TaskSnapshotStatusService.cs'
    MatrixFile = 'Projects\Plug\Agent\Config\decisions\task.status.ushar'
    HsmStatesFile = 'Projects\Plug\Agent\src\Agent.Contract\Runtime\StateMachine\AgentTaskMachineStates.cs'
    HsmDefinitionFile = 'Projects\Plug\Agent\src\Agent.Contract\Runtime\StateMachine\AgentTaskMachineDefinition.cs'
    DeletionContractFile = 'Projects\Plug\Agent\src\Agent.Contract\Runtime\TaskPool\ITaskControlPort.cs'

    # 池枚举终态（唯一集合；TaskStatusSemantics.IsTerminal 必须逐项体现）。
    EnumTerminal = @('Completed', 'Faulted', 'Cancelled')

    # HSM 终态叶子（常量名）→ 池终态。ClosedWithAbandonment 属失败（部分工作在飞被抛弃）。
    HsmTerminalMap = @{
        Succeeded            = 'Completed'
        Failed               = 'Faulted'
        Cancelled            = 'Cancelled'
        ClosedWithAbandonment = 'Faulted'
    }

    # 删除回执词表（删除域，非执行终态）：只约束「不得混入执行状态词」，不要求与执行终态相等。
    DeletionVocabulary = @('Committed', 'NotFound', 'Rejected', 'Skipped', 'Unknown')

    # 执行状态受控全词表（展示矩阵必须全覆盖）。
    StatusVocabulary = @('NotStarted', 'Running', 'Paused', 'Completed', 'Faulted', 'Cancelled')
}
