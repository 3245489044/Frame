@{
    # ===== VerifyScope 注册表（`_` 前缀 ⇒ 非单件基线）=====
    # 语义：验证「局部面」免授权直跑；「全量面」默认禁止，须持授权（用户裁决 2026-10-15）。
    #   消费方 = Environment\CentralTest\Internal\Invoke-AgentRegression.ps1（矩阵执行体）
    #          ∧ Environment\CentralTest\Internal\Get-VerifyPlan.ps1（只读计划）
    #   裁决原语单源 = Baselines\VerifyScope.psm1（禁各消费方手写解析）
    Schema = 'verify-scope-v1'

    # 默认禁止全量：true = 未持授权时全量面 fail-closed（禁静默放大为全面测试）
    FullRunRequired = @{ Value = $true; Origin = 'Verdict'; DueWhen = '全量面授权机制稳定后按实测重裁' }

    # 全量面枚举（结构事实）：全量入口已删除 ⇒ 空集；任何放大面都不得被当作局部面放行。
    FullScopeKinds = @()

    # 宿主授权令牌通道（由宿主进程注入；文件面仅声明通道名，禁执行者自授权）
    GrantTokenEnvVar = @{ Value = 'WF_VERIFY_FULL_GRANT'; Origin = 'Derived'; DueWhen = '' }

    # 批次授权单中承载全量授权的字段名（machine-readable；缺字段 = 未授权）
    GrantField = @{ Value = 'verify'; Origin = 'Derived'; DueWhen = '' }
}
