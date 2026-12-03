@{
    # ===== 数据切面源注册表（声明单源）=====
    # 语义：每个 Data/**/*.db 必须能被分类（in / out + 非空 Reason）；新增库文件未登记 ⇒ 门禁 SliceIntegrity S8 红。
    # 消费方：Check-SliceIntegrity.ps1（S8/S7 阈值）· Check-DataSliceLayering.ps1（扫描面与自抑制判定）
    # 运行期镜像：Frame/DataCenter/DataCenter.Slice/SliceScopeCatalog.cs（新增源 = 两侧各加一行，不改逻辑）
    Schema = 'data-slice-scope-v1'

    # off | shadow | enforce（翻档只改这一行；默认 shadow：先拿实测再翻 enforce）
    Mode = 'shadow'

    Sources = @(
        @{
            Key     = 'agent.db'
            Path    = 'Data\agent.db'
            Kind    = 'sqlite'
            State   = 'in'
            Reason  = '业务真源：ur_nodes/ur_tasks/sessions/transcript/config'
            Tables  = '*'
            Exclude = 'slice_*'
        }
        @{
            Key     = 'costcache.db'
            Path    = 'Data\Agent\cost\costcache.db'
            Kind    = 'sqlite'
            State   = 'out'
            Reason  = '派生缓存（35MB 量级），写量大且无归因价值'
            Tables  = '*'
            Exclude = 'slice_*'
        }
        @{
            Key     = 'graph.db'
            Path    = 'Data\graph.db'
            Kind    = 'litedb'
            State   = 'out'
            Reason  = 'LiteDB 无行级钩子；二阶段在 ReferenceGraphCoordinator 单一写点装饰'
            Tables  = '*'
            Exclude = ''
        }
        @{
            Key     = 'graph-log.db'
            Path    = 'Data\graph-log.db'
            Kind    = 'litedb'
            State   = 'out'
            Reason  = '本身即日志语义，纳入会形成双账本'
            Tables  = '*'
            Exclude = ''
        }
        @{
            Key        = 'tests-db'
            Path       = 'Data\Tests'
            PathPrefix = 'Data\Tests\'
            Kind       = 'sqlite'
            State      = 'out'
            Reason     = '非运行态（测试库/输出/报告），不做归因'
            Tables     = '*'
            Exclude    = ''
        }
        @{
            Key        = 'backups-db'
            Path       = 'Data\Backups'
            PathPrefix = 'Data\Backups\'
            Kind       = 'sqlite'
            State      = 'out'
            Reason     = '备份库，非运行态'
            Tables     = '*'
            Exclude    = ''
        }
    )

    # 捕获参数（运行期同值见 SliceOptions 默认参数）
    BulkRowThreshold    = 500
    AnchorEveryNCommits = 1000
    RetentionDays       = 14

    # 判据阈值（只降不升：cause 覆盖率下限）
    CauseCoverageMin = 0.0
}
