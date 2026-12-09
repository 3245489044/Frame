@{
    # ===== DeclarationParseCoverage 门禁基线（单源；守卫 = Gate\Declarations\Check-DeclarationParseCoverage.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'DeclarationParseCoverage'

    # C3 正对照：Config 根下 .ushar 声明件数下限（2026-12-09 实测 148）
    DeclarationCount = @{ Value = 148; Origin = 'Derived'; DueWhen = '' }
}
