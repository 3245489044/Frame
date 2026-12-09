@{
    # ===== 数据面分散计数基线（纯数据单源；守卫 = Environment\CentralTest\Tools\Gate\Data\Check-DataFaceSpread.ps1）=====
    # 判据载体 = 源码/声明面结构计数（SEP.JudgmentCarrierStructural）；只降不升。
    Schema = 'gate-baseline-v1'
    Gate   = 'DataFaceSpread'
    Source = 'Environment\CentralTest\Tools\Gate\Data\Check-DataFaceSpread.ps1'

    # M1「实体可用」判定实现点（注册项 = 文件 + 标记；目标 1 = present）。
    Critics = @{
        Value   = 6
        Origin  = 'Debt'
        DueWhen = 'S3：收敛到 1（IPresentPort/InspectAsync）后下调'
    }

    # M2 同一任务状态事实的写入点（目标 1 = CAS）。
    StatusWriters = @{
        Value   = 3
        Origin  = 'Debt'
        DueWhen = 'S3：删除 UpdatePayloadAsync 的载荷驱动状态后下调至 1'
    }

    # M3「删除完成」判定实现点（目标 1 = judge）。
    CompletionImpls = @{
        Value   = 2
        Origin  = 'Debt'
        DueWhen = 'S3：TaskControlService 乐观回执改为 judge 后下调至 1'
    }

    # M4 声明面死词（provision= / repair= / carrier=materialization；目标 0）。
    DeadVocabulary = @{
        Value   = 20
        Origin  = 'Debt'
        DueWhen = 'S4：词表闭合（provision/repair/carrier=materialization 删除）后清零'
    }

    # 正对照：扫描面 .cs 文件数下限（防面坍缩假绿）。
    MinSourceFiles = @{
        Value   = 500
        Origin  = 'Derived'
        DueWhen = '扫描根收窄时同步下调；常态远高于下限'
    }
}
