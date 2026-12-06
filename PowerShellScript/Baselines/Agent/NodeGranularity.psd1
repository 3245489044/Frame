@{
    Schema      = 'gate-baseline-v1'
    Mode        = 'shadow'
    Baseline    = 0
    Floor       = 1
    Description = '节点粒度（NodeGranularity）：节点列表唯一粒度 = 轮（task live 源 = round-node）；过程域不得作节点源；轮查询定义/实现/调用点各 = 1；空集带空因码。shadow：只报告不阻断；清 0 并由 -SelfTest 8/8 命中后翻 enforce。'
    Recompute   = 'pwsh Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-NodeGranularity.ps1 -Check'
    FlipBy      = @{
        Date      = '2027-06-30'
        Criterion = 'NodeGranularity 实测违规=0 且 -SelfTest 8/8 命中，连续 2 个验证批无新增'
        Owner     = 'Agent.Presentation'
    }
}
