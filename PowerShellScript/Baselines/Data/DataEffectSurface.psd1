@{
    # ===== 效果面守卫基线（纯数据单源；守卫 = Environment\CentralTest\Tools\Gate\Data\Check-DataEffectSurface.ps1）=====
    # 判据载体 = 源码结构计数（SEP.JudgmentCarrierStructural）；只降不升。
    Schema = 'gate-baseline-v1'
    Gate   = 'DataEffectSurface'
    Source = 'Environment\CentralTest\Tools\Gate\Data\Check-DataEffectSurface.ps1'
    Mode   = 'shadow'
    FlipBy = @{ Date = '2027-03-31'; Criterion = 'B1 效果面生效后翻 enforce（bool 型删除实现开始下降）'; Owner = 'storage-refactor' }

    # E1 效果类型定义点（唯一 = CommitKernel.KeyEffect）。
    TypeDefinitions = @{
        Value   = 1
        Origin  = 'Derived'
        DueWhen = '新增第二效果类型时先合并语义，再上调'
    }

    # E2 提交回执带 Effects 字段（唯一 = CommitReceipt）。
    ReceiptEffectsField = @{
        Value   = 1
        Origin  = 'Derived'
        DueWhen = '回执形态变更时同步；常态 1'
    }

    # E3 效果/投影消费文件数下限（CommitKernel 2 + DataSlice 2）。
    ConsumptionFiles = @{
        Value   = 3
        Origin  = 'Derived'
        DueWhen = '消费面收窄时下调；仅定义无消费 ⇒ 红'
    }

    # E4 返回 bool 的 DeleteAsync 实现点（B0 实测 58；B1/B2 迁移效果面后只降不升）。
    BoolDeleteImplementations = @{
        Value   = 58
        Origin  = 'Debt'
        DueWhen = 'B1（TaskRecordStoreAdapter）与 B2（Probe/Delete 签名迁移）完成后逐批下调至 0'
    }
}
