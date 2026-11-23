@{
    Schema      = 'key-contract-duplicates-v1'
    Description = '键契约收敛基线：Files = 域内自建闭合判据（终态 0 —— 判据规则体已全部收敛到 KeyContractClosure）；UnwiredGates = 未登记唤醒点的判据（只降不升，登记后须销账）。'

    # 终态：域侧自建闭合判据 = 0。
    # 销账依据（2026-11-23 K4）：
    #   PortClosureGuard.cs          → 规则体删除，改名 WorkflowPortContracts.cs（只产面快照，判据 = KeyContractClosure.R3）
    #   ImplementationPortIndex.cs   → 改名 ImplementationPortLedger.cs（只持登记账本，冲突判定 = KeyContractClosure.R4）
    Files = @()

    UnwiredGates = @(
        'KeySpaceInvariants'
    )

    # 正交登记（审计 D-2）：KS1b 与 KCC R3 输入域不同 ⇒ 不合并，只登记 cross-ref 供审计复核。
    CrossRefs = @{
        'KS1b' = 'KCC.R3 | KS1b = ushar 声明端口 vs keyspace 契约端口；R3 = Declared 面 vs 已登记实现产出键。输入域不同 ⇒ 正交（禁合并）；收敛留 F3（faces 就绪后由 R3 单点覆盖）。'
    }
}
