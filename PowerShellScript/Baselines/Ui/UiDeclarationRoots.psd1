@{
    # ============================================================
    # UI 声明根单源（唯一数值来源）
    #   读取实现 = Frame\PowerShellScript\Baselines\UiDeclarationRoots.psm1::Get-UiDeclarationRoots
    #   消费方   = DeclarationPathResolver / Generate-UiDeclaration / UI 声明类门禁
    #   切根（P3-4d）= 把 Active 从 'agent' 改成 'card'（一行，门禁与生成器逻辑零改动）
    #   禁：门禁/生成器内再手写 Projects\Plug\Agent\Config\ui 或 ...\src\Agent.Ui
    # ============================================================
    Schema = 'ui-declaration-roots-v1'
    # 切根开关（2026-11-28 已翻转 = card）：声明真源在 Card；Agent 运行期装载面由部署链
    # （Projects\Card\Tools\Sync-DeclarationArtifacts.ps1 的 RuntimeArtifacts 段）同步到
    # Projects\Plug\Agent\Config\ui。回退 = 本行改回 'agent' + 反向部署一次。
    # 验证记录见 Docs\analysis\2026\11\11.28\2026-11-28-Agent零UI-实施记录-B0B1B2B3.md。
    Active = 'card'

    Profiles = @{
        # 现状：声明源与产物都在 Agent Config\ui，C# 生成物在 Agent.Launcher\AgentUi（原 Agent.Ui 已并入）。
        agent = @{
            ConfigRoot    = 'Projects\Plug\Agent\Config'
            SourceRoot    = 'Projects\Plug\Agent\Config\ui'
            ArtifactRoot  = 'Projects\Plug\Agent\Config\ui'
            CsRoot        = 'Projects\Plug\Agent\src\Agent.Launcher\AgentUi'
            GeneratedJson = 'ui-declaration.generated.json'
            GeneratedCs   = 'Ui\Views\Declaration\GeneratedUiDeclaration.g.cs'
        }

        # 目标（P3-4d 切换）：声明源与产物在 Card config\ui，过渡期 C# 生成物仍落 Agent 宿主（P3-4c）
        card = @{
            ConfigRoot    = 'Projects\Card\config'
            SourceRoot    = 'Projects\Card\config\ui'
            ArtifactRoot  = 'Projects\Card\config\ui'
            CsRoot        = 'Projects\Plug\Agent\src\Agent.Launcher\AgentUi'
            GeneratedJson = 'ui-declaration.generated.json'
            GeneratedCs   = 'Ui\Views\Declaration\GeneratedUiDeclaration.g.cs'
        }
    }

    # 单产物路径（与 Profile 无关：由生成器 -ConfigRoot 决定语义，路径本身固定）
    Products = @{
        parts   = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\workspace-parts.generated.json'
        texts   = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\workspace-texts.generated.json'
        feature = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\feature.generated.json'
        axis    = 'Projects\Plug\Agent\src\Agent.Contract\Workspace\ui-axis.generated.json'
        dataSurfaces = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\data-surfaces.generated.json'
    }
}
