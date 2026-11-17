@{
    # ===== BatchScope 门禁基线（单源；守卫 = Operation\DSL\Process\Check-BatchScope.ps1）=====
    # 语义（过程层缺陷 P1/P2/P6）：批次授权单是「本批允许改哪些文件」的唯一生产者；
    #   过程判据载体 = 实际改动文件集（git status，含子模块 Frame/Projects），与代码门禁同一公理
    #   （SEP.JudgmentCarrierStructural：判据载体 = 结构事实，非执行者叙述）。
    # 每条事实必带 Origin/DueWhen（四分事实见 Baselines\README.md）。
    Schema = 'gate-baseline-v1'
    Gate   = 'BatchScope'

    # 2026-11-17：切换到「UI 运行缺陷·通用框架收口」授权单（UIF-B0 激活；UIF-B0a/B1..B8 待执行）。
    # 历史单「构建框架：改动局部性与进一步优化」（BLOCAL-B1..B5）与「构建执行框架：性能与判据重构」（BUILDFAST-B10..B15）
    # 均已落盘，需核验时显式 -Manifest；切换前须核对历史单的未提交改动已在目标单的 preexisting 内。
    # 守卫实际路径 = Environment\CentralTest\Tools\Gate\Process\Check-BatchScope.ps1（旧注释指向不存在的 Operation\DSL\Process）。

    Manifest = @{ Value = 'Docs\analysis\2026\11\11.17\2026-11-17-UI运行缺陷-通用框架收口.batches.json'; Origin = 'Derived'; DueWhen = '' }

    # 正对照下限：活动批的允许面模式数须 ≥ 此值（防授权单被掏空 ⇒ 判据无标的假绿）。
    MinAllowPatterns = @{ Value = 3; Origin = 'Derived'; DueWhen = '' }
}

