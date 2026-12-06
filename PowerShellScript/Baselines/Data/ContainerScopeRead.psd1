@{
    # ===== 容器读形态门基线（守卫 = Environment\CentralTest\Tools\Gate\Data\Check-ContainerScopeRead.ps1）=====
    # 报告档（B0）；B3 接线 AllRounds 后翻 enforce。
    Schema = 'gate-baseline-v1'
    Gate   = 'ContainerScopeRead'
    Source = 'Environment\CentralTest\Tools\Gate\Data\Check-ContainerScopeRead.ps1'
    Mode   = 'shadow'
    FlipBy = @{ Date = '2027-03-31'; Criterion = 'B3 CleanupRoundResidueAsync 改 Scope=AllRounds 后翻 enforce（目标 0）'; Owner = 'storage-refactor' }

    # 无 AllRounds 作用域的 placement 读数（B0 实测 0：当前清理路径未命中 PlacementIds 形态）。
    NoRoundPlacementReads = @{
        Value   = 0
        Origin  = 'Debt'
        DueWhen = 'B3 清理路径改 AllRounds 后保持 0（只降不升）'
    }
}
