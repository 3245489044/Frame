@{
    Schema  = 'ui-bundle-single-v1'
    Carrier = '源码静态计数（ui.generated.json 文件读点）+ 声明/产物逐字节比对'
    ReadPoints = @{
        # 棘轮：只降不升。M1 目标 = 1（UiDeclarationLoader）；超标即红，低于基线仅提示下调。
        Baseline = 1
        Target   = 1
        Note     = '2026-11-16 收口为 1（唯一读点 = UiDeclarationLoader；Agent 的同名 ui-program 产物不计入）。只降不升。'
    }
    IncludesFloor = 8
    PipelineModeSites = @{
        # 四道闸模式的装配站点数（排除定义文件 SurfaceCompositionRoot.cs）。棘轮：只降不升。
        # 2026-11-16 收口为 0：Host 改由 UiPipelineModeFactory.ToSurfaceMode(plan) 裁决（声明 × 宿主事实）。
        Baseline = 0
        Target   = 0
        Note     = '2026-11-16 站点 0：GameEditor.Host 不再硬编码档位；唯一构造点 = UiPipelineModeFactory（UB10 另判该文件恰 1 处）。'
    }
}
