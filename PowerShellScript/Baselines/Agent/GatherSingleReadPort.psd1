@{
    # ===== GatherSingleReadPort 门禁基线（单源；守卫 = Tools\Gate\Agent\Gather\Check-GatherSingleReadPort.ps1）=====
    # 棘轮（只降不升）：ConversationTreeProjection.ReadAsync 的 UI 直读调用点上限。
    # 现状（B2 切快照后）= 3：ConversationTreeReadModel 适配器 / UiDomainPorts / ConversationViewService.Read。
    # 新增直读必须改走 RelationsSnapshotSource（单一关系快照读实现）。
    Schema        = 'gate-baseline-v1'
    Gate          = 'GatherSingleReadPort'
    TreeReadCalls = @{ Value = 3; Origin = 'Derived'; DueWhen = 'B3 收敛后继续下降；只降不升' }
}
