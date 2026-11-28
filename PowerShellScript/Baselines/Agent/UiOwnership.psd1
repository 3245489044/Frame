@{
    # UI 声明所有权棘轮（Check-UiOwnership.ps1 的唯一数值来源）
    # 口径：仓库内「UI 声明文件」总数与落在 Projects\Card 之外的件数。
    # 终态（P6）：MaxOutsideCard = 0
    Schema           = 'ui-ownership-v1'
    # 2026-11-28 P3-4b：UI 四类声明迁入 Card（config\ui\{view,loc,theme,templates}），
    # 声明源为过渡期副本（Agent 侧原件在 P3-4d 切根后删除），因此总数临时上抬；
    # Card 之外仍冻结 16（只降不升），P3-4d 后 MaxOutsideCard → 0。
    MaxDeclarationFiles = 25
    MaxOutsideCard      = 16
    # 声明文件名形态（大小写不敏感）
    NamePatterns     = @(
        'ui-*.ushar',
        'ui-*.json',
        'presentation.regions.json',
        'fold.json',
        'diagnostics.json',
        '*RuntimeUI*.json',
        'workspace-parts.ushar',
        'workspace-texts.ushar'
    )
    AllowedRoot      = 'Projects\Card'
}
