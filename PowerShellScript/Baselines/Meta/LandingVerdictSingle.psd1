@{
    # ===== LandingVerdictSingle 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Meta\Check-LandingVerdictSingle.ps1）=====
    # 语义：落地裁决单点（C4）。编排层禁再用 UiWriteStatus 枚举自判；延迟重试只准下降。
    Schema = 'gate-baseline-v1'
    Gate   = 'LandingVerdictSingle'

    MaxStatusJudgementsInOrchestration = @{
        Value   = 0
        Origin  = 'Verdict'
        DueWhen = '有第二判定点即红（无宽限期）'
    }

    MaxRetryDelaysInOrchestration = @{
        Value   = 2
        Origin  = 'Debt'
        DueWhen = 'M3 完成后降为 0（重试归 Host/Transport）'
    }

    # 写实现层「Applied ∪ Partial 当落地/成功」（ERR-1/ERR-2）：零容差。
    MaxPartialAsAppliedInWrite = @{
        Value   = 0
        Origin  = 'Verdict'
        DueWhen = '出现第二口径即红（无宽限期；Write 层只准读 UiLandingVerdictRule）'
    }
}
