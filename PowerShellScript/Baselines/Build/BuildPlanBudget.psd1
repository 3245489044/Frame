@{
    # ===== BuildPlanBudget 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Build\Check-BuildPlanBudget.ps1）=====
    # 事实行 = @{ Value; Origin; DueWhen }（GateBaselines U9/U11）；消费端一律读 .Value。
    # 语义：代价上限由**声明面**给出（禁脚本内默认值/常量）——改额度 = 改此行，属判据变更。
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildPlanBudget'

    # 全链路预算（ms）：口径 = gates.json totals.total_ms（动作入口 → 快照/预算落盘，含判定链）。
    # 取值口径 = 常态收敛场景实测 p90 × 1.2；待 P0-2（125/98 常态复测）出数后按下式重定，禁凭手感调。
    BudgetMs = @{ Value = 180000; Origin = 'Derived'; DueWhen = 'P0-2 复测出数后按 p90×1.2 重定' }
}
