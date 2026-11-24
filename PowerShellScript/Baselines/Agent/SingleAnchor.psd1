@{
    Schema     = 'gate-baseline-v1'
    Mode       = 'shadow'
    Baseline   = 1
    Floor      = 1
    Description = '锚写入入口数（IWorkspaceAnchorPort 适配器 ApplyAnchor 调用点 = 1）；焦点 handler 体内写锚 = 0；SetCurrentHistory/SetCurrentTask 只允许在 ConversationViewService*.cs。'
    Recompute  = 'pwsh Environment\CentralTest\Tools\Gate\Agent\Contract\Check-SingleAnchor.ps1 -Check'
}
