@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-04-NoConfigMutation'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-04-NoConfigMutation.ps1'

    PathKeys = @{
        Version = 'path-key-v1'
        Ledger  = 'Constraint/_pathkey-ledger.json'
        Origin  = 'Derived'
        DueWhen = ''
    }

    ScanFiles = @{ Value = 384; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：实现侧对已持有配置的写入点（C 白名单为空）。
    FileCounts = @{
        Value = @{
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ConfigDeduplicationProcessor.cs' = 1
            'ns:WorkFlowMethod.GraphFramework.Deduplication/ConfigRelationHandler.cs' = 5
            'ns:WorkFlowMethod.Skeletons.NodeProcess.KeyMapping/KeyProcessor.cs' = 3
            'ns:WorkFlowMethod.Parameters/ParameterConfigProvider.cs' = 2
        }
        Origin = 'Debt'
        DueWhen = 'CW-04 配置写归零（写回上移到 C 组合根）后逐项销账'
        Sum = 11
    }
}

