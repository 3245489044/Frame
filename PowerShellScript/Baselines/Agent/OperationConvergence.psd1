@{
    # ===== Operation 框架化收敛基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Agent\Boundary\Check-Operation*Single.ps1）=====
    # 语义：G0 历史冻结 + 当前值随批次更新（Value = 当前实测，Target = 终态；只降不升的键仍按棘轮判定）。
    # Mode：shadow = 只报告不判红（G0 起步）；enforce = 按判据判红（对应批次完成后翻档）。
    # 翻档是一行声明，不改代码（同 BuildScope / CallGovernance 口径）。
    # 计数四分事实：Value / Target / Origin / DueWhen；同一事实只在本文件或 OperationDataPlane.psd1 之一登记。
    Schema = 'operation-convergence-v1'
    Gate   = 'OperationConvergence'
    Mode   = 'enforce'

    # 扫描面下限（防「目录被挪走 ⇒ 0 命中 ⇒ 假绿」）
    ScanFloors = @{
        MinOperationFiles = @{ Value = 30; Origin = 'Derived'; DueWhen = 'G1–G3 删除 10 文件后实测 33；再删须同步下调' }
        MinRuntimeFiles   = @{ Value = 4;  Origin = 'Derived'; DueWhen = 'G2 处理器退役后实测 5；再删须同步下调' }
        MinGatherPoints   = @{ Value = 10; Origin = 'Derived'; DueWhen = '实测 10；只增不减（删点须评审）' }
        MinRuntimes       = @{ Value = 1;  Origin = 'Derived'; DueWhen = 'runtime-catalog.json 实测 4；新增 runtime 时同步' }
    }

    Counts = @{
        # ── G1 · Select 归 Gather（INodeSelectionPort 家族清零 + 点/视图单源）──
        # NodeSelectionQuery 保留为「选择描述符」（Digest 黄金样本的形态载体）；读端口才是被删除的第二路径。
        SelectionQueryDefs     = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = 'G1 保留（描述符）；删除须同步 5 条 Digest 黄金样本' }
        SelectionAdapters      = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'G1 已完成（两个适配器均已删）' }
        OperationGatherPoints  = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = 'G1 已完成（点表 agent.operation）' }
        OperationGatherViews   = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = 'G1 已完成（视图 operation-run）' }

        # ── G2 · Process 归 Pipeline/Recipe（处理器契约清零 + recipe 单目录）──
        ProcessorInterfaceDefs = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'G2 已完成（IProcessor 已删）' }
        ProcessorSpecDefs      = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'G2 已完成（ProcessorSpec 已删）' }
        RecipeCatalogDefs      = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = 'G2 已完成（IOperationRecipeCatalog）' }
        # recipe 按 runtime 目录逐条派生（静态只数「声明点」；runtime 数 = recipe 数由目录构造保证，见 OperationRecipeCatalog）。
        RecipeDeclarations     = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = 'G2 已完成（目录声明点 = 1）' }

        # ── G3 · Write 归 ApplyStage + 单一装配点 ──
        WiringFiles                  = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'G3 已完成（三文件已删）' }
        WiringResolveRefs            = @{ Value = 0; Target = 0; Origin = 'Derived'; DueWhen = 'G3 已完成（Resolve<OperationWiring*> = 0）' }
        AssemblySegmentRegistrations = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = 'G3 已完成（D+ 段注册）' }
        ApplyStageDefs               = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = 'G3 已完成（ApplyStage）' }
        UpsertCalls                  = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = 'G3 已完成（唯一调用点在 ApplyStage）' }
        ApplyCalls                   = @{ Value = 0; Target = 1; Origin = 'Derived'; DueWhen = 'G3：Entry 不再直调；recipe 末段调用（上限 1）' }

        # ── 通用上下文转换框架（C1–C4）──
        # 每个 FormatId 恰一个 codec（program + workflow + chat + template + cline）
        ContextCodecImpls            = @{ Value = 5; Target = 5; Origin = 'Derived'; DueWhen = 'P4 上下文供给：新增 chat/template 格式后实测 5（一个 FormatId 一个实现）' }
        ContextCodecRegistries       = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = '注册表唯一构造点（组合根）' }
        ContextCodecRegistrations    = @{ Value = 5; Target = 5; Origin = 'Derived'; DueWhen = 'P4 上下文供给：5 个已实现 codec 各注册一次' }
        ContextConversionPipelines   = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = '流水线唯一构造点' }
        ResultProjectionImpls        = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = 'IOperationResultProjection 唯一实现' }
        EmptyResultVisible           = @{ Value = 1; Target = 1; Origin = 'Derived'; DueWhen = '空结果原因码生产点（result-projection-empty）' }
    }
}
