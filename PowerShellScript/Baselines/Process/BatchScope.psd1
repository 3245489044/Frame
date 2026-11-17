@{
    # ===== BatchScope 门禁基线（单源；守卫 = Operation\DSL\Process\Check-BatchScope.ps1）=====
    # 语义（过程层缺陷 P1/P2/P6）：批次授权单是「本批允许改哪些文件」的唯一生产者；
    #   过程判据载体 = 实际改动文件集（git status，含子模块 Frame/Projects），与代码门禁同一公理
    #   （SEP.JudgmentCarrierStructural：判据载体 = 结构事实，非执行者叙述）。
    # 每条事实必带 Origin/DueWhen（四分事实见 Baselines\README.md）。
    Schema = 'gate-baseline-v1'
    Gate   = 'BatchScope'

    # 2026-11-17：切换到「Iteration 工作流核心框架 · P0 实施」授权单（ITR-P0 激活）。
    # 历史单（UI 运行缺陷·通用框架收口 UIF-*、构建框架 BLOCAL-*、构建执行框架 BUILDFAST-*）均已落盘；
    # 其未提交产物已逐项登记到新单 preexisting（含 Environment/CentralTest 与 Surface* 相关文件），切换后不会被判越界。
    # 守卫实际路径 = Environment\CentralTest\Tools\Gate\Process\Check-BatchScope.ps1（旧注释指向不存在的 Operation\DSL\Process）。

    Manifest = @{ Value = 'Docs\analysis\2026\11\11.17\2026-11-17-Iteration工作流核心框架-P0实施.batches.json'; Origin = 'Derived'; DueWhen = '' }

    # 正对照下限：活动批的允许面模式数须 ≥ 此值（防授权单被掏空 ⇒ 判据无标的假绿）。
    MinAllowPatterns = @{ Value = 3; Origin = 'Derived'; DueWhen = '' }
}

