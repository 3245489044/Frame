@{
    # ===== NoFullBake 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-NoFullBake.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'NoFullBake'

    ProductEntry   = @{ Value = 'Projects\BuildFramework\Entry\Build-Product.ps1'; Origin = 'Derived'; DueWhen = '' }
    EffectiveEntry = @{ Value = 'Projects\BuildFramework\Entry\Build-Effective.ps1'; Origin = 'Derived'; DueWhen = '' }
    # 启动器调用面（N6：实参契约；禁传已移除的 -TargetIds）
    LaunchEntry    = @{ Value = 'Frame\PowerShellScript\Share\Launch\Invoke-LaunchEntry.ps1'; Origin = 'Derived'; DueWhen = '' }
    # 其它 Build-Effective 调用点（N6 AST 形参契约逐点校验；键集必须 ⊆ Build-Effective param）
    EffectiveCallers = @(
        @{ Name = '验证入口'; Value = 'Environment\CentralTest\Internal\Invoke-Verify.ps1' }
    )
}
