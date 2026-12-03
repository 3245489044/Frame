@{
    # ===== FrameDomainLeak 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Meta\Check-FrameDomainLeak.ps1）=====
    # 事实行 = @{ Value; Origin; DueWhen }（GateBaselines U9/U11）；消费端一律读 .Value。
    Schema = 'gate-baseline-v1'
    Gate   = 'FrameDomainLeak'

    # 框架内核扫描根（仓库相对；新增通用框架目录 = 在此增一行，不改判定代码）。
    Roots = @{
        Value   = @(
            'Frame\PowerShellScript\Share\BuildGeneration',
            'Frame\PowerShellScript\Share\BuildChangeSet',
            'Frame\CsharpPrj\Modules\Frameworks\WorkIdentity',
            'Frame\CsharpPrj\Modules\Frameworks\DeliveryChain',
            'Frame\CsharpPrj\Modules\Frameworks\Ownership',
            'Frame\CsharpPrj\Modules\Frameworks\DecisionAxes',
            'Frame\CsharpPrj\Modules\Frameworks\FailurePolicy'
        )
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 扫描扩展名（C# 内核与 PowerShell 内核共用同一判据面；缺省兼容旧值）。
    Extensions = @{
        Value   = @('.ps1', '.psm1', '.cs')
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 内核禁用的领域词（产品/仓/领域名；声明面文件不受此限）。
    DomainWords = @{
        Value   = @('Agent', 'FileDriven', 'PrjBridge', 'CsharpPrj', 'Surface', 'Glass', 'Backdrop', 'Slot', 'Card', 'Html', 'WinForms', 'Gdi')
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 允许清单：只允许登记「声明面」文件（内核目录内登记 ⇒ L3 判红）。
    AllowFiles = @{
        Value   = @()
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 正对照下限：扫描面文件数低于此值 ⇒ L1 判红（判据无标的）。
    MinScannedFiles = @{
        Value   = 1
        Origin  = 'Derived'
        DueWhen = ''
    }
}
