@{
    # ===== McpSemantics 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Agent\Contract\Check-McpSemantics.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'McpSemantics'

    # 判据面下限（防取数面漂移导致假绿）：MS1..MS5 + SelfTest 计数
    MinChecks = @{ Value = 5; Origin = 'Derived'; DueWhen = '判据增删时同步；只减不增须给理由' }

    # 调用点计数基线（正对照：扫描面坍缩即红）
    CallSites = @{ ToolRouterContextOverloads = 1; DelegateTrackContextOverloads = 1; StructuredExtractors = 1 }
}
