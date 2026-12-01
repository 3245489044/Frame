@{
    Schema      = 'gate-baseline-v1'
    Mode        = 'enforce'
    Baseline    = 0
    Description = 'S7：组合根（Agent.Launcher）与 ServicePorts 之外禁止直取 AgentServiceSlots 读侧 API。目标 = 0；当前为「先红」阶段（存量 238 点按批次构造注入收敛，棘轮只降不升）。'
    Recompute   = 'pwsh Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-ServiceSlotsEgress.ps1 -Check'
}
