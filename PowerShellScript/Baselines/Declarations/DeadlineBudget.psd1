@{
    # ===== DeadlineBudget 门禁基线（单源；守卫 = Gate\Declarations\Check-DeadlineBudget.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'DeadlineBudget'

    # C3 正对照：budget.<scope> 条数下限（2026-12-09 实测 11）
    ScopeCount = @{ Value = 11; Origin = 'Derived'; DueWhen = '' }
}
