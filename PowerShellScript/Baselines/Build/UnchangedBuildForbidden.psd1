@{
    # ===== UnchangedBuildForbidden 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-UnchangedBuildForbidden.ps1）=====
    # 判据：无改动工程不可编译（I1）· 新鲜度按消费面判定（I2）· bake 面 = 改动工程（I3）。
    Schema = 'gate-baseline-v1'
    Gate   = 'UnchangedBuildForbidden'

    # 作用域判据单源（模块 + 声明面）
    ScopeModule      = @{ Value = 'Projects\BuildFramework\Mapping\BuildScope.psm1'; Origin = 'Derived'; DueWhen = '' }
    ScopeDeclaration = @{ Value = 'Frame\PowerShellScript\Baselines\Build\BuildScope.psd1'; Origin = 'Derived'; DueWhen = '' }
    BakeTargets      = @{ Value = 'Projects\BuildFramework\Graph\CsharpBakeDeploy.targets'; Origin = 'Derived'; DueWhen = '' }
    ProvenanceModule = @{ Value = 'Frame\PowerShellScript\Share\BuildGeneration\BuildGeneration.psm1'; Origin = 'Derived'; DueWhen = '' }

    # U1：三个消费点（缺一即假绿；源码计数必须 = 3）
    Consumers = @(
        @{ Name = '生效入口'; Value = 'Projects\BuildFramework\Entry\Build-Effective.ps1' }
        @{ Name = '产品入口'; Value = 'Projects\BuildFramework\Entry\Build-Product.ps1' }
        @{ Name = '验证入口'; Value = 'Environment\CentralTest\Internal\Invoke-Verify.ps1' }
    )

    # U2：禁内联改动判定（重复实现 = 0）
    InlineGitOwners = @(
        @{ Name = '产品入口'; Value = 'Projects\BuildFramework\Entry\Build-Product.ps1' }
    )
}
