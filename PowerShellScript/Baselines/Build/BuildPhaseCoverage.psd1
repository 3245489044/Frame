@{
    # ===== BuildPhaseCoverage 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Build\Check-BuildPhaseCoverage.ps1）=====
    # 事实行 = @{ Value; Origin; DueWhen }（GateBaselines U9/U11）；消费端一律读 .Value。
    # 语义：衡量「我们是否知道时间花在哪」（元指标 M9），不衡量系统快不快。
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildPhaseCoverage'

    # 覆盖段（顶层、互斥）：Σ / total_ms = 可归因比例。
    CoverageFields = @{ Value = @('decision_ms', 'prebuild_ms', 'execute_ms', 'evidence_ms', 'effective_ms'); Origin = 'Derived'; DueWhen = '' }

    # 必填段字段（缺字段 = 判据不可判定，不压平为 0）；段名单源 = PlanSnapshotMeter 的 phase 词汇表。
    RequiredFields = @{ Value = @('total_ms', 'decision_ms', 'prebuild_ms', 'phaseprep_ms', 'msbuild_ms', 'prove_ms', 'consumed_ms', 'assert_ms', 'execute_ms', 'refs_ms', 'evidence_ms', 'effective_ms'); Origin = 'Derived'; DueWhen = '' }

    # 覆盖率下限（棘轮：只升不降）。缺口 >5% ⇒ 先补计时点，禁下调本值。
    MinCoverageRatio = @{ Value = 0.95; Origin = 'Derived'; DueWhen = '首次真实 launch 出数后复核；只升不降' }

    # execute 子账允许偏差（阶段循环内的调度/日志开销）。
    NestedTolerance = @{ Value = 0.05; Origin = 'Derived'; DueWhen = '' }
}
