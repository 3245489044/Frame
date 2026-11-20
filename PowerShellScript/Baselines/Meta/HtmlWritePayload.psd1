@{
    # ===== HtmlWritePayload 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Meta\Check-HtmlWritePayload.ps1）=====
    # 语义：跨层 HTML 字符串载荷构造点（C1/S1）。目标 = 0（结构化载荷），当前为现状实测（棘轮只降不升）。
    Schema = 'gate-baseline-v1'
    Gate   = 'HtmlWritePayload'

    MaxSites = @{
        Value   = 8
        Origin  = 'Debt'
        DueWhen = 'M3 单写切换后按批下降；M5 目标 = 0（HTML 字符串不跨进程）'
    }

    MinFiles = @{
        Value   = 7000
        Origin  = 'Derived'
        DueWhen = ''
    }
}
