@{
    # ===== 存储写入入口守卫基线（纯数据单源；守卫 = Operation\DSL\Data\Check-StorageWriteEntries.ps1）=====
    # 判据载体 = 调用点计数（SEP.JudgmentCarrierStructural）；只减不增。
    Schema = 'gate-baseline-v1'
    Gate   = 'StorageWriteEntries'
    Source = 'Environment\CentralTest\Tools\Gate\Data\Check-StorageWriteEntries.ps1'

    # SW1 图库 owner 创建点：唯一 = StorageCoreCompositionRoot（Frame）。
    GraphCoordinatorCreate = @{
        Value   = 1
        Origin  = 'Derived'
        DueWhen = '新增第二图库（如独立日志图库）须先改为多 owner 注册，再上调'
    }

    # SW2 SqliteConnectionFactory 构造点（实测 3：Frame 唯一入口 FromOptions / AgentInstanceHosting / costcache.db 写会话）。
    # 其中 1 处属 costcache.db（Cost/Cache，不在本次 agent.db 面；由旁路存储线收口）。
    ConnectionFactoryNew = @{
        Value   = 3
        Origin  = 'Derived'
        DueWhen = 'agent.db 面已收口（9→2）；余量随旁路存储线 / AgentInstanceHosting 逐项下调'
    }

    # SW3 直构 SqliteNodeStore：允许 1（DataStoreProviderFactory 内），其余必须经 bundle.Nodes。
    DirectNodeStoreNew = @{
        Value   = 1
        Origin  = 'Derived'
        DueWhen = '节点库构造进一步下沉后下调至 1（保持）'
    }

    # SW4 生产侧 UpdatePayloadAsync 调用点（Agent 侧；轮边界唯一写点 + 适配器/查询转发）。
    TaskPayloadWrite = @{
        Value   = 4
        Origin  = 'Derived'
        DueWhen = '已收口（实测 4，原 6）；只减不增'
    }
}
