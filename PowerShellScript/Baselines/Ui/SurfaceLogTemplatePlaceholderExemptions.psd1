@{
    # ── L2 豁免登记（唯一类别：补全既有发射字段的占位符）──────────────────────────────
    # 背景（为什么需要这一类别）：
    #   L2「已发布模板占位符不可变」防的是**载荷形状在版本间变化**导致历史日志判读失真。
    #   但另一类情形与之相反：字段在改动前就**恒定随行发出**，模板只是一直没写占位符——
    #   这是模板不完整（缺陷），补占位符属于修复，不构成载荷变更。
    #   若为这种修复新开 msgId，同一件事实会按「字段在不在」分裂成两条 id，判读反而更差。
    #
    # 豁免成立的必要条件（四条同时满足，缺一即按 L2 判红）：
    #   1. 新增的占位符字段在该修改之前已恒定出现在发射载荷中（CodeEvidence 必须给出 HEAD 发射点）；
    #   2. 本次只**新增**占位符，未删除/改名任何既有占位符（RemovedPlaceholders 为空）；
    #   3. 只新增**登记在案**的字段（AddedPlaceholders 逐字段列明），未登记的新字段不得借用本条；
    #   4. 去掉新增占位符片段后，模板其余文本与 HEAD 完全一致（不改既有措辞/字段顺序）。
    # 本条不是一次性开关：按 msgId + 字段逐条登记，未登记的组合照旧判红；门禁每次命中都会打印审计行。
    Category = '补全既有发射字段的占位符'

    Rule = '字段在本次改动前已恒定随行发出、模板只缺占位符；仅新增占位符且模板其余文本不变。登记须逐 msgId + 逐字段，并给出 HEAD 发射点与时间点作为「本来就发出」的证据。'

    Entries = @(
        @{
            MsgId = 'surface.capture.marshal_timeout'
            AddedPlaceholders = @('blocked')
            RemovedPlaceholders = @()
            # 字段首次出现的代码位置与时间点（git blame 证据）
            FieldFirstSeenAt = '2026-11-12 23:08:54 +0800'
            FieldFirstSeenCommit = '1510cfd30'
            CodeEvidence = 'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/SurfaceRefreshHost.cs:1346（`blocked = "marshal-timeout"`；该调用块 1340-1347 由 2caebade9 引入，1510cfd30 在该块内新增 blocked 字段，均早于本模板改动）'
            Decided = '2026-11-13'
            Basis = '封送超时的「本拍为什么没有输入」必须在日志面可见；blocked 在模板改动前已恒定发出且取值恒为 marshal-timeout，模板缺占位符使该事实不可见。只新增 {blocked}，模板其余文本与字段顺序未变。'
        }
        @{
            MsgId = 'EcsEventBus_Dispatch_function_failed'
            Category = '补全既有发射字段的占位符'
            AddedPlaceholders = @('opId')
            RemovedPlaceholders = @()
            # 编辑期禁跑 git，blame 未取；证据用「HEAD 发射点 + 实测丢弃日志」两处结构事实替代。
            FieldFirstSeenAt = '早于 2026-11-14（HEAD 发射点已恒定提供，blame 未取）'
            CodeEvidence = 'Frame/CsharpPrj/Operation/FrontEndDriven/Interaction/EventBinding/EcsEventBus.cs:471-482 与 :533-545 两处发射点均含 `opId,`（模板此前无占位符）；2026-11-14 18:33 日志实测该 id 报「日志模板未引用调用点参数…丢弃 opId」。'
            Decided = '2026-11-14'
            Basis = 'opId 是 Dispatch_start / completed / function_failed 三行的唯一关联键；被静默丢弃后三行只能靠 controlName+functionName 猜。只新增 {opId}，模板其余文本与字段顺序未变。'
        }
    )
}
