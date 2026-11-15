@{
    # 渲染层边界冻结基线（棘轮；守卫 = Environment\CentralTest\Tools\Gate\Process\Check-SurfaceRenderBoundary.ps1）
    # 语义：`<相对 RenderingRoot 的文件路径>|<命名空间>` 逐条登记；基线外新增边判红；
    #   P2/P3 搬迁时删行（只降不升），登记但已失效的边只报可销账、不拦。
    # 命名空间口径：`Share.*` 中排除 Rendering 自身（Share.Conversation.Rendering[.…]）；载体契约 SurfacePaint.* 单独点名。
    Schema        = 'gate-baseline-v1'
    Gate          = 'SurfaceRenderBoundary'
    RenderingRoot = 'Frame\CsharpPrj\Share\Frameworks\Conversation\Rendering'

    AllowedEdges = @(
        # —— 顶层（领域绑定 / 历史键文法）——
        'ConversationRenderItem.cs|Share.Conversation'
        'ConversationRenderItem.cs|Share.Conversation.Presentation'
        'ConversationFramePolicy.cs|Share.Conversation.Presentation'
        'AttachPlanner.cs|Share.Conversation.Presentation'
        'RenderSurfaceCatalog.cs|Share.Conversation.ContextBinding'
        'RenderSurfaceCatalog.cs|Share.Conversation.Presentation'
        # —— Surface 子树：呈现声明边（P3 经 IPresentationCatalog 切断） ——
        'Surface\Declarations\SurfaceDeclarations.cs|Share.Conversation.Presentation'
        'Surface\Pipeline\SurfaceRenderPipeline.cs|Share.Conversation.Presentation'
        # —— Surface 子树：Share 机制边（P3 经端口切断） ——
        'Surface\Pipeline\SurfaceRenderPipeline.cs|Share.Projection'
        'Surface\Gather\SurfaceFrameContext.cs|Share.SurfacePaint.Hosting'
        'Surface\Gather\SurfaceComposeGatherModule.cs|Share.SurfacePaint.Hosting'
        'Surface\Visual\SurfaceLight.cs|SurfacePaint.Contracts'
        'Surface\Visual\SurfaceLightPointer.cs|SurfacePaint.Contracts'
        'Surface\Gather\SurfacePointerGatherModule.cs|SurfacePaint.Contracts'
    )

    # 边数棘轮：只减不增（每删一条 AllowedEdges 同步减 Value；归零即边界切净）。
    # 2026-11-15 P2/P3：68 个纯机制文件下沉 SurfaceDeclare/SurfaceCompose，销账 4 条（FrameComposer/FoldPlanner/UiSurfaceNode/
    # SurfaceCapabilityContract）；余 14 条为仍留 Share 的域适配/宿主聚拢/载体契约边。
    AllowedEdgeCount = @{ Value = 14; Origin = 'Debt'; DueWhen = 'P2/P3 搬迁完成后逐条销账至 0' }

    # 适配层白名单（P4 收敛；棘轮：只减不增）：Rendering 子树只允许这些「域适配/宿主聚拢/载体契约」文件，
    #   新增文件必须先在此登记并说明归属；机制文件一律落 Modules\Frameworks\SurfaceDeclare / SurfaceCompose。
    AllowedFiles = @(
        # 顶层：域记录与端口适配
        'AttachPlanner.cs'
        'ConversationFramePolicy.cs'
        'ConversationRenderItem.cs'
        'ConversationRenderItemMapping.cs'
        'ConversationRolePresentation.cs'
        'IConversationRenderer.cs'
        'ISkillBlockKeyRule.cs'
        'RenderSurfaceCatalog.cs'
        'SkillBlockMapping.cs'
        'SkillHistoryMapper.cs'
        # Surface：声明闭包（域声明聚合）
        'Surface\Declarations\SurfaceDeclarations.cs'
        # Surface：诊断视图（会话风格事实）
        'Surface\Diagnostics\StyleFactView\StyleFactBaseline.cs'
        'Surface\Diagnostics\StyleFactView\StyleFactView.cs'
        # Surface：宿主聚拢模块（Gather 注入面）
        'Surface\Gather\SurfaceComposeGatherModule.cs'
        'Surface\Gather\SurfaceFoundationGatherModule.cs'
        'Surface\Gather\SurfaceFrameContext.cs'
        'Surface\Gather\SurfaceGatherModule.cs'
        'Surface\Gather\SurfacePlanGatherModule.cs'
        'Surface\Gather\SurfacePointerGatherModule.cs'
        # Surface：管线（Share.Projection 载体注册）
        'Surface\Pipeline\SurfaceRenderPipeline.cs'
        # Surface：选择（会话选择源）
        'Surface\Selection\SurfaceSelectionProvider.cs'
        'Surface\Selection\UiThemeSelection.cs'
        # Surface：载体契约绑定（SurfacePaint.Contracts / 光照数学）
        'Surface\Visual\SurfaceLight.cs'
        'Surface\Visual\SurfaceLightPointer.cs'
    )
}
