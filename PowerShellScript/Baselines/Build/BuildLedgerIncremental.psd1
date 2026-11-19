@{
    # ===== BuildLedgerIncremental 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BuildLedgerIncremental.ps1）=====
    # 事实行 = @{ Value; Origin; DueWhen }（GateBaselines U9/U11）；消费端一律读 .Value。
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildLedgerIncremental'

    # counts.shardsChanged/shardsWritten 必填（缺字段 = 判据不可判定，不压平为通过）。
    RequireShardCounts = @{ Value = $true; Origin = 'Derived'; DueWhen = '' }
    # manifest.json 存在时，指针与 shards\ 实存自洽。
    RequireManifestConsistency = @{ Value = $true; Origin = 'Derived'; DueWhen = '' }
}
