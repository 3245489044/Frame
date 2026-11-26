@{
    # ===== ConsumedClosure 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-ConsumedClosure.ps1）=====
    # 判据：身份判据只记录不裁决（MSBuild 内 -Mode Assert=0 · SkipProvenanceAssert=0）·
    #       作用域 = 改动面 ∪ 声明边（closure:target-map）∪ 身份闭包（closure:identity）·
    #       不可归属漂移走批次末单一出口（block ≠ MSB 错误）。
    Schema = 'gate-baseline-v1'
    Gate   = 'ConsumedClosure'

    ProvenanceTargets = @{ Value = 'Projects\BuildFramework\Graph\Provenance.targets'; Origin = 'Derived'; DueWhen = '' }
    ScopeModule       = @{ Value = 'Projects\BuildFramework\Mapping\BuildScope.psm1'; Origin = 'Derived'; DueWhen = '' }
    WriterScript      = @{ Value = 'Projects\BuildFramework\Bake\Sync-ConsumedProvenance.ps1'; Origin = 'Derived'; DueWhen = '' }
    KernelModule      = @{ Value = 'Frame\PowerShellScript\Share\BuildGeneration\BuildGeneration.psm1'; Origin = 'Derived'; DueWhen = '' }
    Declarations      = @{ Value = 'Projects\BuildFramework\Graph\props\ProvenanceSets.props'; Origin = 'Derived'; DueWhen = '' }
    Planner           = @{ Value = 'Projects\BuildFramework\Plan\PlanRun.psm1'; Origin = 'Derived'; DueWhen = '' }

    # 第二真值开关扫描面（未列出 ≠ 未禁止：新增脚本根须登记）。
    ScanRoots = @(
        'Projects\BuildFramework'
        'Frame\CsharpPrj'
        'Frame\PowerShellScript'
    )

    # 正对照下限（防扫描面坍缩 ⇒ 闭包恒空 ⇒ 假绿）：实测 Agent 43 + FileDriven 8 = 51。
    SidecarFloor = @{ Value = 51; Origin = 'Derived'; DueWhen = '' }
    # ===== 事实契约（CC9/CC15）：每 schema 唯一写点 + 唯一生产者落盘目录 =====
    FactsDirRel      = @{ Value = 'Data\Tests\build-plan\launch\facts'; Origin = 'Derived'; DueWhen = '' }
    FactsManifestSchema = @{ Value = 'facts-manifest-v1'; Origin = 'Derived'; DueWhen = '' }
    DecisionTable    = @{ Value = 'Projects\BuildFramework\Scope\BuildScopeDecision.psd1'; Origin = 'Derived'; DueWhen = '' }
    FactsSchemas     = @{ Value = @{
            scope       = 'scope-facts-v1'
            identity    = 'identity-facts-v1'
            closure     = 'closure-facts-v1'
            attribution = 'attribution-facts-v1'
        }; Origin = 'Derived'; DueWhen = '' }
}
