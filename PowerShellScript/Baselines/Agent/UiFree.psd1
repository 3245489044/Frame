@{
    # Agent 去 UI 化 · UI 命名空间引用棘轮（Check-AgentUiFree.ps1 的唯一数值来源）
    # 口径：Agent 子树（排除 obj/bin/_deprecated 与白名单根）内，命中 UI 类型/命名空间的
    #       .cs/.csproj 行数与文件数。只降不升：收敛后经 -Baseline 取值下移本表。
    # 终态（P6）：MaxHitLines = 0 / MaxHitFiles = 0
    Schema       = 'agent-ui-free-v1'
    MaxHitLines  = 684
    MaxHitFiles  = 128
    # 白名单：适配器只允许 UiContract（中性契约），仍不得出现 UI 类型
    AllowedRoots = @(
        'Projects\Plug\Agent\src\Agent.HostAdapter'
        'Projects\Plug\Agent\src\Agent.Api'
    )
    Patterns     = @(
        'UiBackend',
        'FrontEndDriven',
        'Plate\.HtmlViewer',
        'HtmlViewer',
        'RenderOutput',
        'ConversationPageRenderer',
        'UiLocCatalog',
        'ConversationPageModel',
        'RegionPlan',
        'RegionCell',
        'AgentSceneSnapshot'
    )
}
