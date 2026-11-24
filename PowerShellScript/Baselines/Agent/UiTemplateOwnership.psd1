@{
    Description = 'Agent 自有模板键登记（D5 模板单源）：这些键由 AgentRuntimeUI.json 独占定义，框架默认集不得重复定义；新增自有模板须先在此登记。'
    Keys = @(
        'listItem', 'foldItem', 'segItem', 'composer', 'boardCard',
        'taskRuntimeEmpty', 'taskMessageRow', 'pageNav',
        'nodeCard'
    )
}
