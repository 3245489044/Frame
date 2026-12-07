# 本文件由 Generate-GateSurface.ps1 从 spec.Runtime 生成，禁止手改。
# Declared/Carrier/Impl/Layer 是运行期实现对账元数据；调度实现路径见 _index.json。
@{
    BuildAcceptanceSchema = @{
        Carrier = 'acceptance.json schema/state/facts.convergence 结构完备（不判 converged 真假）'
        Declared = ''
        Impl = 'Projects/BuildFramework/Gates/Check-BuildAcceptanceSchema.ps1'
        Layer = 'gate'
    }
    BuildDecisionReuse = @{
        Carrier = 'Resolve-BuildPlanDecision 定义点/调用点计数 + plans\<planId>.json 写点'
        Declared = 'BuildDecisionReuse'
        Impl = 'Projects/BuildFramework/Gates/Check-BuildDecisionReuse.ps1'
        Layer = 'gate'
    }
    BuildFactKernel = @{
        Carrier = 'build-fact-v1 schema + 五接口 + 合成契约 + 授权重建审计 + 消费方内容哈希零 diff + 三类负对照'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildFactKernel.ps1'
        Layer = 'gate'
    }
    BuildFactSingle = @{
        Carrier = '旧哈希定义/Get-FileHash/git 元数据/旧闭包/NoCache 五项 ≤ 基线；-Final 校验唯一规范定义点'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildFactSingle.ps1'
        Layer = 'gate'
    }
    BuildImpactSingle = @{
        Carrier = 'Resolve-BuildImpact 定义点计数 + Unknown 消费点'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildImpactSingle.ps1'
        Layer = 'gate'
    }
    BuildLedgerIncremental = @{
        Carrier = 'receipts counts.shardsWritten ≤ shardsChanged + manifest 指针自洽'
        Declared = 'BuildLedgerIncremental'
        Impl = 'Projects/BuildFramework/Gates/Check-BuildLedgerIncremental.ps1'
        Layer = 'gate'
    }
    BuildPhaseCoverage = @{
        Carrier = 'gates.json totals 段字段（覆盖率/子账闭合/包含关系）+ 计时词汇表'
        Declared = 'PhaseTimingCoverage'
        Impl = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildPhaseCoverage.ps1'
        Layer = 'gate'
    }
    BuildReasonVocabulary = @{
        Carrier = 'BuildReason.psd1 Codes 唯一 + reason 文本字面量写点=0'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildReasonVocabulary.ps1'
        Layer = 'gate'
    }
    BuildReceiptSchema = @{
        Carrier = 'receipts schema/字段闭合（elapsed_ms/counts/degraded/三段分账）'
        Declared = 'BuildReceiptSchema'
        Impl = 'Projects/BuildFramework/Gates/Check-BuildReceiptSchema.ps1'
        Layer = 'gate'
    }
    BuildScopeClosed = @{
        Carrier = '-NoProjectReferences 传参点计数 + 闭合谓词赋值链'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Build/Check-BuildScopeClosed.ps1'
        Layer = 'gate'
    }
    CartSinglePredicate = @{
        Carrier = 'Cart/*.cs 源码静态计数：Toggle 定义=1 / BucketMode.Single 出现=1 / cart-limit-exceeded 字面量=1 / Digest 定义与属性各=1'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Declarations/Check-CartSinglePredicate.ps1'
        Layer = 'gate'
    }
    CommandOutcomeSingle = @{
        Carrier = 'RunJson 分发源码（BuildEnvelopeJson/OutputMode）+ connector.Project 调用点计数 + 脚本断言载体'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-CommandOutcomeSingle.ps1'
        Layer = 'gate'
    }
    ContainerScopeRead = @{
        Carrier = '清理/删除模块源码计数（清理入口≥1 · 无 AllRounds 的 placement 读≤基线）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-ContainerScopeRead.ps1'
        Layer = 'gate'
    }
    ContextConversionSingle = @{
        Carrier = 'IContextCodec 实现=2 + 注册表构造=1 + codec 注册=2 + 流水线构造=1 + 结果投影=1 + result-projection-empty 生产=1'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-ContextConversionSingle.ps1'
        Layer = 'gate'
    }
    ContextEconomy = @{
        Carrier = 'token 估算（文本长度/CJK 计数字符结构事实）'
        Declared = 'FormatReassert'
        Impl = 'Projects/Plug/Agent/src/Agent.Modules/Response/StateGovernance/Kernel/ContextEconomy.cs'
        Layer = 'runtime'
    }
    ContextPlanBuilderSingle = @{
        Carrier = 'ContextPlanBuilder 定义点=0 + Unwired=0 + new AgentOperationEntry( ≥1（正对照）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Presentation/Check-ContextPlanBuilderSingle.ps1'
        Layer = 'gate'
    }
    ContractGate = @{
        Carrier = 'contracts.json 五元组（Id/Semantics/Carrier/Tier/Effect）+ Evidence（声明面结构事实）'
        Declared = ''
        Impl = 'Frame/CsharpPrj/Modules/Foundations/ContractFramework/Gate/ContractGate.cs'
        Layer = 'runtime'
    }
    CriterionGate = @{
        Carrier = 'axis/granularity/recomputeCmd（判据声明结构事实）'
        Declared = 'MacroGate'
        Impl = 'Projects/Plug/Agent/src/Agent.Modules/Response/StateGovernance/CriterionGate.cs'
        Layer = 'runtime'
    }
    DataEffectSurface = @{
        Carrier = '源码结构计数（KeyEffect 定义=1 · CommitReceipt.Effects=1 · 消费文件≥基线 · bool 型删除实现≤基线）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-DataEffectSurface.ps1'
        Layer = 'gate'
    }
    DataSliceLayering = @{
        Carrier = '源码文本/类型声明计数（内核零数据库词 ∧ 同名类型=0 ∧ OnOpened=1 ∧ Update 订阅=1 ∧ 业务引用 slice_*=0）'
        Declared = 'DataSliceLayering'
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-DataSliceLayering.ps1'
        Layer = 'gate'
    }
    DataKernelTables = @{
        Carrier = '声明文件结构 + 源码常量（预算父链 / 原因 surface / MechanismIds 双向 / [Machine] 词元闭包 / 枚举双向 / [Config] default）'
        Declared = 'DataKernelTables'
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-DataKernelTables.ps1'
        Layer = 'gate'
    }
    NoHardcodedTable = @{
        Carrier = '源码静态计数（数据面 5 文件的 switch 命中数 ≤ 基线，棘轮只降不升）'
        Declared = 'NoHardcodedTable'
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-NoHardcodedTable.ps1'
        Layer = 'gate'
    }
    DeclarationRegistrationParity = @{
        Carrier = 'round.ushar 位置 id ↔ RoundDomainKeys PlacementId 常量双向差集'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-DeclarationRegistrationParity.ps1'
        Layer = 'gate'
    }
    FrameDisposition = @{
        Carrier = 'SurfaceFrameComposeAttempt 状态档 + SurfaceFrameAbortCause 封闭枚举 + NoteCardFailure 调用点 + surface.refresh.failed.card 双侧存在（源码静态）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-FrameDisposition.ps1'
        Layer = 'gate'
    }
    HtmlWritePayloadSingle = @{
        Carrier = 'UiWritePlan.Region/FullDocument + UiStreamItem 构造点计数（源码静态，棘轮只降不升）'
        Declared = 'HtmlWritePayloadSingle'
        Impl = 'Environment/CentralTest/Tools/Gate/Meta/Check-HtmlWritePayload.ps1'
        Layer = 'gate'
    }
    HtmlWriteReportSingle = @{
        Carrier = 'Report("HtmlWriteReport") 发射点=1 + EventBridge_writeback 发射点≤基线'
        Declared = 'HtmlWriteReportSingle'
        Impl = 'Environment/CentralTest/Tools/Gate/Meta/Check-HtmlWriteReportSingle.ps1'
        Layer = 'gate'
    }
    IdentityPropagation = @{
        Carrier = 'RunIdentity.ResolveRequired + round.identity-missing 一等码'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Process/Check-IdentityPropagation.ps1'
        Layer = 'gate'
    }
    LandingVerdictSingle = @{
        Carrier = 'UiLandingVerdictRule.From 定义点=1 + 编排层 UiWriteStatus 引用=0 + Task.Delay≤基线'
        Declared = 'LandingVerdictSingle'
        Impl = 'Environment/CentralTest/Tools/Gate/Meta/Check-LandingVerdictSingle.ps1'
        Layer = 'gate'
    }
    LogBudget = @{
        Carrier = '已捕获日志单文件的结构事实：总字节/单键字节/失败全文副本数/同 key+identity+version 的 Info 行数'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Meta/Check-LogBudget.ps1'
        Layer = 'gate'
    }
    LogChannelSingle = @{
        Carrier = '源码结构计数：白名单外 Console.Write / 独立设备日志开关 / 自有日志文件路径 / LogRunCapture 与 ConsoleCapture 实现点'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Meta/Check-LogChannelSingle.ps1'
        Layer = 'gate'
    }
    LogEmitNoKeyBranch = @{
        Carrier = '发射链源码分支语法：msgId== / switch(msgId) / case "x" 命中数'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Meta/Check-LogEmitNoKeyBranch.ps1'
        Layer = 'gate'
    }
    LoopGovernor = @{
        Carrier = 'noGain≥STAGNATION_LIMIT（计数结构事实）'
        Declared = 'StagnationGate'
        Impl = 'Projects/Plug/Agent/src/Agent.Modules/Response/StateGovernance/LoopGovernor.cs'
        Layer = 'runtime'
    }
    NoFullRepoScan = @{
        Carrier = '构建热路径递归扫描文本命中 ≤ FullScanBaseline；新增命中文件/计数上涨即红；-Final 要求 0'
        Declared = ''
        Impl = 'Frame/PowerShellScript/Operation/DSL/Process/Check-NoFullRepoScan.ps1'
        Layer = 'gate'
    }
    ObservabilityFrameIdentity = @{
        Carrier = 'RunIdentityState/RunIdentityKey 定义 + ObservabilityFrameKeys.DisplayKey(runId,...) 重载（源码静态）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Observability/Check-ObservabilityFrameIdentity.ps1'
        Layer = 'gate'
    }
    OperationAssemblySingle = @{
        Carrier = 'OperationWiring* 文件=0 + 接线槽/覆盖槽=0 + AgentServiceSlots.Resolve<OperationWiring*>=0 + AgentOperationSegment 段注册=1'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-OperationAssemblySingle.ps1'
        Layer = 'gate'
    }
    OperationProcessSingle = @{
        Carrier = 'IProcessor/ProcessorRegistry/ProcessorSpec 定义=0 + IOperationRecipeCatalog=1 + recipe 数=runtime 数'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-OperationProcessSingle.ps1'
        Layer = 'gate'
    }
    OperationSelectionSingle = @{
        Carrier = 'INodeSelectionPort/NodeSelectionQuery/NodeDomainSelectionPort 定义=0 + AgentGatherPoints(agent.operation)=1 + gather-views(operation-run)=1'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-OperationSelectionSingle.ps1'
        Layer = 'gate'
    }
    OperationWriteSingle = @{
        Carrier = 'UpsertAsync 调用点=1 + ApplyAsync≤1 + ApplyStage 定义=1'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Boundary/Check-OperationWriteSingle.ps1'
        Layer = 'gate'
    }
    PortEncodingSingle = @{
        Carrier = 'TypedJsonValueCodec.PortSchemaV2 + IPortTypeResolver + NodeOutputPortValue.Schema（源码静态）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Port/Check-PortEncodingSingle.ps1'
        Layer = 'gate'
    }
    ProvenanceScopeCoverage = @{
        Carrier = 'refs.json TargetPath 覆盖计数（mapped==total）+ 声明面 provenance 命中数=0 + 派生表域集==事实复算'
        Declared = 'ProvenanceScopeCoverage'
        Impl = 'Environment/CentralTest/Tools/Gate/Build/Check-ProvenanceScopeCoverage.ps1'
        Layer = 'gate'
    }
    ProvenanceScopeProjection = @{
        Carrier = '派生域表 ⇔ 事实复算（TargetPath + 引用边）：Producer 有 OutputRoot/Record / Upstream ⊆ Producer / 不自比'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Build/Check-ProvenanceScopeProjection.ps1'
        Layer = 'gate'
    }
    ReadCoordinateClosed = @{
        Carrier = 'NodeReadRequests 四工厂 + NodeDomainPort 显式键集守卫'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Node/Check-ReadCoordinateClosed.ps1'
        Layer = 'gate'
    }
    ReturnEnvelopeGate = @{
        Carrier = 'fenced json 信封 signal∈{DONE,RETRY,ERROR}（内容结构事实）'
        Declared = ''
        Impl = 'Projects/Plug/Agent/src/Agent.Modules/Response/StateGovernance/ReturnEnvelopeGate.cs'
        Layer = 'runtime'
    }
    RunTraceJoin = @{
        Carrier = 'IRunTraceReader/RunTrace.Complete + RunTraceReader 实现（executionId 维度）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Trace/Check-RunTraceJoin.ps1'
        Layer = 'gate'
    }
    ShadowFlipBy = @{
        Carrier = '基线 psd1 的 Mode/FlipBy 结构事实（Date 可解析且未过期）'
        Declared = 'ShadowFlipBy'
        Impl = 'Environment/CentralTest/Tools/Gate/Meta/Check-GateBaselines.ps1'
        Layer = 'gate'
    }
    SliceActionEvidence = @{
        Carrier = 'slice_change 删除行的 cause/effect/completion 可复算（判据单源=Share.DataSlice.SliceEffectQuery）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-SliceActionEvidence.ps1'
        Layer = 'gate'
    }
    SliceBusinessDrift = @{
        Carrier = 'slice_head 存在性 vs 业务行存在（slice_rowkey 定位）· 判据单源=Share.DataSlice.SliceReconcile'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-SliceBusinessDrift.ps1'
        Layer = 'gate'
    }
    SliceIntegrity = @{
        Carrier = 'slice_* 表结构事实（seq 连续/链连续/gap 覆盖/blob 齐备/提交区间/锚点摘要/源覆盖/引用终裁齐全）'
        Declared = 'SliceIntegrity'
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-SliceIntegrity.ps1'
        Layer = 'gate'
    }
    SqliteWriteEntrySingle = @{
        Carrier = 'UiStoreSessionSource.CreateChannelExecutor + StoreTableHost/SqliteTableReader 依赖 IDbCommandExecutor'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Data/Check-SqliteWriteEntrySingle.ps1'
        Layer = 'gate'
    }
    StepFailureSurface = @{
        Carrier = 'StepPortResult/StepRejection 定义 + 拒绝让位分支（record.Rejection/outcome.Rejection）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Contract/Check-StepFailureSurface.ps1'
        Layer = 'gate'
    }
    SurfaceFieldSingle = @{
        Carrier = 'ISurfaceFieldKernel 实现点 / 帧通道 Publish / _channel.TryGet / Ports.Projection 消费点（源码静态计数）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-SurfaceFieldSingle.ps1'
        Layer = 'gate'
    }
    SurfaceRenderHostSingle = @{
        Carrier = 'SurfaceRenderHost 解析路径/上下文出口/家族产物/零读者成员 的源码静态计数'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-SurfaceRenderHostSingle.ps1'
        Layer = 'gate'
    }
    SurfaceSceneSingle = @{
        Carrier = 'ISurfaceCompositor 实现点 + SurfaceSceneCompositorFactory 类型计数（目标均 0）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-SurfaceSceneSingle.ps1'
        Layer = 'gate'
    }
    UiDeclarationFields = @{
        Carrier = 'UiView 字段投影闭合 + 区域字段消费闭合（selector 读取点）'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Presentation/Check-UiDeclarationFields.ps1'
        Layer = 'gate'
    }
    UiFactOwnership = @{
        Carrier = 'UiKernelEntry 静态字段白名单 + readObservations 传参点计数 + 已删读面符号命中数 + 事实出口构造点'
        Declared = 'UiFactOwnership'
        Impl = 'Environment/CentralTest/Tools/Gate/Ui/Surface/Check-UiFactOwnership.ps1'
        Layer = 'gate'
    }
    WorkspaceDeclared = @{
        Carrier = '渲染器 route 名字面量=0 + 模板资产 route 字面量=0 + 面板字符串拼装=0 + 模板键在位'
        Declared = ''
        Impl = 'Environment/CentralTest/Tools/Gate/Agent/Presentation/Check-WorkspaceDeclared.ps1'
        Layer = 'gate'
    }
}
