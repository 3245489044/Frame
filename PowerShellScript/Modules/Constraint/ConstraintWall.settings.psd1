@{
    Schema = 'constraint-wall-v1'

    # 字段形态契约（path-key-form-v1）：**字段的消费语义决定它能接受哪种形态**，
    # 由 PathKeys.Assert-PathKeyFieldForms 在门禁启动时校验；放错形态 ⇒ exit 2（不可判定），
    # 不允许「配了但永远匹配不到 ⇒ 静默 0 贡献」。
    #   Key         = 值必须是 ns:/mod:/dir:/any: 语义键，只有经 PathKeys 解析的字段可用
    #   Physical    = 值必须是无前缀物理相对路径（被消费方直接当路径/前缀使用）
    #   PhysicalDir = Physical 且目录必须存在（不存在 = 消费方静默 0 贡献）
    FieldForms = @{
        DeclarationDirs           = 'Key'
        ImplScopeDirs             = 'Key'
        CoreDirs                  = 'Key'
        PlatformDirs              = 'Key'
        KernelDirs                = 'PhysicalDir'
        ComposeWriteWhitelistDirs = 'PhysicalDir'
        SemanticReadAllowedDirs   = 'PhysicalDir'
        IndexOutputDirRel         = 'Physical'
        IndexBuildOutputDirRel    = 'Physical'
        ExcludePathSegments       = 'Physical'
        SingleSourceScanDirs      = 'PhysicalDir'
    }

    # D 声明面：契约（Abstractions）、配置模型（Models）与样本 I 装配中的声明模型。
    # 依据 ConstraintFramework-WallBridge.md §1.1（D / I / C 三类）与 §2.2 CW-01/02。
    # 语义键（path-key-v1）：dir:/mod: 由 PathKeys 解析成当前物理路径；目录移动不再逐条改本表。
    DeclarationDirs = @(
        'dir:FrameCsharpPrj/Plate/TConfig/Models'
        'dir:FrameCsharpPrj/Plate/TConfig/Abstractions'
        'mod:WorkFlowMethod/Core/NodeProcess/Models'
    )

    # D 不得引用的 I 命名空间（CW-01）。WorkFlowMethod 用于抓「声明模型反向别名实现接口」这类自引用。
    ImplNamespacePrefixes = @(
        'System.Windows.Forms'
        'Plate.MarkdownViewer'
        'Plate.HtmlViewer'
        'FrontEndDriven'
        'WorkFlowMethod'
        'ECS'
    )

    # CW-02 的**显式禁型子集**：平台/实现类型 + 弱类型 + 可变 BCL 集合。
    # 说明：完整「公开面闭合」（未知外部类型/嵌套泛型/别名）需 Roslyn 语义，本轮标 attest，不在本键内伪装。
    DeclarationDenyTokens = @(
        'System.Windows.Forms'
        'Plate.MarkdownViewer'
        'Plate.HtmlViewer'
        'FrontEndDriven'
        'WorkFlowMethod'
        'ECS'
        'Control'
        'EntityManager'
        'Delegate'
        'dynamic'
        'object'
    )

    # 可变配置模型（CW-03/05）。新增配置模型必须在此登记，否则门禁不覆盖（已在施工记录中标为限制）。
    MutableConfigTypes = @(
        'NodeConfig'
        'GetStrConfig'
        'FuncPipelineConfig'
        'AddNodeConfig'
        'BasicConfig'
        'NextNodeConfig'
        'UIConfiguration'
        'FormConfig'
        'NavigationConfig'
        'DataBindingConfig'
        'StyleConfig'
        'DataLoadConfig'
        'BootPhase'
        'LifecycleHooks'
        'InitCommandSpec'
        'ControlConfig'
        'EventConfig'
        'EventBinding'
        'ParamConfig'
        'ReconcileConfig'
        'ViewConfig'
    )

    # 实现侧扫描面（CW-03/05/07/08/09）。本轮限定文档样本两模块，扩面须同时改基线扫描面计数。
    ImplScopeDirs = @(
        'mod:FrontEndDriven'
        'mod:WorkFlowMethod'
    )

    # 核心目录（CW-03）。等价路径集按文档「或等价路径集」显式登记，不做模糊匹配。
    CoreDirs = @(
        'mod:WorkFlowMethod/Core/NodeProcess/Execution'
        'mod:WorkFlowMethod/Graph/GraphUsing'
        'mod:WorkFlowMethod/Data/Parameters'
        'mod:WorkFlowMethod/Core/Context'
        'mod:WorkFlowMethod/Core/Orchestration'
        'mod:FrontEndDriven/Contracts/Components'
        'mod:FrontEndDriven/Rendering/Layout'
        'mod:FrontEndDriven/Rendering/Systems'
        'mod:FrontEndDriven/Rendering/Style'
        'mod:FrontEndDriven/Hosting/Creation'
        'mod:FrontEndDriven/Interaction/Commands'
        'mod:FrontEndDriven/Hosting/LoadRender'
        'mod:FrontEndDriven/Hosting/Lifecycle'
        'mod:FrontEndDriven/Interaction/Events'
        'mod:FrontEndDriven/Rendering/Pipeline'
        # 目录重分类（git mv）后同一批代码的新落点：namespace 未变（FrontEndDriven.Pipeline /
        # WorkFlowMethod.GraphFramework.Services），若只改基线路径就会把 5 条存量债静默移出作用域。
        # 作用域表是唯一该改的地方 ⇒ 在此补登记（收紧，不是放宽）。
        'mod:FrontEndDriven/Hosting/Composition'
        'mod:WorkFlowMethod/Core/NodeProcess/Services'
        'mod:FrontEndDriven/Hosting/State'
    )

    # 不可替换内核（KernelDirs）。语义 = 「上层无法替换、只能依赖的框架域」。
    # **形态 = 物理相对路径**（FieldForms.KernelDirs = PhysicalDir）：值被 leveling.json 的
    # external 直接当目录前缀消费（ConstraintLeveling.Read-ConstraintLevelWallArray），不经 PathKeys。
    # 因此此处禁用 dir:/mod:/any:/ns: 语义键——写成键会让 external 解析出 0 条贡献且不报错。
    # 与 CoreDirs 的分工（两者**无**包含、推导、派生关系，各自独立取值）：
    #   · CoreDirs 回答「哪里不许碰配置」——它是 CW-03 的**配置污染作用域**，只在 CW-03 判据内生效
    #     （CW-05 走 ImplScopeDirs；消费者清单见设计文档 §6.1.5）；
    #   · KernelDirs 回答「哪些目录一旦被上层反向依赖，就是判据错」——供分级（leveling.json 的 external）定级用。
    # 值由墙侧维护（本表是唯一作者）；分级侧只读本键，**不得**在 Projects/Plug/Agent 侧复制这份清单。
    # 准入判据（每条都必须能回答「Agent 无法替换它」，且以 Agent core 的实际 using 面为证据）：
    #   (a) 该域提供 Agent 运行必需、且 Agent 侧**没有第二实现**的机制；
    #   (b) 把它拿掉，Agent 只能重写框架，而不是换一个实现。
    # 待审（**未登记**，单列于此，不得先塞入以求清单变绿）：
    #   · Frame/CsharpPrj/Plate/HttpMethod：Agent core 有 5 处 using（Transport/Guard/OpenAI/Host）。
    #     疑点：Agent 用的是「HTTP/OpenAI 的协议形态」，还是「只能用它」？若是前者，Agent 换一个
    #     传输实现即可，不满足 (b)，不属不可替换内核。裁定前不登记。
    #   · Frame/CsharpPrj/Plate/JsonMethod：Agent core 有 5 处 using（Serialization/Validation/Utilities）。
    #     疑点：序列化是「口径唯一」还是「实现唯一」？口径唯一可用既有 Check-JsonSingleSource 约束，
    #     不等于 Agent 无法替换实现；两者不可混为一谈。裁定前不登记。
    #   · 命名空间根 Common：散落在 BasicMethod/Common、BasicMethod/Logging、Share/Composition/... 多处，
    #     无法用单一目录前缀表达；同名根跨类型，词法层易假阳。需先做命名空间→目录的收敛再裁。
    #   · 命名空间根 UniversalWorkflowFramework：同时声明在 Share/Frameworks/UniversalReference 与
    #     Plate/DataManage/StorageFramework；后者不被 Share 覆盖，整根登记会漏判，故先不登记。
    #   · Frame/CsharpPrj/Plate 的其余子域（含 MarkdownViewer/HtmlViewer 平台面）：整目录登记会把平台隔离区
    #     升成「内核」，与 CW-07 的 PlatformDirs 语义冲突。
    #   · Frame/CsharpPrj/Protocol、Frame/CsharpPrj/Structuring：Agent core 当前 0 条 using，不预登记。
    KernelDirs = @(
        # 运行期原语内核：TaskStatusPool/Loops、Signal、Conversation、StateManagement、UniversalReference。
        # 依据：Agent 只在实现与消费轮/信号/会话事实，框架是唯一实现——换掉它 Agent 就是在重写框架。
        'Frame/CsharpPrj/Share'
        # 节点/工作流执行与持久化内核：NodeProcess、HierarchyMethod、DataStoreDriven。
        # 依据：Agent 的轮执行骨架直接架在其上（registry 的 runLayerDirs 即指向此域的 Engine 段），Agent 侧无第二套执行器。
        'Frame/CsharpPrj/Operation'
        # 组合/键空间/声明/节点数据内核：Registry、KeySpace、Node、Gather、Concurrency。
        # 依据：键口径与声明口径的定义处；Agent 的声明与键只能照此定义，不能自造。
        'Frame/CsharpPrj/Modules'
        # Map（算子/声明式）基础层：Declarative.Spec、Functor。
        # 依据：被上述内核共同依赖；Agent 的声明模型派生自它，替换 = 换掉整个声明底座。
        'Frame/CsharpPrj/BasicMethod'
        # 裁决口径与观测出口：DecisionRules、Observability。
        # 依据：Agent 的裁决输入与观测出口都在此，Agent 侧只准接入，不准另立一套。
        'Frame/CsharpPrj/Strategy'
        # 配置模型与快照：ConfigSnapshot<T> 等唯一类型来源。
        # 依据：Agent 配置面类型由此派生（CW-13 亦以 ConfigSnapshot<T> 为唯一持有形态）。
        'Frame/CsharpPrj/Plate/TConfig'
        # 声明式 DSL 解析/模型。
        # 依据：Agent 的 .ushar 声明经其解析，Agent 侧无第二个解析器。
        'Frame/CsharpPrj/Plate/DslMethod'
        # Usharp 语义/发射/矩阵。
        # 依据：Agent 声明编译面的唯一实现（DslMethod 的下一层语义），Agent 不重写编译器。
        'Frame/Usharp/src'
        # LLM 路由/成本/计量。
        # 依据：Agent 的模型路由与成本计量只能走这里；另立一套即与计费/配额口径分叉。
        'Frame/CallCenter'
        # 数据面端口/协议/标准。
        # 依据：运行层接数据的唯一通道（Check-AgentLayerBoundary 的 INV-L1 即此约束），Agent 不得直连数据实现。
        'Frame/DataCenter'
    )

    # 平台目录白名单（CW-07）。命中令牌但位于这些目录内 = 合法隔离边界。
    PlatformDirs = @(
        'mod:FrontEndDriven/Hosting/WinForms'
        'mod:FrontEndDriven/Hosting/WinForms/Paint'
        'mod:FrontEndDriven/Hosting/Html'
        'mod:MarkdownViewer'
        'mod:HtmlViewer'
    )

    PlatformTokens = @(
        'System.Windows.Forms'
        'Plate.MarkdownViewer'
        'Plate.HtmlViewer'
        'Control'
    )

    # CW-08 仅收明确、可静态定位的环境/全局查找调用点。
    # `.Shared` / `.Instance` 泛化面因同名成员跨类型冲突，本轮不实现（attest，见施工记录）。
    AmbientPatterns = @(
        'AppServiceProvider\.Resolve'
        'NodePortContractRegistry\.Configure'
        'NodePortContractRegistry\.Shared'
    )

    # CW-04：可静态确认的「配置写」接收段子集。
    # 只收配置容器/配置类型专属的接收段（basicConfig / funcPipelineConfig 等），
    # 不收泛化的 `config` / `node`（同名跨类型会假阳）。未覆盖的写点（binding.Set、Merge）继续 attest。
    ConfigWriteReceiverSegments = @(
        'basicConfig'
        'getStrConfig'
        'funcPipelineConfig'
        'addNodeConfig'
        'nextNodeConfig'
        'controlConfig'
        'viewConfig'
        'uiConfig'
        'formConfig'
        'eventConfig'
    )

    # CW-04 的组合根（C）白名单：这些目录内的配置写属合法组合/装载。本轮为空 = 存量写点全部计入棘轮。
    ComposeWriteWhitelistDirs = @()

    # CW-12 的 Adapter 白名单：语义字段读取只允许出现在这些目录。本轮为空 = 存量语义读取全部计入棘轮。
    SemanticReadAllowedDirs = @()

    # 语义字段索引（FieldUsageIndex）：产物不入库（CentralTest BuildOutput），由 CF-W-14 做新鲜度/非空自证。
    # 版本号进入产物；门禁侧只认本值，版本不符即视为过期（fail-closed）。
    IndexGeneratorVersion = '1'
    IndexOutputDirRel = 'Environment/CentralTest/BuildOutput'
    IndexBuildOutputDirRel = 'Frame/CsharpPrj/BuildOutput'
    # 源码所属装配：既不作 metadata 引用（否则同名类型歧义），也要求其**不得**出现在 BuildOutput 引用集内（生成器 fail-closed）。
    IndexExcludedAssemblies = @(
        'Modules.TConfig'
        'WorkFlowMethod'
        'FrontEndDriven'
    )
    # 仅从引用集剔除、但允许存在的装配（工具自身产物）。
    IndexIgnoredAssemblies = @(
        'FieldUsageIndex'
    )
    # 合法方法回写 API（显式登记，不做推断）。空 = CW-04 方法回写仍 attest；后续只增不减地登记。
    IndexMutatorApis = @()
    # 允许的持有容器：配置经快照传输不计裸持有。
    IndexExemptTypes = @(
        'ConfigSnapshot'
    )
    IndexAutoGenerate = $true

    # 排除目录：生成物/历史退役/测试夹具不参与实现侧扫描。
    ExcludePathSegments = @(
        '/obj/'
        '/bin/'
        '/_deprecated/'
        '/.vs/'
    )

    # ===== 单源类型 → 允许目录（surface-single-source-v1 的**墙侧**声明）=====
    # 消费方 = Operation\DSL\Ui\Check-SurfaceSinglePlacement.ps1（同一份数据同时供 Check-SurfaceSingleSource.ps1
    # 做「spec ↔ 墙表不得分叉」的交叉校验）。规则本身在这里是数据，不是注释；改这里 = 改判据。
    #
    # 形态：
    #   Dirs      = 允许出现该类型声明的目录（物理相对路径，'/' 分隔；前缀匹配）
    #   AliasDirs = 仅允许**转发别名**存在的目录：命中者必须引用 Materials.<Type>. 且不得自持 enum/判定逻辑。
    #              这是 P6 删除兼容别名前的有期限宽限（见 AliasDueWhen），不是第二真源。
    # 未登记的类型不参与本判据（登记面只增不减地补，禁「扫到谁算谁」）。
    SingleSourceScanDirs = @(
        'Frame/CsharpPrj'
    )

    SingleSourceTypes = @{
        # 通道判定的唯一决策点（族策略 → Property/OwnerDraw/Unsupported）。
        'SurfaceChannelPolicy' = @{
            Dirs = @('Frame/CsharpPrj/Share/Frameworks/Conversation/Rendering/Surface/Model')
        }
        # 容器键/别名规则的唯一实现。
        'SurfaceMaterialIndex' = @{
            Dirs = @('Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Materials')
        }
        # 族槽解析规则的唯一实现。
        'SurfaceFamilyMaterialIndex' = @{
            Dirs = @('Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Materials')
        }
        # 缺口词表的唯一实现；Compat 侧只允许转发别名（P6 删除）。
        'SurfaceMaterialGap' = @{
            Dirs      = @('Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Materials')
            AliasDirs = @('Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Compat')
            AliasDueWhen = 'P6 兼容收尾：删除 Share.SurfacePaint.Compat.SurfaceMaterialGap 转发别名'
        }
        # 面几何/阴影带公式的唯一实现。
        'SurfaceFaceGeometry' = @{
            Dirs = @('Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Geometry')
        }
        # 绘制报告的唯一载体。
        'SurfacePaintReport' = @{
            Dirs = @('Frame/CsharpPrj/Share/Frameworks/SurfacePaint')
        }
    }

    # 调用点白名单（surface-publish-single-entry-v1 的墙侧登记；消费方 = Check-SurfaceMaterialPublish.ps1）。
    # 判据：Set* 已降为非公共 ⇒ **生产代码 0 处外部调用**；每个装配根恰 1 次 Publish。
    SurfaceMaterialCallSite = @{
        # 目录写入口的定义文件（唯一允许出现私有 Set* 定义的位置）。
        DefinitionFile = 'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Materials/SurfaceMaterialCatalog.cs'
        # 兼容门面：只允许转发，不允许留下任何 Set* 外部调用。
        CompatFile     = 'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Compat/SkinMaterialCatalog.cs'
        # 生产扫描面（测试代码不在内：测试走公共 API，由编译期判定）。
        ScanDirs       = @('Frame/CsharpPrj', 'Projects')
        # 已降为非公共的逐面写入口（外部出现即违规）。
        WriteMembers   = @(
            'Set'
            'SetProperty'
            'SetFamilyProperty'
            'SetFamilyDraw'
            'SetGlobal'
            'SetGlobalProperty'
            'SetPageBackground'
        )
        # 装配根：每根恰 1 次 Publish（多份载荷须合成一份快照）。
        AssemblyRoots  = @(
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Appearance/SkinAppearanceInstaller.cs'
            'Projects/Plug/Agent/src/Agent.Ui/Ui/Views/Rendering/SurfaceRenderHost.cs'
        )
        # SkinDecorator.Enabled 的写入点白名单（取值由 HasPublishedSurfaces / 硬 false 决定）。
        EnabledWriteFiles = @(
            'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Appearance/SkinAppearanceInstaller.cs'
            'Projects/Plug/Agent/src/Agent.Ui/Ui/Views/Rendering/SurfaceRenderHost.cs'
        )
    }
}
