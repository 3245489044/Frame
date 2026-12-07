@{
    # ===== 破坏性动作证据门基线（S11；守卫 = Environment\CentralTest\Tools\Gate\Data\Check-SliceActionEvidence.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'SliceActionEvidence'
    Source = 'Environment\CentralTest\Tools\Gate\Data\Check-SliceActionEvidence.ps1'
    Mode   = 'enforce'

    # 最近提交扫描数（不做全历史扫描）。
    ScanCommits = @{
        Value   = 200
        Origin  = 'Derived'
        DueWhen = '窗口需扩大时按诊断证据上调；常态 200'
    }
}
