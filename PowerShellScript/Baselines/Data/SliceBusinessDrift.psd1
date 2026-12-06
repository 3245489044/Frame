@{
    # ===== 账实漂移门基线（S10；守卫 = Environment\CentralTest\Tools\Gate\Data\Check-SliceBusinessDrift.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'SliceBusinessDrift'
    Source = 'Environment\CentralTest\Tools\Gate\Data\Check-SliceBusinessDrift.ps1'
    Mode   = 'shadow'
    FlipBy = @{ Date = '2027-03-31'; Criterion = 'B5 键集+抽样实测 false positive = 0 后翻 enforce'; Owner = 'storage-refactor' }

    # 每源取样键数（键集 + 抽样；-Full 全量须授权，不在本基线内）。
    SampleLimit = @{
        Value   = 200
        Origin  = 'Derived'
        DueWhen = '全表对账成本超标时按实测下调；上调须附耗时证据'
    }
}
