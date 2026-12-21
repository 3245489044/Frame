@{
    # ===== NodeLocPlacement 门禁基线（单源；守卫 = Modules\Node\Check-NodeLocPlacement.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'NodeLocPlacement'

    # C4 正对照（防假绿）：位置 id 单源计数下限
    # 2026-10-06 实测：6 域 10 位置（conversation 5（含 archive-raw-legacy 兼容读）/ segment 2 / message 1 / process 1 / task-node 1 / observability 1）
    PlacementCount = @{ Value = 10; Origin = 'Derived'; DueWhen = 'SR-3c：位置行由 loc 词集 + 域归属展开生成后，本值改由生成器产出' }

    # 非域位置（读模型/工作区专属位置）：不来自 [Domain] placements，但必须有 loc 反解行。
    # 债务：域声明或 workspace 专属注册表落地后销账（当前真实引用 = ui/workspace-parts.ushar 的 placement = "prompt-segment"）。
    NonDomainPlacementIds = @{
        Value = @('capsule-stage', 'prompt-segment', 'student-data')
        Origin = 'Debt'
        DueWhen = 'B2：capsule-stage / prompt-segment 由域声明或 workspace 专属注册表承接后从本表删除'
    }
}
