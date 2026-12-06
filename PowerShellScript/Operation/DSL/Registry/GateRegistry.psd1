@{
    # 门禁注册表（P4）：key = 运行期门实现符号；值 = { Declared, Carrier, Impl, Layer }
    #   Declared = .clinerules/formula.md 声明门符号（空 = 无对应声明门，属公理/契约落地）
    #   Carrier  = 判据载体（结构事实，禁执行者叙述；权威: axioms SEP.JudgmentCarrierStructural）
    #   Impl     = 仓库相对路径（'/' 分隔）
    #   Layer    = runtime（运行期 C# 门）
    # 对账脚本: Check-GateRegistry.ps1；权威声明面: .clinerules/formula.md
    ShadowFlipBy = @{
        Declared = 'ShadowFlipBy'
        Carrier  = '基线 psd1 的 Mode/FlipBy 结构事实（Date 可解析且未过期）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Meta/Check-GateBaselines.ps1'
        Layer    = 'gate'
    }

    CriterionGate = @{
        Declared = 'MacroGate'
        Carrier  = 'axis/granularity/recomputeCmd（判据声明结构事实）'
        Impl     = 'Projects/Plug/Agent/src/Agent.Modules/Response/StateGovernance/CriterionGate.cs'
        Layer    = 'runtime'
    }

    ReturnEnvelopeGate = @{
        Declared = ''
        Carrier  = 'fenced json 信封 signal∈{DONE,RETRY,ERROR}（内容结构事实）'
        Impl     = 'Projects/Plug/Agent/src/Agent.Modules/Response/StateGovernance/ReturnEnvelopeGate.cs'
        Layer    = 'runtime'
    }

    ContextEconomy = @{
        Declared = 'FormatReassert'
        Carrier  = 'token 估算（文本长度/CJK 计数字符结构事实）'
        Impl     = 'Projects/Plug/Agent/src/Agent.Modules/Response/StateGovernance/Kernel/ContextEconomy.cs'
        Layer    = 'runtime'
    }

    LoopGovernor = @{
        Declared = 'StagnationGate'
        Carrier  = 'noGain≥STAGNATION_LIMIT（计数结构事实）'
        Impl     = 'Projects/Plug/Agent/src/Agent.Modules/Response/StateGovernance/LoopGovernor.cs'
        Layer    = 'runtime'
    }

    # 契约执行门（ContractFramework 契约框架的单一执行入口 + 单一抛出点；声明白名单 = contracts.json）
    ContractGate = @{
        Declared = ''
        Carrier  = 'contracts.json 五元组（Id/Semantics/Carrier/Tier/Effect）+ Evidence（声明面结构事实）'
        Impl     = 'Frame/CsharpPrj/Modules/Foundations/ContractFramework/Gate/ContractGate.cs'
        Layer    = 'runtime'
    }

    # 2026-12-06 构建链路索引化：F1 通用内核验收（K1–K6；消费方零改动）
    BuildFactKernel = @{
        Declared = ''
        Carrier  = 'build-fact-v1 schema + 五接口 + 合成契约 + 授权重建审计 + 消费方内容哈希零 diff + 三类负对照'
        Impl     = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildFactKernel.ps1'
        Layer    = 'gate'
    }

    NoFullRepoScan = @{
        Declared = ''
        Carrier  = '构建热路径递归扫描文本命中 ≤ FullScanBaseline；新增命中文件/计数上涨即红；-Final 要求 0'
        Impl     = 'Frame/PowerShellScript/Operation/DSL/Process/Check-NoFullRepoScan.ps1'
        Layer    = 'gate'
    }

    BuildFactSingle = @{
        Declared = ''
        Carrier  = '旧哈希定义/Get-FileHash/git 元数据/旧闭包/NoCache 五项 ≤ 基线；-Final 校验唯一规范定义点'
        Impl     = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildFactSingle.ps1'
        Layer    = 'gate'
    }

    # 构建判定收敛门（判据面 = 结构事实：符号定义点/传参点/账本 JSON）
    BuildImpactSingle = @{
        Declared = ''
        Carrier  = 'Resolve-BuildImpact 定义点计数 + Unknown 消费点'
        Impl     = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildImpactSingle.ps1'
        Layer    = 'gate'
    }

    BuildScopeClosed = @{
        Declared = ''
        Carrier  = '-NoProjectReferences 传参点计数 + 闭合谓词赋值链'
        Impl     = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildScopeClosed.ps1'
        Layer    = 'gate'
    }

    ProvenanceScopeCoverage = @{
        Declared = 'ProvenanceScopeCoverage'
        Carrier  = 'refs.json TargetPath 覆盖计数（mapped==total）+ 声明面 provenance 命中数=0 + 派生表域集==事实复算'
        Impl     = 'Environment/CentralTest/Tools/Gate/Build/Check-ProvenanceScopeCoverage.ps1'
        Layer    = 'gate'
    }

    ProvenanceScopeProjection = @{
        Declared = ''
        Carrier  = '派生域表 ⇔ 事实复算（TargetPath + 引用边）：Producer 有 OutputRoot/Record / Upstream ⊆ Producer / 不自比'
        Impl     = 'Environment/CentralTest/Tools/Gate/Build/Check-ProvenanceScopeProjection.ps1'
        Layer    = 'gate'
    }

    BuildAcceptanceSchema = @{
        Declared = ''
        Carrier  = 'acceptance.json schema/state/facts.convergence 结构完备（不判 converged 真假）'
        Impl     = 'Projects/BuildFramework/Gates/Check-BuildAcceptanceSchema.ps1'
        Layer    = 'gate'
    }

    BuildReasonVocabulary = @{
        Declared = ''
        Carrier  = 'BuildReason.psd1 Codes 唯一 + reason 文本字面量写点=0'
        Impl     = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildReasonVocabulary.ps1'
        Layer    = 'gate'
    }

    # 单批次重构（bf-rearch-01）：单次判定 / 分片账本 / receipts 观测字段
    BuildDecisionReuse = @{
        Declared = 'BuildDecisionReuse'
        Carrier  = 'Resolve-BuildPlanDecision 定义点/调用点计数 + plans\<planId>.json 写点'
        Impl     = 'Projects/BuildFramework/Gates/Check-BuildDecisionReuse.ps1'
        Layer    = 'gate'
    }

    BuildLedgerIncremental = @{
        Declared = 'BuildLedgerIncremental'
        Carrier  = 'receipts counts.shardsWritten ≤ shardsChanged + manifest 指针自洽'
        Impl     = 'Projects/BuildFramework/Gates/Check-BuildLedgerIncremental.ps1'
        Layer    = 'gate'
    }

    BuildPhaseCoverage = @{
        Declared = 'PhaseTimingCoverage'
        Carrier  = 'gates.json totals 段字段（覆盖率/子账闭合/包含关系）+ 计时词汇表'
        Impl     = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildPhaseCoverage.ps1'
        Layer    = 'gate'
    }

    BuildReceiptSchema = @{
        Declared = 'BuildReceiptSchema'
        Carrier  = 'receipts schema/字段闭合（elapsed_ms/counts/degraded/三段分账）'
        Impl     = 'Projects/BuildFramework/Gates/Check-BuildReceiptSchema.ps1'
        Layer    = 'gate'
    }

    ObservabilityFrameIdentity = @{
        Declared = ''
        Carrier  = 'RunIdentityState/RunIdentityKey 定义 + ObservabilityFrameKeys.DisplayKey(runId,...) 重载（源码静态）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Observability/Check-ObservabilityFrameIdentity.ps1'
        Layer    = 'gate'
    }

    CommandOutcomeSingle = @{
        Declared = ''
        Carrier  = 'RunJson 分发源码（BuildEnvelopeJson/OutputMode）+ connector.Project 调用点计数 + 脚本断言载体'
        Impl     = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-CommandOutcomeSingle.ps1'
        Layer    = 'gate'
    }

    FrameDisposition = @{
        Declared = ''
        Carrier  = 'SurfaceFrameComposeAttempt 状态档 + SurfaceFrameAbortCause 封闭枚举 + NoteCardFailure 调用点 + surface.refresh.failed.card 双侧存在（源码静态）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-FrameDisposition.ps1'
        Layer    = 'gate'
    }

    SurfaceFieldSingle = @{
        Declared = ''
        Carrier  = 'ISurfaceFieldKernel 实现点 / 帧通道 Publish / _channel.TryGet / Ports.Projection 消费点（源码静态计数）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-SurfaceFieldSingle.ps1'
        Layer    = 'gate'
    }

    SurfaceSceneSingle = @{
        Declared = ''
        Carrier  = 'ISurfaceCompositor 实现点 + SurfaceSceneCompositorFactory 类型计数（目标均 0）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-SurfaceSceneSingle.ps1'
        Layer    = 'gate'
    }

    SurfaceRenderHostSingle = @{
        Declared = ''
        Carrier  = 'SurfaceRenderHost 解析路径/上下文出口/家族产物/零读者成员 的源码静态计数'
        Impl     = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-SurfaceRenderHostSingle.ps1'
        Layer    = 'gate'
    }

    # ── 运行期观测（日志体积/重复发射；L0+L5）──────────────────────────────────
    LogBudget = @{
        Declared = ''
        Carrier  = '已捕获日志单文件的结构事实：总字节/单键字节/失败全文副本数/同 key+identity+version 的 Info 行数'
        Impl     = 'Environment/CentralTest/Tools/Gate/Meta/Check-LogBudget.ps1'
        Layer    = 'gate'
    }

    LogChannelSingle = @{
        Declared = ''
        Carrier  = '源码结构计数：白名单外 Console.Write / 独立设备日志开关 / 自有日志文件路径 / LogRunCapture 与 ConsoleCapture 实现点'
        Impl     = 'Environment/CentralTest/Tools/Gate/Meta/Check-LogChannelSingle.ps1'
        Layer    = 'gate'
    }

    LogEmitNoKeyBranch = @{
        Declared = ''
        Carrier  = '发射链源码分支语法：msgId== / switch(msgId) / case "x" 命中数'
        Impl     = 'Environment/CentralTest/Tools/Gate/Meta/Check-LogEmitNoKeyBranch.ps1'
        Layer    = 'gate'
    }

    # ── HTML 通道边界（C1/C4/C5；批 M0）────────────────────────────────────────
    HtmlWritePayloadSingle = @{
        Declared = 'HtmlWritePayloadSingle'
        Carrier  = 'UiWritePlan.Region/FullDocument + UiStreamItem 构造点计数（源码静态，棘轮只降不升）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Meta/Check-HtmlWritePayload.ps1'
        Layer    = 'gate'
    }

    LandingVerdictSingle = @{
        Declared = 'LandingVerdictSingle'
        Carrier  = 'UiLandingVerdictRule.From 定义点=1 + 编排层 UiWriteStatus 引用=0 + Task.Delay≤基线'
        Impl     = 'Environment/CentralTest/Tools/Gate/Meta/Check-LandingVerdictSingle.ps1'
        Layer    = 'gate'
    }

    HtmlWriteReportSingle = @{
        Declared = 'HtmlWriteReportSingle'
        Carrier  = 'Report("HtmlWriteReport") 发射点=1 + EventBridge_writeback 发射点≤基线'
        Impl     = 'Environment/CentralTest/Tools/Gate/Meta/Check-HtmlWriteReportSingle.ps1'
        Layer    = 'gate'
    }

    # ── Agent.Operation 框架化收敛（G0 起步 shadow；G1–G3 分批翻 enforce）──────────
    # 声明面暂不入 formula.md（Declared 空 = 契约落地，同 SurfaceFieldSingle/BuildImpactSingle 口径）。
    OperationSelectionSingle = @{
        Declared = ''
        Carrier  = 'INodeSelectionPort/NodeSelectionQuery/NodeDomainSelectionPort 定义=0 + AgentGatherPoints(agent.operation)=1 + gather-views(operation-run)=1'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-OperationSelectionSingle.ps1'
        Layer    = 'gate'
    }

    OperationProcessSingle = @{
        Declared = ''
        Carrier  = 'IProcessor/ProcessorRegistry/ProcessorSpec 定义=0 + IOperationRecipeCatalog=1 + recipe 数=runtime 数'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-OperationProcessSingle.ps1'
        Layer    = 'gate'
    }

    OperationAssemblySingle = @{
        Declared = ''
        Carrier  = 'OperationWiring* 文件=0 + 接线槽/覆盖槽=0 + AgentServiceSlots.Resolve<OperationWiring*>=0 + AgentOperationSegment 段注册=1'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-OperationAssemblySingle.ps1'
        Layer    = 'gate'
    }

    OperationWriteSingle = @{
        Declared = ''
        Carrier  = 'UpsertAsync 调用点=1 + ApplyAsync≤1 + ApplyStage 定义=1'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-OperationWriteSingle.ps1'
        Layer    = 'gate'
    }

    ContextConversionSingle = @{
        Declared = ''
        Carrier  = 'IContextCodec 实现=2 + 注册表构造=1 + codec 注册=2 + 流水线构造=1 + 结果投影=1 + result-projection-empty 生产=1'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-ContextConversionSingle.ps1'
        Layer    = 'gate'
    }

    # ── 上下文工作台：声明面消费闭合 / 词表单源 / 构建面收口 ─────────────────
    WorkspaceDeclared = @{
        Declared = ''
        Carrier  = '渲染器 route 名字面量=0 + 模板资产 route 字面量=0 + 面板字符串拼装=0 + 模板键在位'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Presentation/Check-WorkspaceDeclared.ps1'
        Layer    = 'gate'
    }

    UiDeclarationFields = @{
        Declared = ''
        Carrier  = 'UiView 字段投影闭合 + 区域字段消费闭合（selector 读取点）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Presentation/Check-UiDeclarationFields.ps1'
        Layer    = 'gate'
    }

    ContextPlanBuilderSingle = @{
        Declared = ''
        Carrier  = 'ContextPlanBuilder 定义点=0 + Unwired=0 + new AgentOperationEntry( ≥1（正对照）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Presentation/Check-ContextPlanBuilderSingle.ps1'
        Layer    = 'gate'
    }

    # 购物车纯框架（S12a）：toggle / 单选 / 上限 / 指纹 实现点唯一（K1 扫描面 + K6 负对照）
    CartSinglePredicate = @{
        Declared = ''
        Carrier  = 'Cart/*.cs 源码静态计数：Toggle 定义=1 / BucketMode.Single 出现=1 / cart-limit-exceeded 字面量=1 / Digest 定义与属性各=1'
        Impl     = 'Environment/CentralTest/Tools/Gate/Declarations/Check-CartSinglePredicate.ps1'
        Layer    = 'gate'
    }

    # 帧事实账观测所有权（I9/I10）：静态累加器=0 / 读后清零=0 / 观测消费者=1 / 零消费读面=0
    UiFactOwnership = @{
        Declared = 'UiFactOwnership'
        Carrier  = 'UiKernelEntry 静态字段白名单 + readObservations 传参点计数 + 已删读面符号命中数 + 事实出口构造点'
        Impl     = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-UiFactOwnership.ps1'
        Layer    = 'gate'
    }

    DataSliceLayering = @{
        Declared = 'DataSliceLayering'
        Carrier  = '源码文本/类型声明计数（内核零数据库词 ∧ 同名类型=0 ∧ OnOpened=1 ∧ Update 订阅=1 ∧ 业务引用 slice_*=0）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Data/Check-DataSliceLayering.ps1'
        Layer    = 'gate'
    }

    SliceIntegrity = @{
        Declared = 'SliceIntegrity'
        Carrier  = 'slice_* 表结构事实（seq 连续/链连续/gap 覆盖/blob 齐备/提交区间/锚点摘要/源覆盖/引用终裁齐全）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Data/Check-SliceIntegrity.ps1'
        Layer    = 'gate'
    }

    # ── 存储面重构（2026-12-07 B0；声明面暂不入 formula.md，Declared 空 = 契约落地）──
    DataEffectSurface = @{
        Declared = ''
        Carrier  = '源码结构计数（KeyEffect 定义=1 · CommitReceipt.Effects=1 · 消费文件≥基线 · bool 型删除实现≤基线）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Data/Check-DataEffectSurface.ps1'
        Layer    = 'gate'
    }

    SliceBusinessDrift = @{
        Declared = ''
        Carrier  = 'slice_head 存在性 vs 业务行存在（slice_rowkey 定位）· 判据单源=Share.DataSlice.SliceReconcile'
        Impl     = 'Environment/CentralTest/Tools/Gate/Data/Check-SliceBusinessDrift.ps1'
        Layer    = 'gate'
    }

    SliceActionEvidence = @{
        Declared = ''
        Carrier  = 'slice_change 删除行的 cause/effect/completion 可复算（判据单源=Share.DataSlice.SliceEffectQuery）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Data/Check-SliceActionEvidence.ps1'
        Layer    = 'gate'
    }

    ContainerScopeRead = @{
        Declared = ''
        Carrier  = '清理/删除模块源码计数（清理入口≥1 · 无 AllRounds 的 placement 读≤基线）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Data/Check-ContainerScopeRead.ps1'
        Layer    = 'gate'
    }

    DeclarationRegistrationParity = @{
        Declared = ''
        Carrier  = 'round.ushar 位置 id ↔ RoundDomainKeys PlacementId 常量双向差集'
        Impl     = 'Environment/CentralTest/Tools/Gate/Data/Check-DeclarationRegistrationParity.ps1'
        Layer    = 'gate'
    }

    # ── 端口/写入单源收敛（2026-12-04；声明面暂不入 formula.md，Declared 空 = 契约落地）──
    PortEncodingSingle = @{
        Declared = ''
        Carrier  = 'TypedJsonValueCodec.PortSchemaV2 + IPortTypeResolver + NodeOutputPortValue.Schema（源码静态）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Port/Check-PortEncodingSingle.ps1'
        Layer    = 'gate'
    }

    StepFailureSurface = @{
        Declared = ''
        Carrier  = 'StepPortResult/StepRejection 定义 + 拒绝让位分支（record.Rejection/outcome.Rejection）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Contract/Check-StepFailureSurface.ps1'
        Layer    = 'gate'
    }

    SqliteWriteEntrySingle = @{
        Declared = ''
        Carrier  = 'UiStoreSessionSource.CreateChannelExecutor + StoreTableHost/SqliteTableReader 依赖 IDbCommandExecutor'
        Impl     = 'Environment/CentralTest/Tools/Gate/Data/Check-SqliteWriteEntrySingle.ps1'
        Layer    = 'gate'
    }

    RunTraceJoin = @{
        Declared = ''
        Carrier  = 'IRunTraceReader/RunTrace.Complete + RunTraceReader 实现（executionId 维度）'
        Impl     = 'Environment/CentralTest/Tools/Gate/Agent/Trace/Check-RunTraceJoin.ps1'
        Layer    = 'gate'
    }

    ReadCoordinateClosed = @{
        Declared = ''
        Carrier  = 'NodeReadRequests 四工厂 + NodeDomainPort 显式键集守卫'
        Impl     = 'Environment/CentralTest/Tools/Gate/Node/Check-ReadCoordinateClosed.ps1'
        Layer    = 'gate'
    }

    IdentityPropagation = @{
        Declared = ''
        Carrier  = 'RunIdentity.ResolveRequired + round.identity-missing 一等码'
        Impl     = 'Environment/CentralTest/Tools/Gate/Process/Check-IdentityPropagation.ps1'
        Layer    = 'gate'
    }
}
