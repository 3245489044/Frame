@{
    Description = '内联编辑手势（InlineEditGesture）：默认 shadow（先观测），门禁与负对照稳定后翻 enforce。'
    Mode        = 'shadow'
    FlipBy      = @{
        Date      = '2027-06-30'
        Criterion = 'Check-InlineEditGesture -Check 实测违规=0 且 -SelfTest 负对照命中，连续 2 个验证批无新增'
        Owner     = 'Agent.UI'
    }
}
