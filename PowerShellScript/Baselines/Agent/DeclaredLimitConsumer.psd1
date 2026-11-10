@{
    # ===== DeclaredLimitConsumer 门禁基线（单源；守卫 = Operation\DSL\Agent\Contract\Check-DeclaredLimitConsumer.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'DeclaredLimitConsumer'

    # 判据面下限：limits.json 规则消费(1) + agent.nodes/hops 消费(1) + 正负对照(1)
    MinChecks = @{ Value = 3; Origin = 'Derived'; DueWhen = 'limits.json 规则增删时同步' }
}
