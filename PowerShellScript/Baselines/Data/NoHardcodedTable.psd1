@{
    # ===== 硬编码表棘轮（门禁 NoHardcodedTable 的唯一数据源）=====
    # 口径：数据面源码里 switch (<state|kind|op>) 的计数；只降不升，终态 0。
    Schema   = 'no-hardcoded-table-v1'
    MinFiles = 5

    Files = @(
        'Projects\Plug\Agent\src\Agent.Operation\Agent.Operation.Adapters\Data\DataGateway.cs'
        'Projects\Plug\Agent\src\Agent.Operation\Agent.Operation.Adapters\Data\DataGateway.Commit.cs'
        'Projects\Plug\Agent\src\Agent.Operation\Agent.Operation.Adapters\Data\SliceDataChangeLog.cs'
        'Projects\Plug\Agent\src\Agent.Modules\Framework\Round\RoundNodeSettlement.cs'
        'Projects\Plug\Agent\src\Agent.Core\Data\Store\Delete\StoreDeleteCatalog.cs'
    )

    # 基线（2026-12-07 实测：RoundNodeSettlement=1，其余 0）
    Limits = @{
        'Projects\Plug\Agent\src\Agent.Operation\Agent.Operation.Adapters\Data\DataGateway.cs'             = 0
        'Projects\Plug\Agent\src\Agent.Operation\Agent.Operation.Adapters\Data\DataGateway.Commit.cs'      = 0
        'Projects\Plug\Agent\src\Agent.Operation\Agent.Operation.Adapters\Data\SliceDataChangeLog.cs'      = 0
        'Projects\Plug\Agent\src\Agent.Modules\Framework\Round\RoundNodeSettlement.cs'                     = 0
        'Projects\Plug\Agent\src\Agent.Core\Data\Store\Delete\StoreDeleteCatalog.cs'                        = 0
    }
}
