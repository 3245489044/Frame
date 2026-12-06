@{
    Schema     = 'gate-baseline-v1'
    Mode       = 'shadow'
    Baseline   = 0
    Floor      = 1
    Description = '工作台页作用域结构违规数（页状态按「焦点×实体」分桶 / 禁裸字符串取桶 / 死字段已删 / 清零点齐备 / 键类型单定义）。shadow：只报告不阻断；翻 enforce 前须先清 0 并由 Check-WorkspacePageScope -SelfTest 负对照命中。'
    Recompute  = 'pwsh Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-WorkspacePageScope.ps1 -Check'
    FlipBy     = @{
        Date      = '2027-06-30'
        Criterion = 'WorkspacePageScope 实测违规=0 且 -SelfTest 负对照命中，连续 2 个验证批无新增'
        Owner     = 'Agent.Declaration'
    }
}
