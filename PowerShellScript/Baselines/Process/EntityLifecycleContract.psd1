@{
    # 实体生命周期契约（棘轮只降不升）：值域/注册表/kernel/端口各 1 定义点；删除面文本状态判定终态 0。
    Schema = 'gate-baseline-v1'
    Gate   = 'EntityLifecycleContract'

    Value = @{ Value = @(
        @{ Key = 'face-state-def'; Count = 1 }
        @{ Key = 'registry-def'; Count = 1 }
        @{ Key = 'kernel-def'; Count = 1 }
        @{ Key = 'port-def'; Count = 1 }
        @{ Key = 'text-status-judgement'; Count = 3 }
    ); Origin = 'Derived'; DueWhen = '' }
}
