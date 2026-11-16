@{
    # ===== NoFullBake 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-NoFullBake.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'NoFullBake'

    ProductEntry   = @{ Value = 'Projects\BuildFramework\Entry\Build-Product.ps1'; Origin = 'Derived'; DueWhen = '' }
    EffectiveEntry = @{ Value = 'Projects\BuildFramework\Entry\Build-Effective.ps1'; Origin = 'Derived'; DueWhen = '' }
}
