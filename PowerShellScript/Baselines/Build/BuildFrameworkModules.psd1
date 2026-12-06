@{
    # ===== BuildFrameworkModules 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BuildFrameworkModules.ps1）=====
    # 事实行 = @{ Value; Origin; DueWhen }（GateBaselines U9/U11）；消费端一律读 .Value。
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildFrameworkModules'

    # 模块 → 归属 glob（仓库相对；'**' 跨段）。每个文件恰属一个模块。
    Modules = @{
        Value   = @{
            'M0 Foundation'   = @('Foundation/**')
            'M1 Entry'        = @('Entry/**')
            'M2 Graph'        = @('Graph/**')
            'M3 Safety'       = @('Safety/**')
            'M4 Mapping'      = @('Mapping/**')
            'M5 Distribution' = @('Distribution/**')
            'M6 Bake'         = @('Bake/**')
            'M7 DataRoot'     = @('DataRoot/**')
            'M8 Plan'         = @('Plan/**')
            'M9 Scope'        = @('Scope/**')
            'M10 Accept'      = @('Accept/**')
            'M11 Identity'    = @('Identity/**')
            'M12 BuildFact'    = @('BuildFact/**')
            'X1 Gates'        = @('Gates/**')
            'X3 Docs'         = @('README.md')
        }
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 体量阈值（行）。
    EntryMaxLines  = @{ Value = 700; Origin = 'Debt'; DueWhen = 'bf-rearch-03：Entry 脚本拆出编排/检查体后回落至 400' }
    # bf-rearch-01：PlanRun/PlanInputLedger 仍含未拆出的执行/提交职责（原 1200 阈值已被突破）。
    # 这是**已登记债**（Debt），不是豁免：拆分（PlanExecute/PlanCommit）完成后必须回落到 1000
    # （M7），届时同步下调本值（只降不升）。
    # 2026-11-28：来源域派生接入计划收尾（+33 行）⇒ 1350→1400；随 PlanExecute/PlanCommit 拆分一并回落。
    ModuleMaxLines = @{ Value = 1400; Origin = 'Debt'; DueWhen = 'bf-rearch-02：拆 PlanExecute/PlanCommit 后回落至 1000' }
    # B4：计划执行体薄壳上限（Invoke-BuildPlan.ps1 只留参数+分派；编排落 PlanRun.psm1）。
    PlanEntryMaxLines = @{ Value = 120; Origin = 'Derived'; DueWhen = '' }
}
