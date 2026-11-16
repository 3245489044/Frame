@{
    # ===== BuildPlanScope 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BuildPlanScope.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildPlanScope'

    # 恒允许写面（计划自身产物/状态迁移/归档）：不属于任何工程目录，但由框架单写。
    AlwaysAllowed = @{
        Value   = @(
            'Build\build.entry.ushar'
            'Build\launch.entry.ushar'
            'BuildOutput\build-plan'
            'Build\plans\history'
        )
        Origin  = 'Derived'
        DueWhen = ''
    }
}
