@{
    # ===== OperationLayerIsolation 门禁基线（单源；守卫 = Operation\DSL\Meta\Check-OperationLayerIsolation.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'OperationLayerIsolation'

    # 正对照/债务基线（防解析面失效 ⇒ 棘轮恒真）
    OperationProject = @{ Value = 12;  Origin = 'Derived'; DueWhen = '可由 modules.json 的 Operation 工程数复算 ⇒ 后续改由生成器产出（2026-11-11 实测 12；依据提交 98654e71 删除 FunctionExecutionFramework.csproj）' }
    ProjMap          = @{ Value = 121; Origin = 'Derived'; DueWhen = '可由 ProjectReference 解析数复算 ⇒ 后续改由生成器产出' }
    # 悬空同层引用债务基线（只减不增）：原 4 条 = 孤儿工程 FunctionExecutionFramework.csproj 的 4 条失效相对路径；
    # 该工程已于 2026-11-11（提交 98654e71）清理，实测 0 ⇒ 归零（任何悬空同层引用即违规）。
    DanglingDebt     = @{ Value = 0;   Origin = 'Derived'; DueWhen = '已归零（提交 98654e71 删除孤儿工程，实测 0）' }
}
