@{
    # ===== AssemblyStepSpans 门禁基线（单源；守卫 = CentralTest\Tools\Gate\Agent\Composition\Check-AssemblyStepSpans.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'AssemblyStepSpans'

    # 判据面下限（防取数面漂移导致假绿）：S1 进入落点(1) + S2 双向耗时(1) + S3 静默看门狗(1) + S4 词表合法(1)
    MinChecks = @{ Value = 4; Origin = 'Derived'; DueWhen = '装配步骤/日志键增删时同步；只减不增须给理由' }
}
