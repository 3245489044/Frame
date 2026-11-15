@{
    # ===== BakeRefsCoverage 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BakeRefsCoverage.ps1）=====
    # 事实行 = @{ Value; Origin; DueWhen }（GateBaselines U9/U11）；消费端一律读 .Value。
    Schema = 'gate-baseline-v1'
    Gate   = 'BakeRefsCoverage'

    # J1 棘轮：具名清单条目数下限（2026-11-15 实测 94 条；只降不升）。
    MinNamedAssemblies = @{ Value = 90; Origin = 'Derived'; DueWhen = '' }

    # J3 正对照：扫描面 Frame 程序集数下限（2026-11-15 manifest count=162；低于此值视为面坍缩）。
    MinFrameAssemblies = @{ Value = 150; Origin = 'Derived'; DueWhen = '' }

    # 第三方前缀（同名文件在 Frame 输出目录出现 ≠ Frame 自产；由 PackageReference 复制）。
    ThirdPartyPrefixes = @{
        Value   = @('Microsoft.', 'System.', 'Newtonsoft.', 'runtime.', 'netstandard')
        Origin  = 'Derived'
        DueWhen = ''
    }
}
