@{
    # ═══════════════════════════════════════════════════════════════════════════════════════
    # 事实声明单表（fact-manifest-v1）—— 全仓「同一事实」的唯一登记面
    #   为什么需要它：同一条事实的 producer / 出口 / 日志桶此前分别写在 4 个门禁脚本的内联数组里
    #   （FactProducerSingle / DeclaredFlowConsumers / FactFieldCoverage / EmptyReasonLiveness），
    #   任一处漏写都不会报错 ⇒ 出现「同一事实 4 个出口且口径互相矛盾」。
    #
    #   字段：
    #     Id            事实主键（全仓唯一；禁改名，改名 = 新 Id + 旧 Id 标 Deprecated）
    #     ProducerType  该事实的唯一生产者类型（FM1 判据：源码定义数 = Definitions）
    #     Definitions   允许的类型定义数（partial 类跨多文件时 >1，且必须是同一 partial 组）
    #     Criterion     判据域受控词：SelfDirectory | GlobalResolver | HealthPolicy | Aggregate | DeclaredTable | None
    #                   —— 两个不同 Criterion 的「同一名词」是**两个事实**，禁合并、禁互证
    #     Outlets       该事实允许的日志出口（msgId）；实现数必须等于本表值（FM3）
    #     Level         出口级别：Error | Warning | Info | None（None = 本批判域不覆盖该事实的出口）
    #     BudgetKind    日志桶：EveryBeat | Window | StateChange | Threshold | Shape（调用点无权另选）
    #     HeartbeatMs   形状未变时的兜底心跳（0 = 无兜底）
    #     Note          一句话语义（禁空；禁写过程叙述）
    # ═══════════════════════════════════════════════════════════════════════════════════════
    Schema = 'fact-manifest-v1'

    Facts = @(
        @{
            Id          = 'deployment.asset-missing.selfdir'
            ProducerType= 'ManifestAssetAudit'
            Definitions = 1
            Criterion   = 'SelfDirectory'
            Outlets     = @('FunctionLibraryLoader_manifest_assets_missing', 'PrjBridge_deployment_audit_violation')
            Level       = 'Warning'
            BudgetKind  = 'StateChange'
            HeartbeatMs = 60000
            Note        = '扩展清单声明件在**清单自身目录**不可达（与全局可达是两个事实）'
        },
        @{
            Id          = 'deployment.asset-missing.global'
            ProducerType= 'DeploymentReport'
            Definitions = 1
            Criterion   = 'GlobalResolver'
            Outlets     = @('PrjBridge_deployment_violation', 'PrjBridge_deployment_checked')
            Level       = 'Warning'
            BudgetKind  = 'StateChange'
            HeartbeatMs = 60000
            Note        = '扩展清单声明件按**简单名跨清单**不可达（阻断判据仅取桥自身单元）'
        },
        @{
            Id          = 'node.assembly-verdict'
            ProducerType= 'NodeFrameworkHosting'
            Definitions = 1
            Criterion   = 'HealthPolicy'
            Outlets     = @('NodeFrameworkHosting_DomainsAssemblyVerdict',
                            'NodeFrameworkHosting_DomainsAssemblyFailed',
                            'NodeFrameworkHosting_DomainsDegradedByWarnings')
            Level       = 'Error'
            BudgetKind  = 'StateChange'
            HeartbeatMs = 60000
            Note        = '节点域装配裁决（计数覆盖 / 健康策略 / 决定项同源；非绿必带原因）'
        },
        @{
            Id          = 'post-init.hook-verdict'
            ProducerType= 'PostInitHookRegistry'
            Definitions = 1
            Criterion   = 'Aggregate'
            Outlets     = @('PostInitHooks_completed', 'PostInitHook_completed')
            Level       = 'Info'
            BudgetKind  = 'StateChange'
            HeartbeatMs = 0
            Note        = '宿主启动后置钩子裁决汇总（hasError 只由 Red 派生，Degraded 另计）'
        },
        @{
            Id          = 'member-window'
            ProducerType= 'MemberWindowReader'
            Definitions = 1
            Criterion   = 'None'
            Outlets     = @()
            Level       = 'None'
            BudgetKind  = 'StateChange'
            HeartbeatMs = 0
            Note        = '成员窗口读取（既有 FactProducerSingle 登记；出口面不在本批判域）'
        },
        @{
            Id          = 'member-runtime'
            ProducerType= 'TaskRuntimeReportProvider'
            Definitions = 1
            Criterion   = 'None'
            Outlets     = @()
            Level       = 'None'
            BudgetKind  = 'StateChange'
            HeartbeatMs = 0
            Note        = '任务运行态报告（既有 FactProducerSingle 登记；出口面不在本批判域）'
        },
        @{
            Id          = 'port-context'
            ProducerType= 'PortContextAssembler'
            Definitions = 2
            Criterion   = 'DeclaredTable'
            Outlets     = @()
            Level       = 'None'
            BudgetKind  = 'StateChange'
            HeartbeatMs = 0
            Note        = '上行端口上下文装配（partial 跨两文件；既有 FactProducerSingle 登记）'
        }
    )
}
