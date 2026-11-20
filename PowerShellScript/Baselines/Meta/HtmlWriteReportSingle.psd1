@{
    # ===== HtmlWriteReportSingle 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Meta\Check-HtmlWriteReportSingle.ps1）=====
    # 语义：写回观测单出口（C5）。一次写回恰一条 HtmlWriteReport；失败明细行只准下降。
    Schema = 'gate-baseline-v1'
    Gate   = 'HtmlWriteReportSingle'

    ExactReportEmissions = @{
        Value   = 1
        Origin  = 'Verdict'
        DueWhen = '出现第二发射点即红（单出口约束）'
    }

    MaxWritebackEmissions = @{
        Value   = 43
        Origin  = 'Debt'
        DueWhen = 'M4 观测收口后按批下降（其余点降 Debug）'
    }
}
