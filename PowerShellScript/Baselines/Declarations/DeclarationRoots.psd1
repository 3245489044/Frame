@{
    # ===== DeclarationRoots 门禁基线（单源；守卫 = Gate\Declarations\Check-DeclarationRoots.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'DeclarationRoots'

    # C3 正对照（防假绿）：根清单条目数下限
    RootCount = @{ Value = 7; Origin = 'Derived'; DueWhen = '' }

    # 每个根按 kinds 递归枚举到的文件数下限
    MinFilesPerRoot = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
}
