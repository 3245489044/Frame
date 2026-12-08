@{
    # 图写观测单源（棘轮只降不升）：旧 Action 端口归零；唯一 sink 字段与唯一调用点；观测面禁同步等待。
    Schema = 'gate-baseline-v1'
    Gate   = 'GraphWriteObservationSingle'

    Value = @{ Value = @(
        @{ Key = 'legacy-write-tap'; Count = 0 }
        @{ Key = 'observer-field'; Count = 1 }
        @{ Key = 'observer-invoke'; Count = 1 }
        @{ Key = 'sync-wait-in-tap'; Count = 0 }
    ); Origin = 'Derived'; DueWhen = '' }
}
