@{
    # ===== BatchScope 门禁基线（单源；守卫 = Operation\DSL\Process\Check-BatchScope.ps1）=====
    # 语义（过程层缺陷 P1/P2/P6）：批次授权单是「本批允许改哪些文件」的唯一生产者；
    #   过程判据载体 = 实际改动文件集（git status，含子模块 Frame/Projects），与代码门禁同一公理
    #   （SEP.JudgmentCarrierStructural：判据载体 = 结构事实，非执行者叙述）。
    # 每条事实必带 Origin/DueWhen（四分事实见 Baselines\README.md）。
    Schema = 'gate-baseline-v1'
    Gate   = 'BatchScope'

    # 2026-11-28：切换到「AgentUi 通用框架上提」实施授权单（F-1..F-4：PriorityTrim / IntervalTickPump / CoalescingCounter / ushar 改写属主）。
    # 前批（Card.Wasm.World 重构剩余工作）产物已落盘，不再作为 preexisting 判据。
    # 守卫实际路径 = Environment\CentralTest\Tools\Gate\Process\Check-BatchScope.ps1。

    Manifest = @{ Value = 'Docs\analysis\2026\11\11.28\2026-11-28-AgentUi通用框架上提.batches.json'; Origin = 'Derived'; DueWhen = '' }

    # 正对照下限：活动批的允许面模式数须 ≥ 此值（防授权单被掏空 ⇒ 判据无标的假绿）。
    MinAllowPatterns = @{ Value = 3; Origin = 'Derived'; DueWhen = '' }
}

