@{
    Description = '渲染面文案单源（RenderLiteralLabel）：汉字字面量 = 0 ∧ loc 调用 ≥ 1。默认 shadow（先观测），门禁稳定后翻 enforce。'
    Mode        = 'shadow'
    MinFiles    = 2
    FlipBy      = @{
        Date      = '2027-06-30'
        Criterion = 'RenderLiteralLabel 实测汉字字面量=0 ∧ loc 调用 ≥ MinFiles，门禁 -SelfTest 命中'
        Owner     = 'Agent.UI'
    }
}
