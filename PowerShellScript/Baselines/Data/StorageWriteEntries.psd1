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

    # SW2 SqliteConnectionFactory 构造点（门禁口径实测 2：Frame 唯一入口 FromOptions / AgentInstanceHosting）。
    # costcache 不计入：Cost/Cache 的 costcache.db 写会话不在 agent.db 面，由旁路存储线收口。
    ConnectionFactoryNew = @{
        Value   = 2
        Origin  = 'Derived'
        DueWhen = 'agent.db 面已收口（9→2）；AgentInstanceHosting 改吃存储内核后可再下调至 1'
    }

    # SW3 直构 SqliteNodeStore：允许 1（DataStoreProviderFactory 内），其余必须经 bundle.Nodes。
    DirectNodeStoreNew = @{
        Value   = 1
        Origin  = 'Derived'
        DueWhen = '节点库构造进一步下沉后下调至 1（保持）'
    }

    # SW4 生产侧 UpdatePayloadAsync 调用点（Agent 侧；轮边界唯一写点 + 适配器/查询转发）。
    # 口径：仅计真实调用点，已排除显式接口成员声明头（`Task <类型>.UpdatePayloadAsync(`）。
    TaskPayloadWrite = @{
        Value   = 8
        Origin  = 'Derived'
        DueWhen = '按收紧口径实测 8（原基线 4 为 2026-10-17 旧快照；9 命中 - 1 声明头）；只减不增'
    }

    # SW5a/b/c 任务池写面收敛：物理 store 构造只在工厂/组合根；业务端口构造点唯一。
    SqliteTaskPoolStoreNew = @{
        Value   = 2
        Origin  = 'Derived'
        DueWhen = 'B4 实测 2（工厂 + 兼容构造）；只减不增'
    }

    PlaneTaskPoolStoreNew = @{
        Value   = 1
        Origin  = 'Derived'
        DueWhen = '组合根唯一构造；新增即第二写路径 ⇒ 红'
    }

    TaskRecordStoreAdapterNew = @{
        Value   = 1
        Origin  = 'Derived'
        DueWhen = '组合根唯一构造；新增即第二写路径 ⇒ 红'
    }
}
