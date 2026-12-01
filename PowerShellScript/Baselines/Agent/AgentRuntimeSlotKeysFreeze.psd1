@{
    Schema      = 'gate-baseline-v1'
    Mode        = 'enforce'
    Baseline    = 30
    Description = 'S7：RuntimeSlotKey<T>/InstanceRuntimeSlotKey<T> 字段声明数冻结（禁止新增引用）。当前 30；棘轮只降不升。'
    Recompute   = 'pwsh Environment\CentralTest\Tools\Gate\Agent\Runtime\Check-AgentRuntimeSlots.ps1 -Check'
}
