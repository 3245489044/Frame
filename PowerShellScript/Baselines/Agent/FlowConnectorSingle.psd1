@{
    # ===== 流间连接单源（门禁 FlowConnectorSingle 的唯一数据源）=====
    # 语义：流与流之间的组合只允许落在声明面（[Call] child= / [Region] flow=）；
    #   为「连接」而生的 C# 桥接端口是过渡物，**只降不升**（新增必须同批改本文件，且须给出不可声明化理由）。
    # 纪律：登记项消失 ⇒ 须同批销账（删本行），禁静默扩面。
    Schema = 'flow-connector-single-v1'

    # 桥接端口棘轮（实测 2026-11-21：Linkage 目录 5 个 I*Flow 接口 —— 施工单写 4，实测 5，以此为准）
    PortInterfaceCount = 5
    PortInterfaces = @(
        'ITaskLifecycleFlow'
        'IRoundAttributionFlow'
        'IProductionsFlow'
        'ITransferFlow'
        'IContextProjectionFlow'
    )

    # 正对照下限（面坍缩 ⇒ 判据不可信）：声明面连接数 / 流声明文件数
    MinLinks = 1
    MinFlowFiles = 30
}
