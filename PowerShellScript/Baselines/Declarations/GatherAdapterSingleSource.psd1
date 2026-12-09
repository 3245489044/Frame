@{
    # ===== GatherAdapterSingleSource 门禁基线（单源；守卫 = Gate\Declarations\Check-GatherAdapterSingleSource.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'GatherAdapterSingleSource'

    # S3 正对照：显式 read-adapter 的 [Gather] 段数下限（2026-12-09 实测 24）
    AdapterDeclaredCount = @{ Value = 24; Origin = 'Derived'; DueWhen = '' }
}
