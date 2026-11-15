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
        'Surface\Composition\FrameComposer.cs|Share.Conversation.Presentation'
        'Surface\Composition\FoldPlanner.cs|Share.Conversation.Presentation'
        'Surface\Declarations\SurfaceDeclarations.cs|Share.Conversation.Presentation'
        'Surface\Model\UiSurfaceNode.cs|Share.Conversation.Presentation'
        'Surface\Pipeline\SurfaceRenderPipeline.cs|Share.Conversation.Presentation'
        # —— Surface 子树：Share 机制边（P3 经端口切断） ——
        'Surface\Pipeline\SurfaceRenderPipeline.cs|Share.Projection'
        'Surface\Gather\SurfaceFrameContext.cs|Share.SurfacePaint.Hosting'
        'Surface\Gather\SurfaceComposeGatherModule.cs|Share.SurfacePaint.Hosting'
        'Surface\Visual\SurfaceLight.cs|SurfacePaint.Contracts'
        'Surface\Visual\SurfaceLightPointer.cs|SurfacePaint.Contracts'
        'Surface\Gather\SurfacePointerGatherModule.cs|SurfacePaint.Contracts'
        'Surface\Model\SurfaceCapabilityContract.cs|SurfacePaint.Contracts'
    )

    # 边数棘轮：只减不增（每删一条 AllowedEdges 同步减 Value；归零即边界切净）。
    AllowedEdgeCount = @{ Value = 18; Origin = 'Debt'; DueWhen = 'P2/P3 搬迁完成后逐条销账至 0' }
}
