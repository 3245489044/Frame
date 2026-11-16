@{
    # ===== BuildPlanClosure 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BuildPlanClosure.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildPlanClosure'

    # 闭包工程数下限：0 表示「无标的构建」⇒ 判据不可采信（空集不是通过）。
    MinProjects = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
}
