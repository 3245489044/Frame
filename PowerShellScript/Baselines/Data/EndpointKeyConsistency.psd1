@{
    # ===== EndpointKeyConsistency 门禁基线（单源；守卫 = Operation\DSL\Data\Check-EndpointKeyConsistency.ps1）=====
    # 语义：端点键一致性棘轮（只降不升）。Value = 违规键计数表（Key/Count）：
    #   键消失 ⇒ 门禁提示「基线可收紧」；新增键 ⇒ 立即判红（K3 数据迁移后清空本表）。
    Schema = 'gate-baseline-v1'
    Gate   = 'EndpointKeyConsistency'

    # 已知工作流集（重复 wf 判据载体；空/未登记 ⇒ 仅默认 agent-round）。
    KnownWorkflowIds = @{ Value = @('agent-round'); Origin = 'Derived'; DueWhen = '' }

    # G1 history_owns_task.source.Id ∉ 历史根派生端点（现存 = 三重前缀，K3 重键后应清空）
    # 2026-12-09 重种：数据侧历史身份已换代（旧 242e/5545 等已不存在）；当前散落点如下，
    # 仍属「历史根未派生」既有债，K3 重键后应清空。
    G1 = @{ Origin = 'Derived'; DueWhen = 'K3 重键后应清空'; Value = @(
        @{ Key = '2e2e072d44263fac'; Count = 1 }
        @{ Key = '52f241c115c8'; Count = 1 }
        @{ Key = 'tp_hist_read_child'; Count = 1 }
    ) }

    # G2a cross_db_link 的 task 源不在 ur_tasks（实体不存在 = 幻影 task）
    # 2026-12-09 实测为空（旧 session 幻影已消失）。
    G2a = @{ Origin = 'Derived'; DueWhen = 'K3 重键后应清空'; Value = @() }

    # G2b cross_db_link 的 task 源存在于 ur_tasks 但不在 history_owns_task.target（树不可达）
    # 2026-12-09 实测为空。
    G2b = @{ Origin = 'Derived'; DueWhen = 'K3 重键后应清空'; Value = @() }

    # G3 端点 Id 不动点（history/session/node）——2026-12-09 实测散落点（history 裸身份 / task 裸键）
    G3 = @{ Origin = 'Derived'; DueWhen = 'K3 重键后应清空'; Value = @(
        @{ Key = '2e2e072d44263fac'; Count = 1 }
        @{ Key = 'tp_hist_read_child'; Count = 1 }
        @{ Key = 'tp_plan_act_task'; Count = 1 }
        @{ Key = 'tp_ctx_reorg_task'; Count = 1 }
    ) }

    # G4 session_owns.source 不动点——2026-12-09 实测 4 个非规范会话源
    G4 = @{ Value = @(
        @{ Key = '2e2e072d44263fac'; Count = 1 }
        @{ Key = 'tp_hist_read_child'; Count = 1 }
        @{ Key = 'tp_plan_act_task'; Count = 1 }
        @{ Key = 'tp_ctx_reorg_task'; Count = 1 }
    ); Origin = 'Derived'; DueWhen = 'K3 重键后应清空' }

    # G6 node 端点 A 形态不动点（body=Node(location,body)；缺 Location/缺 wf 前缀计入）
    # 单一计数键 = node-endpoint-shape（逐 key 展开会让基线膨胀；样本在门禁输出里可见化）
    G6 = @{ Origin = 'Derived'; DueWhen = 'R1 重键后应降为 0'; Value = @(
        @{ Key = 'node-endpoint-shape'; Count = 9 }
    ) }
}
