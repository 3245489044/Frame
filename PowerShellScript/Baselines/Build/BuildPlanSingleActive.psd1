@{
    # ===== BuildPlanSingleActive 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BuildPlanSingleActive.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildPlanSingleActive'

    # 唯一活动计划文件名（Build\ 顶层；历史计划只进 plans\history\）。
    ActiveFileName = @{ Value = 'build.entry.ushar'; Origin = 'Derived'; DueWhen = '' }
}
