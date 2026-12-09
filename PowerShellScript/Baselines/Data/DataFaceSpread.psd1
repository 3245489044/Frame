@{
    # ===== 数据面分散计数基线（纯数据单源；守卫 = Environment\CentralTest\Tools\Gate\Data\Check-DataFaceSpread.ps1）=====
    # 判据载体 = 源码/声明面结构计数（SEP.JudgmentCarrierStructural）；只降不升。
    Schema = 'gate-baseline-v1'
    Gate   = 'DataFaceSpread'
    Source = 'Environment\CentralTest\Tools\Gate\Data\Check-DataFaceSpread.ps1'

    # 判据分层（C5，宏/微分离）：
    #   Value / Interim = 批次（micro）上限（当前债务；-Check 与 -Interim 读；棘轮只降不升）。
    #   Target          = 终态（macro）目标；-Macro 时按此判定（里程碑/批次关闭时使用）。
    #   FlipBy          = 翻档条件（macro 里程碑须登记，缺失/过期 ⇒ 不可仅凭 macro 结项）。

    # M1「实体可用」判定实现点（注册项 = 文件 + 标记；终态目标 1 = present）。
    Critics = @{
        Value   = 5
        Interim = 5
        Target  = 1
        Origin  = 'Debt'
        DueWhen = 'S3：收敛到 1（IPresentPort/InspectAsync）后下调'
        FlipBy  = @{ Date = '2027-03-31'; Criterion = 'Critics=1（present 单源）'; Owner = 'agent-refactor' }
    }

    # M2 同一任务状态事实的写入点（终态目标 1 = CAS）。
    StatusWriters = @{
        Value   = 3
        Interim = 3
        Target  = 1
        Origin  = 'Debt'
        DueWhen = 'S3：删除 UpdatePayloadAsync 的载荷驱动状态后下调至 1'
        FlipBy  = @{ Date = '2027-03-31'; Criterion = 'StatusWriters=1（CAS 单写）'; Owner = 'agent-refactor' }
    }

    # M3「删除完成」判定实现点（终态目标 1 = judge）。
    CompletionImpls = @{
        Value   = 1
        Interim = 1
        Target  = 1
        Origin  = 'Debt'
        DueWhen = 'S3：TaskControlService 乐观回执改为 judge 后下调至 1'
        FlipBy  = @{ Date = '2027-03-31'; Criterion = 'CompletionImpls=1（judge 单源）'; Owner = 'agent-refactor' }
    }

    # M4 声明面死词（provision= / repair= / carrier=materialization；终态目标 0）。
    DeadVocabulary = @{
        Value   = 20
        Interim = 20
        Target  = 0
        Origin  = 'Debt'
        DueWhen = 'S4：词表闭合（provision/repair/carrier=materialization 删除）后清零'
        FlipBy  = @{ Date = '2027-03-31'; Criterion = 'DeadVocabulary=0'; Owner = 'agent-refactor' }
    }

    # 正对照：扫描面 .cs 文件数下限（防面坍缩假绿）。
    MinSourceFiles = @{
        Value   = 500
        Origin  = 'Derived'
        DueWhen = '扫描根收窄时同步下调；常态远高于下限'
    }
}
