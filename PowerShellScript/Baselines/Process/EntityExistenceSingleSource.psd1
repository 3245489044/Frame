@{
    # GP-2 实体存在性单源基线（棘轮只降不升）：直读探针 0、实现 2（未装配桩 + 注册表）、重复前置检查 0、未映射可见 1；
    # 折叠消除：absent-literal=0（业务面禁自拼「目标不存在」）、fold-send-resolver=1（仅已证实不存在的唯一出口）。
    # 说明：ge 键（probe-consume / selfproof-registered / selfproof-consumed / coverage-gateway / coverage-writer）为 floor，
    # 不入基线（防「基线抬升即绿」）。
    Schema = 'gate-baseline-v1'
    Gate   = 'EntityExistenceSingleSource'

    Value = @{ Value = @(
        @{ Key = 'direct-probe'; Count = 0 }
        @{ Key = 'existence-impl'; Count = 2 }
        @{ Key = 'duplicate-precheck'; Count = 0 }
        @{ Key = 'unmapped-visible'; Count = 1 }
        @{ Key = 'absent-literal'; Count = 0 }
        @{ Key = 'fold-send-resolver'; Count = 1 }
    ); Origin = 'Derived'; DueWhen = '' }
}

