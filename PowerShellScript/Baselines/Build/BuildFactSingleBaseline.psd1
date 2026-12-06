@{
    # ===== BuildFactSingle 门禁债务基线（F0；五项存量只降不升，F5/-Final 判终态）=====
    # 扫描面与 FullScanBaseline 相同；哈希/闭包定义用 AST FunctionDefinitionAst，
    # Get-FileHash 调用用 AST CommandAst；git 元数据与 -NoCache 按文件原始文本计数。
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildFactSingle'

    # 五项当前存量之和（守恒校验：必须等于 Metrics.Value 合计）。
    Total = @{
        Value   = 33
        Origin  = 'Debt'
        DueWhen = '随五项重复实现/调用迁往下调并复测；F5 以 -Final 的各指标终态为准，不使用本合计作为终态目标。'
    }

    Metrics = @(
        @{
            Id      = 'LegacyHashDefinitions'
            Value   = 5
            Origin  = 'Debt'
            DueWhen = 'F5 删除或薄转发五个旧哈希入口并复测为 0；唯一实现收敛到 ContentIndex.Get-ContentHash。'
        }
        @{
            Id      = 'DirectGetFileHashCalls'
            Value   = 7
            Origin  = 'Debt'
            DueWhen = 'prove/consumed/assert 及其余调用方改读 ContentIndex/产物索引后逐批下调；F5 复测为 0。'
        }
        @{
            Id      = 'GitMetadataCalls'
            Value   = 12
            Origin  = 'Debt'
            DueWhen = 'F3 起各消费方改收 ChangeOracle 结果并逐批下调；F5 仅允许 ChangeOracle 内 1 处真实 git status/diff/ls-files 适配器。'
        }
        @{
            Id      = 'LegacyClosureDefinitions'
            Value   = 5
            Origin  = 'Debt'
            DueWhen = 'F3b/F5 旧闭包实现改为 GraphStore.Get-Closure 的薄转发或删除；F5 复测为 0。'
        }
        @{
            Id      = 'NoCacheCalls'
            Value   = 4
            Origin  = 'Debt'
            DueWhen = 'Plan/Identity 热路径改走预计算图与索引后逐批下调；F5 复测为 0，受控例外须另行裁决。'
        }
    )
}
