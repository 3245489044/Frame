@{
    # ===== Agent.Operation 统一数据流棘轮基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Agent\Boundary\Check-OperationLayering.ps1）=====
    # 语义：C1..C6 是「选择 → 处理 → 写回」收敛度的机械计数；Value 只降不升（Target 为终态）。
    # 为什么不在门禁脚本里写死：翻档/退役是声明变更，不是代码变更（同 BuildScope / CallGovernance 口径）。
    Schema = 'operation-dataplane-v1'
    Gate   = 'OperationLayering'

    Counts = @{
        # C1 端口签名中 typed（IReadOnlyRecordStore<Task|Node|History>Key）出现次数
        TypedPortSignatures = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = '实际测得 4→0（2026-11-22 S1/S2/S5）' }
        # C2 Agent.Operation 内 typed 行引用总数（仅投影实现允许残留）
        TypedRefs           = @{ Value = 69; Target = 20; Origin = 'Derived'; DueWhen = '实际测得 91→69（2026-11-22 S1/S2/S5）；再降须同步下调' }
        # C3 Store/Context/Runtime 内 `string Payload` 字段数
        PayloadFields       = @{ Value = 3; Target = 0; Origin = 'Derived'; DueWhen = 'S5 后同步下调' }
        # C4 Context/Runtime 内 `switch (*.Kind)` 分支数（kind 路由只许在 Adapters）
        KindSwitches        = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'kind 路由迁入 Adapters 时复核' }
        # C5 LlmRequest.Create 调用点（唯一 LLM 出口，禁止增长）
        LlmRequestCreate    = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = '仅当设计面新增出口时重定' }
        # C6 IDataRecordStore.UpsertAsync 调用点（唯一写回点；不含 typed 端口内部调用）
        DataRecordUpserts   = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = '写回单点变更时同步' }
        # G3 已落地：接线补丁面清零（终态）
        WiringSlots         = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'G3 已完成（OperationWiring* 已删）' }
        OverrideSlots       = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'G3 已完成（OperationWiringOverrides 已删）' }
        # G2 已落地：第三套 id→实现清零（终态）
        ProcessorRegistries = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'G2 已完成（ProcessorRegistry 已删）' }
        # G1 已落地：第二读路径清零（终态）
        SelectionPorts      = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'G1 已完成（INodeSelectionPort 已删）' }
    }

    # 扫描面下限（防「文件被挪走 ⇒ 0 命中 ⇒ 假绿」）
    MinScannedFiles = @{ Value = 43; Origin = 'Derived'; DueWhen = '实际测得 43（2026-11-22 删除 DelegatingRecordStore）；文件增删时同步' }
}
