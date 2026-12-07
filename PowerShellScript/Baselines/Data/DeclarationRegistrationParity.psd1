@{
    # ===== 声明/常量一致性门基线（守卫 = Environment\CentralTest\Tools\Gate\Data\Check-DeclarationRegistrationParity.ps1）=====
    # 判据载体 = round.ushar 的 id 行 vs RoundDomainKeys 的 PlacementId 常量（双向差集 = 0）。
    Schema = 'gate-baseline-v1'
    Gate   = 'DeclarationRegistrationParity'
    Source = 'Environment\CentralTest\Tools\Gate\Data\Check-DeclarationRegistrationParity.ps1'
    Mode   = 'enforce'

    # P3 正对照：声明位置数下限（当前 round-node + round-overlay）。
    MinDeclaredPlacements = @{
        Value   = 2
        Origin  = 'Derived'
        DueWhen = '新增轮域位置时同步上调；扫描面坍缩 ⇒ 红'
    }
}
