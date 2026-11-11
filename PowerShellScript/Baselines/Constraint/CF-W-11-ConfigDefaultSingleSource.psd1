@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-11-ConfigDefaultSingleSource'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-11-ConfigDefaultSingleSource.ps1'

    PathKeys = @{
        Version = 'path-key-v1'
        Ledger  = 'Constraint/_pathkey-ledger.json'
        Origin  = 'Derived'
        DueWhen = ''
    }


    WriteOffs = @{
        Value  = @(
            @{ OriginalPath = 'Frame/CsharpPrj/Operation/FrontEndDriven/Contracts/Schema/ContractValidator.cs'; Kind = 'GONE'; Gate = 'CF-W-11-ConfigDefaultSingleSource'; Date = '2026-11-11'; Reason = '整类删除（工作树无实体）；该文件 15 条语义读随类删除' }
        )
        Origin = 'Verdict'
        DueWhen = '条目消失时必须在此登记 OriginalPath/Kind/Gate/Date/Reason'
    }
    ScanFiles = @{ Value = 356; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：实现侧 `<配置接收段>.<字段> ?? <literal>` 配置缺省（第二真源）。
    FileCounts = @{
        Value = @{
        }
        Origin = 'Debt'
        DueWhen = 'CW-11 缺省值收归声明面模板/工厂后逐项销账'
        Sum = 0
    }
}

