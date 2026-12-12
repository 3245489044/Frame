@{
    # ===== BatchScope 门禁基线（单源；守卫 = Operation\DSL\Process\Check-BatchScope.ps1）=====
    # 语义（过程层缺陷 P1/P2/P6）：批次授权单是「本批允许改哪些文件」的唯一生产者；
    #   过程判据载体 = 实际改动文件集（git status，含子模块 Frame/Projects），与代码门禁同一公理
    #   （SEP.JudgmentCarrierStructural：判据载体 = 结构事实，非执行者叙述）。
    # 每条事实必带 Origin/DueWhen（四分事实见 Baselines\README.md）。
    Schema = 'gate-baseline-v1'
    Gate   = 'BatchScope'

    # 2026-11-28：切换到「AgentUi H 批（去 UI 化剩余步骤）」实施授权单
    # （H-0a / H-1c-1 / H-1c-2 / H-2 / H-3；F 批产物保留在各自清单，不再作为本批判据）。
    # 守卫实际路径 = Environment\CentralTest\Tools\Gate\Process\Check-BatchScope.ps1。

    # 2026-12-03：切换到「配置生成治理（CFG-1）」实施授权单。
    # 2026-12-03 晚：切换到「UI 闪烁与玻璃失效（UI-FLICKER）」实施授权单（B1 起；CFG-1 保留在其清单，不再作为本批判据）。
    # 2026-12-03 深夜：切换到「UI 闪烁框架层重构（K 内核化）」实施授权单（K-A..K-E；UI-FLICKER 保留在其清单）。
    # 2026-12-03 追加 K-F（类型化车道键 + 合成提交面单点 + 门禁能力计数；F1/F2/F4）。
    # 2026-12-04：切换到「声明指纹框架化（DF-B0..B5）」实施授权单（K 批保留在其清单）。
    # 2026-12-05：切换到「UCK 审计整改（UCK-B9..B11）」实施授权单（UCK 剩余实施 B1..B8 保留在其清单）。
    # 2026-12-12：切换到「构建判定段性能提效（B1..B5/B8）」实施授权单（UCK 清单保留在各自文档）。
    # 2026-12-07：活动批 kind=change；kind 闭集与 NoObservationOnlyBatch 判据由守卫纯函数单一实现，
    #   不在此复制词表。旧 manifest 缺 kind 时对 active 批报红；preexisting/derived 不计业务产物。
    Manifest = @{ Value = 'Docs\analysis\2026\12\12.12\2026-12-12-构建判定段-性能全量提效方案.batches.json'; Origin = 'Derived'; DueWhen = '' }

    # 正对照下限：活动批的允许面模式数须 ≥ 此值（防授权单被掏空 ⇒ 判据无标的假绿）。
    MinAllowPatterns = @{ Value = 3; Origin = 'Derived'; DueWhen = '' }
}

