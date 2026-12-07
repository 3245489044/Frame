@{
    # ===== 数据声明项消费点登记（DC4 的唯一数据源）=====
    # 判据：Config\runtime\*.ushar 每张表必须有「消费点」——C#/门禁读取该表名或读取其逻辑 id 常量；
    #       无法接线者须在 Dead 中显式给出理由（空理由 = 未判，判红）。
    # 载体纪律：Where 必须是仓库相对路径且文件存在，Consumer 必须是该文件中出现的字面 token
    #           （登记了但 token 不存在 ⇒ 判红；禁「声称接线」）。
    # 现状（2026-12-08 第二轮）：deadlines/termination/commit.steps/delete-recipes/data.change.machine 已由运行期消费；
    #           integrity/mechanism 由门禁消费；completion 待入口轮残留实查端口（Dead 已登记）。
    Schema    = 'data-declared-consumers-v1'
    Origin    = 'Derived'
    MinTables = 8

    Tables = @(
        @{ File = 'deadlines.ushar'; Consumer = 'Ids.RuntimeDeadlines'; Where = 'Projects\Plug\Agent\src\Agent.Axioms\Runtime\DeadlineTableLoader.cs' }
        @{ File = 'termination.ushar'; Consumer = 'ITerminationSurface'; Where = 'Projects\Plug\Agent\src\Agent.Modules\Framework\Round\RoundNodeSettlement.cs' }
        @{ File = 'data.change.machine.ushar'; Consumer = 'IChangeMachine'; Where = 'Projects\Plug\Agent\src\Agent.Operation\Agent.Operation.Adapters\Data\SliceDataChangeLog.cs' }
        @{ File = 'mechanism.ushar'; Consumer = 'mechanism.ushar'; Where = 'Environment\CentralTest\Tools\Gate\Data\Check-DataKernelTables.ps1' }
        @{ File = 'commit.steps.ushar'; Consumer = 'ICommitStepPlan'; Where = 'Projects\Plug\Agent\src\Agent.Operation\Agent.Operation.Adapters\Data\DataGateway.Commit.cs' }
        @{ File = 'delete-recipes.ushar'; Consumer = 'IDeletePolicy'; Where = 'Projects\Plug\Agent\src\Agent.Core\Data\Store\Delete\StoreDeleteCatalog.cs' }
        @{ File = 'integrity.ushar'; Consumer = 'integrity.ushar'; Where = 'Environment\CentralTest\Tools\Gate\Data\Check-SliceIntegrity.ps1' }
        @{ File = 'data.vocabulary.ushar'; Consumer = 'data.vocabulary.ushar'; Where = 'Environment\CentralTest\Tools\Gate\Data\Check-DataKernelTables.ps1' }
        @{ File = 'completion.ushar'; Consumer = 'ICompletionPolicy'; Where = 'Projects\Plug\Agent\src\Agent.Launcher\AgentUi\Core\Functions\TaskPool\TaskPoolPorts.cs' }
    )

    # 显式免接线（须给理由）。接线完成后必须删除条目（棘轮：只减不增）。
    Dead = @{}
}
