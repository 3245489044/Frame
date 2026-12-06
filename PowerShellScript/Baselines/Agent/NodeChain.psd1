@{
    Schema      = 'gate-baseline-v1'
    Mode        = 'shadow'
    Baseline    = 0
    Floor       = 1
    Description = '链完整性（NodeChain）：链计划单实现 / 同序冲突可见 / 原因码受控 / 槽文法单源。shadow：只报告不阻断；清 0 且 -SelfTest 5/5 命中后翻 enforce。'
    Recompute   = 'pwsh Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-NodeChain.ps1 -Check'
    FlipBy      = @{
        Date      = '2027-06-30'
        Criterion = 'NodeChain 实测违规=0 且 -SelfTest 5/5 命中，连续 2 个验证批无新增'
        Owner     = 'Agent.Presentation'
    }
}
