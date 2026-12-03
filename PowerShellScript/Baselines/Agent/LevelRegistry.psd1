@{
    # LevelRegistry L4/L6 基线（身份单 C0-3）：层集/facet/层图/层字面量棘轮/扫描面正对照。
    # 复算：pwsh Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-LevelRegistry.ps1 -Check -ShowDetail
    # 纪律：Counts 只作「下限（L6）」与「上限（L4 LayerLiterals）」两类判据；上调须显式登记为批准更新。
    Schema = 'level-registry-v1'

    # L2 必填 facet（ui-axis focus 记录）：缺一即 red（禁空串兜底）。
    Facets = @{
        Required = @('domain', 'bucket', 'nounLoc', 'titleLoc', 'fieldName', 'selection', 'anchor', 'keyGrammar')
    }

    Counts = @{
        # L6 下限（防扫描面坍缩 ⇒ 全 0 假绿）。
        Layers       = @{ Value = 3 }
        Kinds        = @{ Value = 10 }
        Blocks       = @{ Value = 4 }
        FocusRecords = @{ Value = 3 }

        # L4 上限（声明面层 Id 字面量只降不升）。
        LayerLiterals = @{ Value = 4 }
    }
}
