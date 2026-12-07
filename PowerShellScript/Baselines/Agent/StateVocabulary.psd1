@{
    Schema = 'state-vocabulary-v1'
    Note   = '生命周期词表登记（投影词表白名单）：新增同类词表须先登记并给出投影点'

    Vocabularies = @(
        @{ Name = 'TaskExecutionStatus'; Owner = 'Share.TaskStatusPool.TaskPool'; Role = 'Pool' }
        @{ Name = 'LiveRunStage'; Owner = 'Agent.Contract.Runtime'; Role = 'Live' }
        @{ Name = 'RunStateStage'; Owner = 'Modules.DeclarativeDataflow.RunState'; Role = 'Projection' }
        @{ Name = 'AgentRunStatus'; Owner = 'Agent.State.Runtime'; Role = 'Execution' }
        @{ Name = 'TurnStage'; Owner = 'Agent.Contract.Runtime.Turns'; Role = 'TurnProjection' }
        @{ Name = 'TurnTerminal'; Owner = 'Agent.Contract.Runtime.Turns'; Role = 'TurnTerminal' }
        @{ Name = 'LeafStage'; Owner = 'Agent.Contract.Runtime.StateMachine'; Role = 'LeafProjection' }
    )

    ProjectionPoints = @(
        'Projects\Plug\Agent\src\Agent.Contract\Runtime\StateMachine\AgentTaskStageProjection.cs'
        'Projects\Plug\Agent\src\Agent.Core\Engine\Loops\AgentTaskSnapshotProjection.cs'
    )
}