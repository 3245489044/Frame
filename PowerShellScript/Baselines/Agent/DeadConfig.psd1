@{
    # ===== DeadConfig 门禁基线（单源；守卫 = Operation\DSL\Agent\Contract\Check-DeadConfig.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'DeadConfig'

    # 判据面下限：声明键消费(1) + 配置键消费(1) + 正负对照(1)
    MinChecks = @{ Value = 3; Origin = 'Derived'; DueWhen = '新增配置键时同步（新增无消费键必红）' }
}
