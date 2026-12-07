@{
    # ===== 数据声明项消费点登记（DC4 的唯一数据源）=====
    # 判据：Config\runtime\*.ushar 每张表必须有「消费点」——C#/门禁读取该表名或读取其逻辑 id 常量；
    #       无法接线者须在 Dead 中显式给出理由（空理由 = 未判，判红）。
    # 载体纪律：Where 必须是仓库相对路径且文件存在，Consumer 必须是该文件中出现的字面 token
    #           （登记了但 token 不存在 ⇒ 判红；禁「声称接线」）。
    # 现状（2026-12-07）：deadlines 已由 DeadlineTableLoader 运行时消费；其余四张仅门禁消费；
    #           commit.steps / completion / delete-recipes / integrity 当前 0 消费（B1b/B1c 接线）。
    Schema    = 'data-declared-consumers-v1'
    Origin    = 'Derived'
    MinTables = 8

    Tables = @(
        @{ File = 'deadlines.ushar'; Consumer = 'Ids.RuntimeDeadlines'; Where = 'Projects\Plug\Agent\src\Agent.Axioms\Runtime\DeadlineTableLoader.cs' }
        @{ File = 'termination.ushar'; Consumer = 'termination.ushar'; Where = 'Environment\CentralTest\Tools\Gate\Data\Check-DataKernelTables.ps1' }
        @{ File = 'mechanism.ushar'; Consumer = 'mechanism.ushar'; Where = 'Environment\CentralTest\Tools\Gate\Data\Check-DataKernelTables.ps1' }
        @{ File = 'data.change.machine.ushar'; Consumer = 'data.change.machine.ushar'; Where = 'Environment\CentralTest\Tools\Gate\Data\Check-DataKernelTables.ps1' }
        @{ File = 'data.vocabulary.ushar'; Consumer = 'data.vocabulary.ushar'; Where = 'Environment\CentralTest\Tools\Gate\Data\Check-DataKernelTables.ps1' }
    )

    # 显式免接线（须给理由）。接线完成后必须删除条目（棘轮：只减不增）。
    Dead = @{}
}
