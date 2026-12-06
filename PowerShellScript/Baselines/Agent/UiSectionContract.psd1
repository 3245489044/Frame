@{
    Description = '分区渲染契约（UiSectionContract）：默认 shadow（F3 声明期），F4 接入完成后翻 enforce。'
    Mode        = 'shadow'
    MinCallSites = 1
    FlipBy       = @{
        Date      = '2027-06-30'
        Criterion = 'UiSectionContract 实测分区调用点 ≥ MinCallSites 且门禁 -SelfTest 命中'
        Owner     = 'Agent.UI'
    }
}
