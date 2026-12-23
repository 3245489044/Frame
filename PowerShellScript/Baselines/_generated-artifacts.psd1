@{
    # ===== 生成物 → 生成器 登记表（守卫 = Operation\DSL\Meta\Check-GeneratedArtifactsDrift.ps1）=====
    # 语义：产物唯一手写源 = 生成器的输入；产物本体禁止手工编辑。
    #   守卫三段：① 产物存在 ② 哨兵在位（手改即失守） ③ 复算到 temp 逐字比对 ⇒ 漂移即红。
    # 未登记者不检；新增生成物必须在此登记（否则为无人看守产物）。
    # 例外：compute.manifest.json 是按需产物（随 DeclaredBundle 输出目录生成，生成器 = Generate-DeclaredBundle.ps1 -Kind compute）；
    #   仓库当前无含 [Compute] 的已入库配置，故无受检实例可登记；首个入库实例出现时必须补登记。
    Schema    = 'generated-artifacts-v1'
    Canonical = 'Frame\PowerShellScript\Baselines\README.md'

    Artifacts = @(
        @{
            Name               = 'ModulePathsProps'
            Artifact           = 'Frame\generated\ModulePaths.generated.props'
            Generator          = 'Frame\PowerShellScript\Share\Solution\Generate-ModulePaths.ps1'
            GeneratorArgs      = @{ OutputFile = '{TEMP}' }
            Kind               = 'Text'
            IgnoreLinePatterns = @('生成时间:')
            SentinelPattern    = '此文件由 Generate-ModulePaths.ps1 自动生成'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Solution\Generate-ModulePaths.ps1'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'FunctionIndex'
            Artifact           = 'Frame\PowerShellScript\PScriptManager\Framework\ps-function-index.json'
            Generator          = 'Frame\PowerShellScript\PScriptManager\Framework\Build-FunctionIndex.ps1'
            GeneratorArgs      = @{ IndexOut = '{TEMP}' }
            Kind               = 'Json'
            IgnoreJsonFields   = @('builtAt')
            SentinelPattern    = 'ps-function-owner-index-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\PScriptManager\Framework\Build-FunctionIndex.ps1'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'ContractIndex'
            Artifact           = 'Frame\CsharpPrj\generated\ContractIndex.json'
            Generator          = 'Frame\PowerShellScript\Share\Index\Build-ContractIndex.ps1'
            GeneratorArgs      = @{ Update = $true; OutFile = '{TEMP}' }
            Kind               = 'Json'
            IgnoreJsonFields   = @('builtAt')
            SentinelPattern    = 'contract-index-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Index\Build-ContractIndex.ps1 -Update'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'DeclaredManifest'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\declared-manifest.json'
            Generator          = 'Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1'
            GeneratorArgs      = @{ ConfigRoot = 'Projects\Plug\Agent\Config'; OutFile = '{TEMP}'; Kind = 'manifest' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'declared-manifest-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1 -ConfigRoot Projects\Plug\Agent\Config -OutDir Projects\Plug\Agent\src\Agent.Core\Runtime\Declared'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'DeclaredRoundSpec'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\round-spec.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1'
            GeneratorArgs      = @{ ConfigRoot = 'Projects\Plug\Agent\Config'; OutFile = '{TEMP}'; Kind = 'roundspec' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'AgentLoop'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1 -ConfigRoot Projects\Plug\Agent\Config -OutDir Projects\Plug\Agent\src\Agent.Core\Runtime\Declared'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'DeclaredReferenceSchema'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\reference-schema.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1'
            GeneratorArgs      = @{ ConfigRoot = 'Projects\Plug\Agent\Config'; OutFile = '{TEMP}'; Kind = 'schema' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'cross_db_link'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1 -ConfigRoot Projects\Plug\Agent\Config -OutDir Projects\Plug\Agent\src\Agent.Core\Runtime\Declared'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'GeneratedDeclaredContracts'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Contract\WorkflowFunction\GeneratedDeclaredContracts.g.cs'
            Generator          = 'Frame\PowerShellScript\Share\Usharp\Generate-DeclaredConstants.ps1'
            GeneratorArgs      = @{ Manifest = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\declared-manifest.json'; OutFile = '{TEMP}' }
            Kind               = 'Text'
            IgnoreLinePatterns = @()
            SentinelPattern    = '此文件由 Generate-DeclaredConstants.ps1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Usharp\Generate-DeclaredConstants.ps1'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'GeneratedContractConstants'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Contract\Generated\GeneratedContractConstants.g.cs'
            Generator          = 'Frame\PowerShellScript\Share\Usharp\Generate-ContractConstants.ps1'
            GeneratorArgs      = @{ Manifest = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\declared-manifest.json'; OutFile = '{TEMP}' }
            Kind               = 'Text'
            IgnoreLinePatterns = @()
            SentinelPattern    = '此文件由 Generate-ContractConstants.ps1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Usharp\Generate-ContractConstants.ps1'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'GeneratedToolConstants'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Tool\Agent.Tool.Contract\Generated\GeneratedToolConstants.g.cs'
            Generator          = 'Frame\PowerShellScript\Share\Usharp\Generate-ContractConstants.ps1'
            GeneratorArgs      = @{ Manifest = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\declared-manifest.json'; OutFile = '{TEMP}'; SourceRoot = 'Projects\Plug\Agent\src\Agent.Tool\Agent.Tool.Contract'; TargetPrefix = 'Agent.Tool.Contract.' }
            Kind               = 'Text'
            IgnoreLinePatterns = @()
            SentinelPattern    = '此文件由 Generate-ContractConstants.ps1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Usharp\Generate-ContractConstants.ps1 -Manifest Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\declared-manifest.json -OutFile Projects\Plug\Agent\src\Agent.Tool\Agent.Tool.Contract\Generated\GeneratedToolConstants.g.cs -SourceRoot Projects\Plug\Agent\src\Agent.Tool\Agent.Tool.Contract -TargetPrefix Agent.Tool.Contract.'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'AgentKeySpace'
            Artifact           = 'Projects\Plug\Agent\Config\keyspaces\agent.keyspace.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1'
            GeneratorArgs      = @{ ConfigRoot = 'Projects\Plug\Agent\Config'; OutFile = '{TEMP}'; Kind = 'keyspace' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'agent.history'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1 -ConfigRoot Projects\Plug\Agent\Config -OutFile Projects\Plug\Agent\Config\keyspaces\agent.keyspace.generated.json -Kind keyspace'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'UiCommands'
            Artifact           = 'Projects\Plug\Agent\Config\commands\ui-commands.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1'
            GeneratorArgs      = @{ ConfigRoot = 'Projects\Plug\Agent\Config'; OutFile = '{TEMP}'; Kind = 'commands' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'ui-commands-v2'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1 -ConfigRoot Projects\Plug\Agent\Config -OutFile Projects\Plug\Agent\Config\commands\ui-commands.generated.json -Kind commands'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'ConcurrencyOptionsCs'
            Artifact           = 'Frame\CsharpPrj\Modules\Foundations\Concurrency\Generated\ConcurrencyOptions.g.cs'
            Generator          = 'Frame\PowerShellScript\Share\Concurrency\Generate-ConcurrencyOptions.ps1'
            GeneratorArgs      = @{ Target = 'cs'; OutFile = '{TEMP}' }
            Kind               = 'Text'
            IgnoreLinePatterns = @()
            SentinelPattern    = '此文件由 Generate-ConcurrencyOptions.ps1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Concurrency\Generate-ConcurrencyOptions.ps1'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'ConcurrencyOptionsSchema'
            Artifact           = 'Projects\Plug\Agent\Config\generated\concurrency-options.schema.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Concurrency\Generate-ConcurrencyOptions.ps1'
            GeneratorArgs      = @{ Target = 'schema'; OutFile = '{TEMP}' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'concurrency-options-schema-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Concurrency\Generate-ConcurrencyOptions.ps1'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'UiDeclaration'
            Artifact           = 'Projects\Card\config\ui\ui-declaration.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1'
            GeneratorArgs      = @{ OutFile = '{TEMP}'; Target = 'declaration' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'ui-declaration-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1 -Target declaration -Apply'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'WorkspaceParts'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\workspace-parts.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1'
            GeneratorArgs      = @{ OutFile = '{TEMP}'; Target = 'parts' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'workspace-parts-v3'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1 -Target parts -Apply'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'DataSurfaces'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\data-surfaces.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1'
            GeneratorArgs      = @{ OutFile = '{TEMP}'; Target = 'dataSurfaces' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'data-surfaces-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1 -Target dataSurfaces -Apply'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'UiDeclarationCs'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Ui.Declaration\Ui\Views\Declaration\GeneratedUiDeclaration.g.cs'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-UiDeclarationCs.ps1'
            GeneratorArgs      = @{ OutFile = '{TEMP}' }
            Kind               = 'Text'
            IgnoreLinePatterns = @()
            SentinelPattern    = '此文件由 Generate-UiDeclarationCs.ps1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-UiDeclarationCs.ps1'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'UiAxis'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Contract\Workspace\ui-axis.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1'
            GeneratorArgs      = @{ OutFile = '{TEMP}'; Target = 'axis' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'ui-axis-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1 -Target axis -Apply'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'UiAxisCs'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Contract\Workspace\GeneratedUiAxis.g.cs'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-UiDeclarationCs.ps1'
            GeneratorArgs      = @{ OutFile = '{TEMP}'; Kind = 'axis' }
            Kind               = 'Text'
            IgnoreLinePatterns = @()
            SentinelPattern    = '此文件由 Generate-UiDeclarationCs.ps1 -Kind axis'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-UiDeclarationCs.ps1 -Kind axis'
            Origin             = 'Derived'
            DueWhen            = ''
        }

        @{
            Name               = 'FeatureDeclaration'
            Artifact           = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\feature.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1'
            GeneratorArgs      = @{ OutFile = '{TEMP}'; Target = 'feature' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'feature-v3'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-UiDeclaration.ps1 -Target feature -Apply'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'GatherViews'
            Artifact           = 'Projects\Plug\Agent\Config\gather\gather-views.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1'
            GeneratorArgs      = @{ Target = 'gatherviews'; OutFile = '{TEMP}' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'gather-spec-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1 -Apply'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'AgentTypeCatalog'
            Artifact           = 'Projects\Plug\Agent\Config\generated\agent-types.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1'
            GeneratorArgs      = @{ Target = 'types'; OutFile = '{TEMP}' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'agent-types-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1 -Apply -Target types'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'FieldVocabulary'
            Artifact           = 'Projects\Plug\Agent\Config\nodes\fields.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1'
            GeneratorArgs      = @{ Target = 'fields'; OutFile = '{TEMP}' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'field-vocabulary-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1 -Apply'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        @{
            Name               = 'SurfaceMap'
            Artifact           = 'Projects\Card\config\ui\surface-map.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1'
            GeneratorArgs      = @{ Target = 'surfacemap'; OutFile = '{TEMP}' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'surface-map-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1 -Apply -Target surfacemap'
            Origin             = 'Derived'
            DueWhen            = ''
        }
        # UiProgram / SurfaceProgram / dist 两份产物不在此登记：新鲜度唯一权威 =
        # Frame\PowerShellScript\Share\Ui\Invoke-UiConfigGeneration.ps1 -Check（生成器复算覆盖全部 5 份），
        # 见 gate UiConfigFreshness。此处再登记会形成第二套判据（同产物两个红/绿出口）。
        @{
            # 引用快照（身份/期望位置/内容摘要）：手改即失守（D2）；重跑采集器必须逐字等价（D3）。
            Name               = 'LogicalRefs'
            Artifact           = 'Projects\Plug\Agent\Config\generated\logical-refs.generated.json'
            Generator          = 'Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1'
            GeneratorArgs      = @{ ConfigRoot = 'Projects\Plug\Agent\Config'; OutFile = '{TEMP}'; Kind = 'refs' }
            Kind               = 'Json'
            IgnoreJsonFields   = @()
            SentinelPattern    = 'logical-refs-v1'
            FixCommand         = 'pwsh Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1 -ConfigRoot Projects\Plug\Agent\Config -OutFile Projects\Plug\Agent\Config\generated\logical-refs.generated.json -Kind refs'
            Origin             = 'Derived'
            DueWhen            = ''
        }

    )
}
