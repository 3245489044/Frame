@{
    # ===== GatherDuplicateKeys 门禁基线（单源；守卫 = Gate\Declarations\Check-GatherDuplicateKeys.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'GatherDuplicateKeys'

    # D3 正对照：聚拢声明段的实测规模下限（2026-12-09 实测 24 段 / 88 family / 121 shaping）
    GatherCount = @{ Value = 24; Origin = 'Derived'; DueWhen = '' }
    FamilyLineCount = @{ Value = 88; Origin = 'Derived'; DueWhen = '' }
    ShapingLineCount = @{ Value = 121; Origin = 'Derived'; DueWhen = '' }
}
