@{
    # ===== BuildDecisionReuse 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BuildDecisionReuse.ps1）=====
    # 事实行 = @{ Value; Origin; DueWhen }（GateBaselines U9/U11）；消费端一律读 .Value。
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildDecisionReuse'

    # 一次启动恰一次判定（P2 单次判定）：决策符号调用点上限。
    MaxDecideCallSites = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    # plans\<planId>.json 不可变：写点上限。
    MaxPlanWrites = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
}
