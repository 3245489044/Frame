@{
    # Agent.HostAdapter 体量与纯度（Check-AgentHostAdapterSize.ps1 的唯一数值来源）
    # 判据：行数上限 + UI 类型 token = 0 + 中文字符串字面量 = 0。
    # P0 冻结实测（2026-11-28）：2 文件 / 154 行 / 0 token / 0 中文字面量。
    Schema              = 'agent-host-adapter-size-v1'
    ProjectPath         = 'Projects\Plug\Agent\src\Agent.HostAdapter'
    MaxLines            = 1500
    MaxForbiddenTokens  = 0
    MaxChineseLiterals  = 0
    ForbiddenPatterns   = @(
        'RenderOutput',
        'UiBackend',
        'FrontEndDriven',
        'Plate\.HtmlViewer',
        'HtmlViewer',
        'ConversationPageRenderer',
        'UiLocCatalog',
        'ConversationPageModel'
    )
}
