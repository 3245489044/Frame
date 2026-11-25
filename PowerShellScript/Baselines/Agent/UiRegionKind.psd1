@{
    Description = 'UiRegionKind 受控词汇快照（仓内枚举 = Projects\Plug\Agent\src\Agent.Ui\Ui\Views\Model\ConversationPageModel.cs）。声明面 kind 只可取自本表；新增词汇须先改枚举再登记。旧 12 区域值保留为 deprecated（旧数据/旧脚本兼容），不再由声明面产出。'
    Kinds = @(
        'Sidebar', 'Feed', 'Board', 'Prompt', 'Nodes', 'Bubbles', 'Composer', 'Overlay',
        'Toolbar', 'Tree', 'Runtime', 'Result', 'Log',
        'Selection', 'Preview', 'Edit', 'Run'
    )
}
