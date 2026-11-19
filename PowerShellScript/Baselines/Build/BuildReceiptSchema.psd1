@{
    # ===== BuildReceiptSchema 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BuildReceiptSchema.ps1）=====
    # 事实行 = @{ Value; Origin; DueWhen }（GateBaselines U9/U11）；消费端一律读 .Value。
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildReceiptSchema'

    # receipts schema 受控词（与写侧单源；升版 = 改此行 + 写侧，属判据变更）。
    ReceiptSchema = @{ Value = 'build-receipt-v2'; Origin = 'Derived'; DueWhen = '' }
    # 阶段必填字段（观测即判据 P6）。
    PhaseFields = @{ Value = @('elapsed_ms', 'counts', 'degraded'); Origin = 'Derived'; DueWhen = '' }
    # 阶段 counts 必填子键。
    CountFields = @{ Value = @('projects', 'compiles'); Origin = 'Derived'; DueWhen = '' }
    # 全链路分账必填字段（decision/execute/evidence 三段必须可归因）。
    TotalFields = @{ Value = @('elapsed_ms', 'decision_ms', 'execute_ms', 'evidence_ms'); Origin = 'Derived'; DueWhen = '' }
}
