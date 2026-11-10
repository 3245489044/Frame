@{
    # ===== NoNoneToken 门禁基线（单源；守卫 = Operation\DSL\Agent\Contract\Check-NoNoneToken.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'NoNoneToken'

    # 判据面下限（防取数面漂移导致假绿）：接缝文件在位(1) + 字面量=0(1) + 正负对照(1)
    MinChecks = @{ Value = 3; Origin = 'Derived'; DueWhen = '接缝文件增删时同步；只减不增须给理由' }
}
