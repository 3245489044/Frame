@{
    # ===== 状态机声明门禁（门禁 StateMachineDeclaration 的唯一数据源）=====
    # 语义：[Machine] 只承载类型级事实；实例状态归状态内核。零 step 机器须登记 FlipBy（防长期空转）。
    Schema        = 'state-machine-declaration-v1'
    ScanRoot      = 'Projects\Plug\Agent\Config\state'
    ManifestPath  = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\declared-manifest.json'
    IdPattern     = '^agent\.[a-z0-9-]+\.[a-z0-9-]+$'

    # 正对照下限（面坍缩 ⇒ 判据不可信）
    MinMachines   = 1
    MinTransitions = 7

    # 实例字段禁集（出现即「把实例状态塞进定义」）
    ForbiddenFields = @(
        'current'
        'currentstate'
        'currentstep'
        'currentstatus'
        'statevalue'
        'taskkey'
        'turnid'
        'conversationid'
        'completedsteps'
        'retrycount'
        'instanceversion'
    )

    # 零 step 机器登记（步骤实现随 P3 会话切片落地；FlipBy 到期即须销账）
    Unexecuted = @{
        'agent.conversation.turn' = @{
            Reason = '步骤实现（turn.input/context/llm/tool/toolResult/answer/commit）随 P3 会话切片落地；本批只声明状态迁移'
            FlipBy = @{
                Date      = '2027-01-31'
                Criterion = 'P3 步骤接线：全部 transition step= 可解析且运行期可执行'
                Owner     = 'Agent'
            }
        }
        'agent.node.materialization' = @{
            Reason = '节点物化步骤（frag.node.materialize）已声明，写入执行体随 W5 接 Commit 原语效果'
            FlipBy = @{
                Date      = '2027-03-31'
                Criterion = 'NodeDomainPort 仅作步骤效果；节点直写 store=0'
                Owner     = 'Agent'
            }
        }
    }
}
