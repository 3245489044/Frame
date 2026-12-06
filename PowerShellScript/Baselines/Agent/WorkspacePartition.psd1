@{
    Schema     = 'gate-baseline-v1'
    Mode       = 'shadow'
    Baseline   = 0
    Floor      = 1
    Description = 'workspace-parts 声明面结构违规数（字段齐备 / kind 不变量 / source 唯一 / region 与 placement 值域）。shadow：只报告不阻断；翻 enforce 前须先清 0 并由 Check-WorkspacePartition -SelfTest 负对照命中。'
    Recompute  = 'pwsh Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-WorkspacePartition.ps1 -Check'
    FlipBy     = @{
        Date      = '2027-06-30'
        Criterion = 'WorkspacePartition 实测违规=0 且 -SelfTest 负对照命中，连续 2 个验证批无新增'
        Owner     = 'Agent.Declaration'
    }
}
