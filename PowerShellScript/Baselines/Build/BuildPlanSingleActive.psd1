@{
    # ===== BuildPlanSingleActive 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BuildPlanSingleActive.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildPlanSingleActive'

    # 活动计划文件名（Build\ 顶层，各 kind 至多 1 份；历史计划只进 plans\history\）。
    #   change = 人工改动计划（状态机 + 作用域判据）
    #   launch = 启动器生成的构建票据（kind=launch；不归档、不参与改动越界判定）
    ActiveFileNames = @{ Value = @('build.entry.ushar', 'launch.entry.ushar'); Origin = 'Derived'; DueWhen = '' }
}
