@{
    Schema     = 'gate-baseline-v1'
    Mode       = 'shadow'
    Baseline   = 19
    Floor      = 15
    Description = 'Agent 渲染/模块层的位置字面量数（task-node|task-nodes|round-node|session-view|process-node|archive-raw|raw-node|resource-node）。棘轮只降不升；Operation 内 loc 端口定义=1、DeclaredPlacementResolver 构造=0。'
    Recompute  = 'pwsh Environment\CentralTest\Tools\Gate\Agent\Contract\Check-LocInversion.ps1 -Check'
    FlipBy     = @{
        Date      = '2027-06-30'
        Criterion = 'LocInversion 实测计数 ≤ Floor(15) 且 -SelfTest 命中，连续 2 个验证批无新增'
        Owner     = 'Agent.Contract'
    }
}
