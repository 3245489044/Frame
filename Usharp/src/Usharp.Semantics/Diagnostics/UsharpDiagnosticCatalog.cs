using System;
using System.Collections.Generic;
using System.Linq;

namespace Usharp.Semantics;

/// <summary>一条诊断码的登记事实（码值 / 归属单元 / 严重度 / 语义 / 参数说明）。</summary>
public sealed record UsharpCodeSpec(
    string Code,
    string OwnerUnit,
    UsharpSeverity Severity,
    string Message,
    string Parameters);

/// <summary>
/// 诊断码唯一真源（替代 <c>UsharpCodes</c> / <c>UsharpKeyCodes</c> / 各 Agent 包 <c>Code*</c> 三张码表）。
/// <para>
/// 段位：<c>US0xxx</c> 通用声明面 · <c>US1xxx</c> 闸A · <c>US2xxx/US3xxx/US4xxx</c> 跨库引用/边/图 ·
/// <c>US5xxx</c> 发射面 · <c>US6xxx</c> <c>[Obs]</c> · <c>US7xxx</c> 语言单元闸A（70 Domain / 71 Gather /
/// 72 Table·Record / 73 LLMDecl / 74 KeySpace / 75 Command / 76 Agent 适配 / 78 端口执行体） · <c>US9xxx</c> 能力未装配。
/// </para>
/// <para>码值属对外契约：新增/改号须同步 README §5 与 CentralTest 断言；唯一性由 <see cref="AssertUnique"/> 与单测双保险。</para>
/// </summary>
public static class UsharpDiagnosticCatalog
{
    // ── US0xxx 通用声明面 ────────────────────────────────────────────────
    public const string SpaceDup = "US0001";
    public const string AxisDup = "US0002";
    public const string DeclEmpty = "US0003";
    public const string MatrixRowInvalid = "US0004";
    public const string AxisKindUnknown = "US0005";
    public const string SpaceKindUnknown = "US0006";
    public const string AxisLineUnparsed = "US0007";
    public const string CommandChannelMalformed = "US0008";
    public const string CommandSpaceUndeclared = "US0009";
    public const string RuleEnabledInvalid = "US0010";
    public const string ObsEnumSegmentInvalid = "US0011";
    public const string DocumentBodyLineUnparsed = "US0012";

    /// <summary>声明行前缀未在任何已装载领域包注册（未装载 ⇒ 不识别；禁静默丢声明）。</summary>
    public const string UnregisteredPrefix = "US0013";

    // ── US00xx 声明身份/装载面 ──────────────────────────────────────────
    /// <summary>同名 <c>[Matrix]</c> 重复声明（产物只取 winner，重复必须可见化）。</summary>
    public const string MatrixIdDuplicate = "US0014";

    /// <summary>同名 <c>[Flow]</c> 重复声明。</summary>
    public const string FlowIdDuplicate = "US0015";

    /// <summary>多个 <c>[KeySpace]</c> 声明（产物为单键空间模型；多声明须显式拒绝，不得静默只取首个）。</summary>
    public const string KeySpaceDuplicate = "US0016";

    /// <summary>声明装载/回填/投影执行异常（失败原因必须可见，不静默吞）。</summary>
    public const string DeclarationLoadFailure = "US0017";

    /// <summary>控制流子流嵌套超过 <c>MaxCallDepth</c>：截断可见化（保留前 N 层，不再静默返回空表）。</summary>
    public const string CallDepthTruncated = "US0018";

    /// <summary>控制流绑定段不可解析（<c>in=</c>/<c>out=</c>/<c>routes=</c> 中的无 <c>=</c> 段 / 空键 / 空值）。</summary>
    public const string ControlFlowSegmentUnparsed = "US0019";

    // ── US79xx 键身份语义层（[Entity]/[KeyLexicon]/[AnswerShape]/[WindowShape]/[KeyPolicy]/[KeyBridge]）──
    /// <summary>[Entity] 语义轴字段缺失/非法。</summary>
    public const string IdentityEntityInvalid = "US7901";

    /// <summary>语义实体在 family 表中的权威面不唯一（S1/J3）。</summary>
    public const string IdentityAuthorityNotSingle = "US7902";

    /// <summary>词表重叠（A4：ProcessKind/ContentKind/AnswerPart 互斥）。</summary>
    public const string IdentityLexiconOverlap = "US7903";

    /// <summary>形状契约缺必填项或 default 未声明（未命中处置不完整）。</summary>
    public const string IdentityShapeInvalid = "US7904";

    /// <summary>[KeyPolicy] 写侧策略字段缺失（唯一写者/基数/不可判处置）。</summary>
    public const string IdentityPolicyInvalid = "US7905";

    /// <summary>[KeyBridge] 跨域映射字段缺失或可逆性未声明。</summary>
    public const string IdentityBridgeInvalid = "US7906";

    /// <summary>语义实体尚无权威族（信息级：语义层已声明，语法族待接）。</summary>
    public const string IdentityAuthorityPending = "US7907";

    /// <summary>身份声明行含无法解析的字段段（坏段不得静默丢弃，R-9）。</summary>
    public const string IdentityLineUnparsed = "US7908";

    // ── US85xx 帧解释声明面（[Config] Interpretation.*；adapter 提议 + T/S/M 分类）──
    /// <summary>已声明 kind 缺 adapter 提议行（解释面不完整 ⇒ 该 kind 无法被解释）。</summary>
    public const string InterpretationAdapterMissing = "US8501";

    /// <summary>adapter 行缺必填列或含未声明列（列名封闭集）。</summary>
    public const string InterpretationAdapterFieldInvalid = "US8502";

    /// <summary>M/T/S 轴 token 未在 [KeyLexicon] 声明（禁自由文本轴值）。</summary>
    public const string InterpretationAxisTokenUnknown = "US8503";

    /// <summary>非法组合声明形态不可解析（须形如 <c>T.x+M.y</c> / <c>S.x+Refs.empty</c>）。</summary>
    public const string InterpretationIllegalShapeInvalid = "US8504";

    /// <summary>同一 agent + kind 的 adapter 重复声明（一条 kind 恰一行）。</summary>
    public const string InterpretationAdapterDuplicate = "US8505";

    /// <summary>产物不可产出（无 schema 段 / 无 roundShape / 无 selectors）。</summary>
    public const string InterpretationNotProducible = "US8506";

    // ── US1xxx 闸A ──────────────────────────────────────────────────────
    public const string SpaceUnknown = "US1001";
    public const string CoordUndeclared = "US1002";
    public const string MatrixRowOutUndeclared = "US1003";
    public const string MatrixRowInputUndeclared = "US1004";
    public const string FlowStepUndeclared = "US1005";
    public const string SubFlowUnknown = "US1006";
    public const string RefShapeInvalid = "US1007";
    public const string SpaceHierarchyInvalid = "US1008";
    public const string SubSpaceAxisUndeclared = "US1009";
    public const string MatrixRowWriteOutOfSubSpace = "US1010";
    public const string ProcessorBindingNotSingle = "US1011";
    public const string SelfRecursiveBudgetMissing = "US1012";
    public const string RefScopeUndeclared = "US1014";
    public const string ConnectEndpointUnknown = "US1015";
    public const string ConnectEdgeTypeEmpty = "US1016";
    public const string CrossBlockWriteDependencyMissing = "US1017";
    public const string PlanFieldInvalid = "US1018";
    public const string BindingKeyDuplicate = "US1019";

    // ── US102x 静态契约面（事实/闭包/形状；见 Static/StaticContractRules）────
    /// <summary><c>[Node]</c> 入参未在键端口词表（<c>[KeySpace] port</c>）声明（收集式 <c>nodes.*</c> 除外）。</summary>
    public const string PortVocabularyUndeclared = "US1020";

    /// <summary><c>[Node]</c> 端口声明自相矛盾（<c>nullable/conditional</c> 越过 <c>outports</c>，<c>required</c> 越过 <c>inports</c>）。</summary>
    public const string NodePortDeclConflict = "US1021";

    /// <summary><c>[Node]</c> 名在同一文件（= 同一 <c>[Flow]</c>）内重复声明（读取器静默首胜 ⇒ 步骤→执行体错配）。</summary>
    public const string NodeNameDuplicate = "US1022";

    /// <summary>声明了出参但实现体从不产出（<c>outports \ (nullable∪conditional) ⊄ impl</c> ⇒ 运行期 <c>exec.port-missing</c>）。</summary>
    public const string NodeOutportUnrealized = "US1023";

    /// <summary>实现面事实文件（<c>functions.facts.json</c>）存在但不可解析（版本不符/缺键/非法 JSON）。</summary>
    public const string ImplFactsUnreadable = "US1024";

    /// <summary>
    /// 实现**自述**产出的端口未被每个实现分支兑现（描述符第三参 <c>producedPorts</c> 的承诺 vs 实际 return 键集）。
    /// <para>US1023 是「声明口 vs 实现」，本码是「实现代码自述 vs 实现代码实际」—— 同一矛盾在实现层先一步暴露，
    /// 不依赖 <c>.ushar</c> 是否写了 outports。</para>
    /// </summary>
    public const string FunctionPortUnrealized = "US1025";

    /// <summary>
    /// 实现面覆盖缺口：抽取器看见描述符却没产出分支事实（该函数全部交叉判据被跳过）。
    /// <para>严重度 = Warning：这是「判据瞎了」，不是「代码错了」，但必须显式可见 ——
    /// 静默跳过会让「没抽到」与「抽到且合规」不可区分。</para>
    /// </summary>
    public const string ImplCoverageGap = "US1026";

    /// <summary>实现面事实与源码不一致（源文件哈希不符 / 有源文件未入事实）⇒ 判据读的是旧结论。</summary>
    public const string ImplFactsStale = "US1027";

    /// <summary>豁免条目非法（缺码/缺理由、日期非法）或已过期（过期豁免不得继续抑制诊断）。</summary>
    public const string WaiverInvalid = "US1028";

    /// <summary>豁免条目未命中任何诊断（欠账可能已修好，宜移除；留着会变成永久盲区）。</summary>
    public const string WaiverUnmatched = "US1029";

    // ── US1xxx 判据读法面 ───────────────────────────────────────────────
    public const string TermZoneInvalid = "US1101";
    public const string DecisionTermUndeclared = "US1102";
    public const string DecisionPriorityConflict = "US1103";
    public const string DecisionAbsorbUndeclared = "US1104";
    public const string DecisionShapeInvalid = "US1105";
    public const string DecisionCrossUndeclared = "US1106";

    // ── US12xx 状态机声明面（[Machine]）──────────────────────────────────
    /// <summary>[Machine] over= 缺失/未声明/非 kind=terms 空间。</summary>
    public const string MachineSpaceUnknown = "US1201";

    /// <summary>[Machine] initial/terminal/from/to/event 不在所属词元空间声明内。</summary>
    public const string MachineTermUndeclared = "US1202";

    /// <summary>同一 [Machine] 内 (from,event) 重复声明（迁移须唯一裁决）。</summary>
    public const string MachineTransitionDuplicate = "US1203";

    /// <summary>终态仍有出边（终态封闭被破坏）。</summary>
    public const string MachineTerminalOutgoing = "US1204";

    /// <summary>[Machine] 头/迁移行形态非法（缺必填字段、未知字段、version/id 非法、行不可解析）。</summary>
    public const string MachineShapeInvalid = "US1205";

    /// <summary>[Machine] step= 引用的步骤未在声明闭包内注册（[Node] 名或 [Flow] 步骤键）。</summary>
    public const string MachineStepUndeclared = "US1206";

    /// <summary>[Machine] 定义中出现实例字段（current/taskKey/completedSteps…）⇒ 定义被污染。</summary>
    public const string MachineInstanceFieldForbidden = "US1207";

    /// <summary>[Machine] 存在从 initial 不可达的状态（状态图不连通）。</summary>
    public const string MachineUnreachableState = "US1208";

    /// <summary>同名 [Machine] 重复声明（类型级定义须唯一）。</summary>
    public const string MachineIdDuplicate = "US1209";

    // ── [Fragment] 基础片段声明面（US1301–US1304）──────────────────────────

    /// <summary>[Fragment] 声明形态非法（缺 id / 未知字段 / 续行不可解析 / 含实例字段）。</summary>
    public const string FragmentShapeInvalid = "US1301";

    /// <summary>[Fragment] kind 缺失或不在闭集（node|task|history|turn）。</summary>
    public const string FragmentKindUnknown = "US1302";

    /// <summary>[Fragment] 端口缺失/为空/重复（in/out 是组合契约，不可空承诺）。</summary>
    public const string FragmentPortInvalid = "US1303";

    /// <summary>[Fragment] 绑定不可解析（machine 未声明 / effect 不在闭集）。</summary>
    public const string FragmentBindingUnknown = "US1304";

    /// <summary>[Fragment] component= 不在闭集（M|T|C；归因须由声明面给出）。</summary>
    public const string FragmentComponentUnknown = "US1305";

    /// <summary>[Fragment] expected= 非非负整数（期望增益须可比较；缺省 = 无承诺）。</summary>
    public const string FragmentExpectedInvalid = "US1306";

    /// <summary>[Flow] 组合图（subflow 边 ∪ connects 上游边）存在环（组合不可执行）。</summary>
    public const string FlowGraphCycle = "US1307";

    // ── 事实内核声明面（UFK：FactEntity/Carrier/Criterion/Scenario，US1401–US1411）──
    public const string FactEntityDuplicate = "US1401";
    public const string FactEntityShapeInvalid = "US1402";
    public const string CarrierDuplicate = "US1403";
    public const string CarrierEntityUnknown = "US1404";
    public const string CarrierShapeInvalid = "US1405";
    public const string CriterionDuplicate = "US1406";
    public const string CriterionShapeInvalid = "US1407";
    public const string ScenarioDuplicate = "US1408";
    public const string ScenarioShapeInvalid = "US1409";
    public const string ScenarioCriterionUnknown = "US1410";
    public const string CarrierRequiredMissing = "US1411";
    public const string CarrierProducerMissing = "US1412";

    /// <summary>[Flow] 同一弱连通组件内入口流（无入边）不唯一（组合入口须恰一）。</summary>
    public const string FlowGraphEntryNotSingle = "US1308";

    // ── US2xxx / US3xxx / US4xxx ────────────────────────────────────────
    public const string CrDangling = "US2001";
    public const string DeprecatedReferenced = "US2002";
    public const string EdgePeerUnknown = "US3001";
    public const string CircularReference = "US4001";
    public const string EdgeTypeUnmapped = "US4002";
    public const string EdgeTypeUnknown = "US4003";
    public const string FlowIntegrityViolation = "US4004";

    // ── US5xxx 发射面 ───────────────────────────────────────────────────
    public const string FlowNotDeclared = "US5001";
    public const string FlowStepUnmapped = "US5002";
    public const string SuccessCriterionUnknown = "US5003";
    public const string HierarchySchemaNotProducible = "US5004";
    public const string ChainTailAlreadyLinked = "US5005";
    public const string LocPlacementNotProducible = "US5006";
    public const string RefEdgeNotProducible = "US5007";
    public const string DomainSpecNotProducible = "US5008";
    public const string GatherSpecNotProducible = "US5009";

    /// <summary>本编译无 <c>[Space] contains=</c> 声明：无层次面可产出（预期态，不判红）。</summary>
    public const string HierarchySchemaAbsent = "US5010";
    /// <summary>类型目录不可产出：缺三件套（carrier/writer/validator/values/owner）或类型重复。</summary>
    public const string AgentTypeNotProducible = "US5011";


    // ── US6xxx 观测声明面 ───────────────────────────────────────────────
    public const string ObsEntityScopeUndefined = "US6001";
    public const string ObsEmitUndeclared = "US6002";
    public const string ObsDeclDuplicate = "US6003";
    public const string ObsEnumFieldNotRequired = "US6004";
    public const string ObsEventUnconsumed = "US6005";
    public const string ObsFileDuplicate = "US6006";
    public const string ObsKindUnknown = "US6007";

    // ── US70xx / US71xx / US72xx / US73xx ───────────────────────────────
    public const string DomainIdentityInvalid = "US7001";
    public const string DomainPlacementIdDuplicate = "US7002";
    public const string DomainSelectionUndeclared = "US7003";
    public const string DomainRetentionUndeclared = "US7004";
    public const string DomainShapeInvalid = "US7005";
    public const string GatherKindFieldMissing = "US7101";
    public const string GatherFamilyDuplicate = "US7102";
    public const string GatherShapingFamilyMissing = "US7103";
    public const string GatherShapingSummaryEmpty = "US7104";
    public const string GatherWildcardShapingMissing = "US7105";
    public const string GatherShapeInvalid = "US7106";
    public const string TableShapeInvalid = "US7201";
    public const string TableColumnInvalid = "US7202";
    public const string TableColumnDuplicate = "US7203";
    public const string RecordShapeInvalid = "US7204";
    public const string RecordTableUndeclared = "US7205";

    /// <summary><c>[Record] table=</c> 使用表容器名而非表 id（E-15 已收紧：error）。</summary>
    public const string RecordTableUsesContainer = "US7206";

    /// <summary>同名 <c>[Table]</c> 重复声明（产物 winner = FirstWins）。</summary>
    public const string TableIdDuplicate = "US7207";

    /// <summary>同名 <c>[Record]</c> 重复声明（产物 winner = FirstWins）。</summary>
    public const string RecordIdDuplicate = "US7208";

    /// <summary>UI 声明形态非法（<c>[Record] view_*</c> / <c>region_*</c> / <c>loc_*</c> 缺项或引用未声明区域）。</summary>
    public const string UiDeclarationShapeInvalid = "US7211";

    /// <summary>UI 声明不可产出（缺 <c>[Table]</c> / 缺视图 / 缺 <c>[Space]</c> loc 坐标集）。</summary>
    public const string UiDeclarationNotProducible = "US7212";
    public const string LlmContractOutputUndeclared = "US7301";
    public const string LlmContractInputUndeclared = "US7302";
    public const string LlmDeclShapeInvalid = "US7303";
    public const string LlmDeclSpaceUnknown = "US7304";

    // ── US74xx [KeySpace] ───────────────────────────────────────────────
    public const string KeyFamilyDuplicate = "US7401";
    public const string KeyFamilyTemplateMissing = "US7402";
    public const string KeySurfaceFamilyUnknown = "US7403";
    public const string KeyPortFamilyUnknown = "US7404";
    public const string KeyPolicyDuplicate = "US7405";
    public const string KeyLineUnparsed = "US7406";

    /// <summary>单文件装载无整包 <c>[KeySpace]</c>：预期态，不判红（跨层判据由整包编译承担）。</summary>
    public const string SingleFileNoKeySpace = "US7407";

    // ── US75xx [Command] ────────────────────────────────────────────────
    public const string CommandDuplicate = "US7501";
    public const string CommandChannelUnknown = "US7502";
    public const string CommandOpIncomplete = "US7503";
    public const string CommandKeyFamilyUnknown = "US7504";
    public const string CommandKeySurfaceUnknown = "US7505";
    public const string CommandKeyChainFieldUnknown = "US7506";
    public const string CommandPortUnknown = "US7507";
    public const string CommandOpRefUnknown = "US7508";
    public const string CommandDefaultUnknown = "US7509";
    public const string CommandLineUnparsed = "US7510";

    // ── US77xx [ReadModel] ──────────────────────────────────────────────
    public const string ReadModelDuplicate = "US7701";
    public const string ReadModelSourceMissing = "US7702";
    public const string ReadModelVersionUnknown = "US7703";
    public const string ReadModelTtlInvalid = "US7704";
    public const string ReadModelProjectorMissing = "US7705";
    public const string ReadModelLineUnparsed = "US7706";
    public const string ReadModelOpRefUnknown = "US7707";
    public const string ReadModelUnused = "US7708";
    public const string SegmentFieldDuplicate = "US7709";
    public const string SegmentTypeUnknown = "US7710";
    public const string ReadModelFieldsUndeclared = "US7711";
    public const string ReadModelFieldsEmpty = "US7712";
    public const string ReadModelFieldNoField = "US7713";
    public const string SegmentFieldMissing = "US7714";

    // ── US76xx Agent 适配面 ─────────────────────────────────────────────
    public const string SkillBackendUnknown = "US7601";
    public const string SkillBandUndeclared = "US7602";
    public const string SkillBaseBandMissing = "US7603";
    public const string PortFnUnknown = "US7604";
    public const string ToolTrackUnknown = "US7605";
    public const string BehaviorActionUnknown = "US7606";

    // ── US78xx 端口执行体归属 / US9xxx 能力未装配 ───────────────────────
    public const string PortSkillUndeclared = "US7801";
    public const string PortExecutorNotExclusive = "US7802";
    public const string PortKindUnknown = "US7803";
    public const string GraphBackendUnavailable = "US9001";
    public const string ObsBackendUnavailable = "US9002";
    public const string ObsRegistrationConflict = "US9003";

    // ── US80xx 计算层（[Compute]）静态诊断（US8xxx 计算段，独立于 US81xx 关系段）──
    public const string ComputeHeaderInvalid = "US8001";
    public const string ComputeBoundaryViolation = "US8002";
    public const string ComputeSyntaxInvalid = "US8003";
    public const string ComputeNameUndeclared = "US8004";
    public const string ComputeTypeMismatch = "US8005";
    public const string ComputeBindingDuplicate = "US8006";
    public const string ComputeWriteImmutable = "US8007";
    public const string ComputeReadBeforeDefine = "US8008";
    public const string ComputeCalleeInvalid = "US8009";
    public const string ComputeBudgetMissing = "US8010";
    public const string ComputeBudgetInvalid = "US8011";
    public const string ComputePurityInvalid = "US8012";
    public const string ComputeEffectUndeclared = "US8013";
    public const string ComputeShareExceeded = "US8014";
    public const string ComputeLoopInvalid = "US8015";
    public const string ComputeRecursionBudgetMissing = "US8016";
    public const string ComputeRecursionNotEnabled = "US8017";
    public const string ComputeProgramNotProducible = "US8020";

    // ── US84xx 计算层运行/版本诊断（不是编译诊断）──
    public const string ComputeBudgetExceeded = "US8401";
    public const string ComputeStackResourceExceeded = "US8402";
    public const string ComputeHeapResourceExceeded = "US8403";
    public const string ComputeEffectDenied = "US8404";
    public const string ComputeCancelled = "US8405";
    public const string ComputeWatchdogTimeout = "US8406";
    public const string ComputeStateDiscarded = "US8407";
    public const string ComputePortFailure = "US8408";
    public const string ComputeArithmeticError = "US8409";
    public const string ComputeVersionRejected = "US8410";


    // ── US81xx 关系声明面（[Relation] / [Invariant] / [Derive]）──────────
    public const string RelationDuplicate = "US8101";
    public const string RelationEdgeUndeclared = "US8102";
    public const string RelationEndpointMismatch = "US8103";
    public const string RelationFlowUnknown = "US8104";
    public const string RelationNamespaceUnknown = "US8105";
    public const string RelationFieldInvalid = "US8106";
    public const string RelationMountMissing = "US8107";
    public const string RelationEmitUndeclared = "US8108";
    public const string InvariantDuplicate = "US8109";
    public const string InvariantEdgeUndeclared = "US8110";
    public const string InvariantKindUnknown = "US8111";
    public const string InvariantOnViolationInvalid = "US8112";
    public const string InvariantScopeUndeclared = "US8113";
    public const string InvariantDuplicateShape = "US8114";
    public const string DeriveDuplicate = "US8115";
    public const string DeriveEndpointUndeclared = "US8116";
    public const string DeriveEdgeUndeclared = "US8117";
    public const string DeriveViaBroken = "US8118";
    public const string DeriveFieldInvalid = "US8119";
    public const string DeriveEdgeDeprecated = "US8120";
    public const string DeriveDuplicateShape = "US8121";
    public const string RelationPlanNotProducible = "US8122";
    public const string MountDuplicate = "US8123";
    public const string MountRelationUndeclared = "US8124";
    public const string MountTriggerUnknown = "US8125";
    public const string MountFieldInvalid = "US8126";
    public const string MountRelationUnbound = "US8127";

    /// <summary>[Invariant] guard.pre/guard.post/posture 非法（姿态不在受控词域或声明了姿态却无谓词）。</summary>
    public const string InvariantGuardInvalid = "US8128";

    // ── US82xx 成员级声明（[Const]）闸A ─────────────────────────────────
    /// <summary>[Const] target 形态非法（须「命名空间.类型」，至少两段）。</summary>
    public const string ConstTargetInvalid = "US8201";

    /// <summary>[Const] kind / valueType 不在受控词域。</summary>
    public const string ConstKindInvalid = "US8202";

    /// <summary>[Const] modifier 与 kind 组合非法（static record 不存在）。</summary>
    public const string ConstModifierInvalid = "US8203";

    /// <summary>[Const] 成员名非法（文法或 C# 关键字）。</summary>
    public const string ConstMemberInvalid = "US8204";

    /// <summary>[Const] 成员名重复（单元内或同 target 跨单元）。</summary>
    public const string ConstMemberDuplicate = "US8205";

    /// <summary>[Const] 同 target 多个单元的 kind/modifier 不一致。</summary>
    public const string ConstTargetConflict = "US8206";

    /// <summary>[Const] 值表达式不在白名单（禁 arbitrary code）。</summary>
    public const string ConstValueExpressionInvalid = "US8207";

    /// <summary>[Const] 续行无法解析为 <c>Name = Expr</c>。</summary>
    public const string ConstLineUnparsed = "US8208";

    // ── US83xx 产品图声明面（[Product] / [Face]）─────────────────────────
    /// <summary>[Product] 产品键重复声明。</summary>
    public const string ProductDuplicate = "US8301";

    /// <summary>[Product] 必填字段缺失或非法（level/role/out/idempotency）。</summary>
    public const string ProductFieldInvalid = "US8302";

    /// <summary>[Product] level= 指向未声明的 [Space] 层。</summary>
    public const string ProductLevelUndeclared = "US8303";

    /// <summary>[Product]/[Face] 声明行含无法解析的续行。</summary>
    public const string ProductLineUnparsed = "US8304";

    /// <summary>[Product] accepts= 形态非法（须 <c>owner:…,channel:…</c>）。</summary>
    public const string ProductAcceptsInvalid = "US8305";

    /// <summary>[Face] 面键重复声明。</summary>
    public const string FaceDuplicate = "US8306";

    /// <summary>[Face] product= 指向未声明的 [Product]。</summary>
    public const string FaceProductUndeclared = "US8307";

    /// <summary>[Face] fields= 不是产品出字段的子集。</summary>
    public const string FaceFieldNotSubset = "US8308";

    /// <summary>[Face] 声明了 fields= 但解析后为空。</summary>
    public const string FaceFieldsEmpty = "US8309";

    /// <summary>产品图不可产出（无任何 [Product]/[Face] 声明）。</summary>
    public const string ProductGraphNotProducible = "US8310";

    /// <summary>全量码表（声明序；序用于 README 生成与唯一性断言）。</summary>
    public static readonly IReadOnlyList<UsharpCodeSpec> All = new[]
    {
        E(SpaceDup, "Space", UsharpSeverity.Error, "同一空间 id 重复声明", "spaceId"),
        E(AxisDup, "Space", UsharpSeverity.Error, "同一空间内坐标重复声明", "spaceId, axis"),
        E(DeclEmpty, "Space", UsharpSeverity.Error, "声明为空（缺 id）", "prefix"),
        E(MatrixIdDuplicate, "Matrix", UsharpSeverity.Error, "同名 [Matrix] 重复声明", "matrixId"),
        E(FlowIdDuplicate, "Flow", UsharpSeverity.Error, "同名 [Flow] 重复声明", "flowId"),
        E(KeySpaceDuplicate, "KeySpace", UsharpSeverity.Error, "多个 [KeySpace] 声明（单键空间模型）", "keyspaceId"),
        E(DeclarationLoadFailure, "Declaration", UsharpSeverity.Error, "声明装载/回填/投影执行失败", "reason"),
        E(CallDepthTruncated, "ControlFlow", UsharpSeverity.Warning, "控制流子流嵌套超过 MaxCallDepth（已截断，后续子流未装配）", "flowId, limit"),
        E(ControlFlowSegmentUnparsed, "Binding", UsharpSeverity.Error, "控制流绑定段不可解析（无 '=' / 空键 / 空值）", "declaration, field, segment"),
        E(MatrixRowInvalid, "Matrix", UsharpSeverity.Error, "矩阵行形态非法", "matrixId, row"),
        E(AxisKindUnknown, "Space", UsharpSeverity.Error, "空间坐标值类非法（闸A 前移；矩阵装配同判据）", "spaceId, axis, kind"),
        E(SpaceKindUnknown, "Space", UsharpSeverity.Error, "[Space] kind= 取值非法", "spaceId, kind"),
        E(AxisLineUnparsed, "Space", UsharpSeverity.Error, "缩进块内坐标行不可解析", "spaceId, line"),
        E(CommandChannelMalformed, "Command", UsharpSeverity.Error, "[Command] channel= 不含 '.'", "action, channel"),
        E(CommandSpaceUndeclared, "Command", UsharpSeverity.Error, "[Command] 引用空间未声明", "action, space"),
        E(RuleEnabledInvalid, "Rule", UsharpSeverity.Error, "[Rule] enabled= 非法布尔", "ruleId, value"),
        E(ObsEnumSegmentInvalid, "Obs", UsharpSeverity.Error, "[Obs] enum= 段非法", "obsId, segment"),
        E(DocumentBodyLineUnparsed, "Document", UsharpSeverity.Error, "落库正文行不可解析", "documentId, line"),
        E(UnregisteredPrefix, "Decl", UsharpSeverity.Error, "声明行前缀未在任何已装载领域包注册（未装载 ⇒ 不识别）", "prefix"),

        E(SpaceUnknown, "Ref", UsharpSeverity.Error, "引用的空间未声明", "spaceId"),
        E(CoordUndeclared, "Ref", UsharpSeverity.Error, "引用坐标未在空间声明", "spaceId, key"),
        E(MatrixRowOutUndeclared, "Matrix", UsharpSeverity.Error, "矩阵行输出坐标未声明", "matrixId, key"),
        E(MatrixRowInputUndeclared, "Matrix", UsharpSeverity.Error, "矩阵行输入坐标未声明", "matrixId, key"),
        E(FlowStepUndeclared, "Flow", UsharpSeverity.Error, "流步骤键未声明", "flowId, key"),
        E(SubFlowUnknown, "Flow", UsharpSeverity.Error, "子流未声明", "flowId, subFlow"),
        E(RefShapeInvalid, "Ref", UsharpSeverity.Error, "[Ref] 形态非法", "refId"),
        E(SpaceHierarchyInvalid, "Hierarchy", UsharpSeverity.Error, "层图非法（形状/父层/可达/环）", "spaceId"),
        E(SubSpaceAxisUndeclared, "Hierarchy", UsharpSeverity.Error, "子空间坐标未在父空间声明", "child, key"),
        E(MatrixRowWriteOutOfSubSpace, "Hierarchy", UsharpSeverity.Error, "矩阵行越界写祖先层坐标", "layer, key"),
        E(ProcessorBindingNotSingle, "Hierarchy", UsharpSeverity.Error, "处理器绑定非单源", "layer"),
        E(SelfRecursiveBudgetMissing, "Hierarchy", UsharpSeverity.Warning, "自环层未声明 budget=", "layer"),
        E(RefScopeUndeclared, "Ref", UsharpSeverity.Error, "[Ref] scope= 未声明", "refId, scope"),
        E(ConnectEndpointUnknown, "Connect", UsharpSeverity.Error, "connects= 端点不可解析", "flowId, endpoint"),
        E(ConnectEdgeTypeEmpty, "Connect", UsharpSeverity.Error, "connects= 边类型为空", "flowId"),
        E(CrossBlockWriteDependencyMissing, "Connect", UsharpSeverity.Error, "跨块写依赖未声明", "layer, key"),
        E(PlanFieldInvalid, "ProcessPlan", UsharpSeverity.Error, "处理编排字段取值非法", "flowId, field"),
        E(BindingKeyDuplicate, "Binding", UsharpSeverity.Error, "控制流绑定段重复键", "bindingId, key"),

        E(PortVocabularyUndeclared, "StaticContract", UsharpSeverity.Error,
            "[Node] 入参未在键端口词表声明（收集式 nodes.* 除外；闭包无终点）", "nodeId, port"),
        E(NodePortDeclConflict, "StaticContract", UsharpSeverity.Error,
            "[Node] 端口声明自相矛盾（nullable/conditional 越过 outports，或 required 越过 inports）", "nodeId, port"),
        E(NodeNameDuplicate, "StaticContract", UsharpSeverity.Error,
            "[Node] 名重复声明（读取器静默取首个 ⇒ 步骤→执行体错配）", "nodeId"),

        E(NodeOutportUnrealized, "StaticContract", UsharpSeverity.Error,
            "出参未被实现产出（声明↔实现矛盾；运行期必现 exec.port-missing）", "fn, port"),
        E(ImplFactsUnreadable, "StaticContract", UsharpSeverity.Error,
            "实现面事实文件不可解析（functions.facts.json）", "path"),
        E(FunctionPortUnrealized, "StaticContract", UsharpSeverity.Error,
            "实现自述产出未被分支兑现（承诺↔实现矛盾）", "fn, port"),
        E(ImplCoverageGap, "StaticContract", UsharpSeverity.Warning,
            "实现面抽调盲区（该函数的交叉判据被跳过）", "fn, file"),
        E(ImplFactsStale, "StaticContract", UsharpSeverity.Error,
            "实现面事实与源码不一致（须重抽 functions.facts.json）", "path"),
        E(WaiverInvalid, "StaticContract", UsharpSeverity.Error,
            "契约豁免条目非法或已过期（过期豁免不再抑制诊断）", "waiver"),
        E(WaiverUnmatched, "StaticContract", UsharpSeverity.Warning,
            "契约豁免未命中任何诊断（宜移除，否则形成永久盲区）", "waiver"),

        E(TermZoneInvalid, "Decision", UsharpSeverity.Error, "词元 zone= 缺失或非法", "spaceId, term"),
        E(DecisionTermUndeclared, "Decision", UsharpSeverity.Error, "when= 引用未声明词元", "ruleId, term"),
        E(DecisionPriorityConflict, "Decision", UsharpSeverity.Error, "同层 priority 冲突", "layer"),
        E(DecisionAbsorbUndeclared, "Decision", UsharpSeverity.Error, "absorb= 悬空", "layer, label"),
        E(DecisionShapeInvalid, "Decision", UsharpSeverity.Error, "判据读法形态非法", "matrixId"),
        E(DecisionCrossUndeclared, "Decision", UsharpSeverity.Error, "cross.<名> 未声明", "ruleId, cross"),

        E(CrDangling, "CrRef", UsharpSeverity.Warning, "跨库引用悬空（同批不可解析，显式可见化）", "refId, key"),
        E(DeprecatedReferenced, "CrRef", UsharpSeverity.Warning, "引用了废弃符号", "refId, key"),
        E(EdgePeerUnknown, "Edge", UsharpSeverity.Warning, "边对端未声明（可执行体未登记；拓扑流可无 [Node]）", "edge"),
        E(CircularReference, "Graph", UsharpSeverity.Error, "引用图存在环", "node"),
        E(EdgeTypeUnmapped, "Graph", UsharpSeverity.Error, "边类型未映射", "edgeType"),
        E(EdgeTypeUnknown, "Graph", UsharpSeverity.Error, "边类型未知", "edgeType"),
        E(FlowIntegrityViolation, "Graph", UsharpSeverity.Error, "流完整性违规", "flowId"),

        E(FlowNotDeclared, "FlowEmit", UsharpSeverity.Error, "流未声明（不可产出）", "flowId"),
        E(FlowStepUnmapped, "FlowEmit", UsharpSeverity.Error, "步骤键无 [Node] 声明", "flowId, key"),
        E(SuccessCriterionUnknown, "FlowEmit", UsharpSeverity.Error, "success= 词元未知", "flowId, criterion"),
        E(HierarchySchemaNotProducible, "HierarchyEmit", UsharpSeverity.Error, "层次 schema 不可产出", "spaceId"),
        E(ChainTailAlreadyLinked, "ChainEmit", UsharpSeverity.Warning, "链尾重复连接（首个生效）", "flowId"),
        E(LocPlacementNotProducible, "LocEmit", UsharpSeverity.Error, "位置反解表不可产出", "matrixId"),
        E(RefEdgeNotProducible, "RefEdgeEmit", UsharpSeverity.Error, "归属边声明不可产出", "refId"),
        E(DomainSpecNotProducible, "DomainEmit", UsharpSeverity.Error, "节点域定义不可产出", "domainId"),
        E(GatherSpecNotProducible, "GatherEmit", UsharpSeverity.Error, "节点聚拢声明不可产出", "domainId"),
        E(HierarchySchemaAbsent, "HierarchyEmit", UsharpSeverity.Info,
            "本编译无 [Space] contains= 声明（无层次面可产出）", "file"),
        E(AgentTypeNotProducible, "TypeCatalogEmit", UsharpSeverity.Error,
            "类型目录不可产出（缺三件套或类型重复）", "typeId"),


        E(ObsEntityScopeUndefined, "Obs", UsharpSeverity.Error, "entity 的 scope 未声明", "obsId"),
        E(ObsEmitUndeclared, "Obs", UsharpSeverity.Error, "emit= 事件未声明", "flowId, key"),
        E(ObsDeclDuplicate, "Obs", UsharpSeverity.Error, "观测声明重复", "obsId"),
        E(ObsEnumFieldNotRequired, "Obs", UsharpSeverity.Error, "enum= 字段不在 required= 集合", "obsId, field"),
        E(ObsEventUnconsumed, "Obs", UsharpSeverity.Warning, "事件无消费方", "obsId"),
        E(ObsFileDuplicate, "Obs", UsharpSeverity.Error, "kind=file 重复声明", "obsId"),
        E(ObsKindUnknown, "Obs", UsharpSeverity.Error, "kind= 取值非法", "obsId, kind"),

        E(DomainIdentityInvalid, "Domain", UsharpSeverity.Error, "域身份缺失或占位符不覆盖", "domainId"),
        E(DomainPlacementIdDuplicate, "Domain", UsharpSeverity.Error, "域位置 id 重复", "domainId, placementId"),
        E(DomainSelectionUndeclared, "Domain", UsharpSeverity.Error, "selection= 未声明", "domainId, selection"),
        E(DomainRetentionUndeclared, "Domain", UsharpSeverity.Error, "retention= 未声明", "domainId, retention"),
        E(DomainShapeInvalid, "Domain", UsharpSeverity.Error, "域声明形态非法", "domainId"),

        E(GatherKindFieldMissing, "Gather", UsharpSeverity.Error, "缺 kind-field", "gatherId"),
        E(GatherFamilyDuplicate, "Gather", UsharpSeverity.Error, "聚拢族名重复", "gatherId, family"),
        E(GatherShapingFamilyMissing, "Gather", UsharpSeverity.Error, "塑形行缺 family=", "gatherId"),
        E(GatherShapingSummaryEmpty, "Gather", UsharpSeverity.Error, "summary 为空列表", "gatherId, family"),
        E(GatherWildcardShapingMissing, "Gather", UsharpSeverity.Error, "缺通配塑形 *", "gatherId"),
        E(GatherShapeInvalid, "Gather", UsharpSeverity.Error, "聚拢声明形态非法", "gatherId"),

        E(TableShapeInvalid, "Table", UsharpSeverity.Error, "表声明形态非法", "tableId"),
        E(TableColumnInvalid, "Table", UsharpSeverity.Error, "列类型/标志非法", "tableId, column"),
        E(TableColumnDuplicate, "Table", UsharpSeverity.Error, "列名重复", "tableId, column"),
        E(RecordShapeInvalid, "Record", UsharpSeverity.Error, "记录声明形态非法", "recordId"),
        E(RecordTableUndeclared, "Record", UsharpSeverity.Error, "记录引用的表未声明", "recordId, tableId"),
        E(RecordTableUsesContainer, "Record", UsharpSeverity.Error, "[Record] table= 使用容器名而非表 id（表 id 与容器 id 不得混同）", "recordId, table"),
        E(TableIdDuplicate, "Table", UsharpSeverity.Error, "同名 [Table] 重复声明", "tableId"),
        E(RecordIdDuplicate, "Record", UsharpSeverity.Error, "同名 [Record] 重复声明", "recordId"),
        E(UiDeclarationShapeInvalid, "Ui", UsharpSeverity.Error, "UI 声明形态非法", "recordId"),
        E(UiDeclarationNotProducible, "Ui", UsharpSeverity.Error, "UI 声明不可产出", "file"),

        E(LlmContractOutputUndeclared, "LLMDecl", UsharpSeverity.Error, "output= 字段未在 O 区声明", "llmId, field"),
        E(LlmContractInputUndeclared, "LLMDecl", UsharpSeverity.Error, "input= 字段未在 I 区声明", "llmId, field"),
        E(LlmDeclShapeInvalid, "LLMDecl", UsharpSeverity.Error, "LLMDecl 形态非法", "llmId"),
        E(LlmDeclSpaceUnknown, "LLMDecl", UsharpSeverity.Error, "over= 空间未声明", "llmId, space"),

        E(KeyFamilyDuplicate, "KeySpace", UsharpSeverity.Error, "键族重复声明", "spaceId, family"),
        E(KeyFamilyTemplateMissing, "KeySpace", UsharpSeverity.Error, "键族缺 template=", "spaceId, family"),
        E(KeySurfaceFamilyUnknown, "KeySpace", UsharpSeverity.Error, "surface 族与所属族不一致", "spaceId, surface"),
        E(KeyPortFamilyUnknown, "KeySpace", UsharpSeverity.Error, "port 指向未声明族", "spaceId, port"),
        E(KeyPolicyDuplicate, "KeySpace", UsharpSeverity.Error, "policy 重复声明", "spaceId, policy"),
        E(KeyLineUnparsed, "KeySpace", UsharpSeverity.Error, "[KeySpace] 续行不可解析", "spaceId, line"),
        E(SingleFileNoKeySpace, "KeySpace", UsharpSeverity.Info,
            "[Domain] 已声明 coordinates 但本次编译无 [KeySpace]（单文件装载：跨层校验由整包编译承担）", "domainId"),

        E(CommandDuplicate, "Command", UsharpSeverity.Error, "[Command] 重复声明", "action"),
        E(CommandChannelUnknown, "Command", UsharpSeverity.Error, "channel 坐标未声明", "action, channel"),
        E(CommandOpIncomplete, "Command", UsharpSeverity.Error, "op 声明不完整", "action, op"),
        E(CommandKeyFamilyUnknown, "Command", UsharpSeverity.Error, "key 的族未声明", "action, family"),
        E(CommandKeySurfaceUnknown, "Command", UsharpSeverity.Error, "key 的面未声明", "action, surface"),
        E(CommandKeyChainFieldUnknown, "Command", UsharpSeverity.Error, "chain 字段未声明", "action, field"),
        E(CommandPortUnknown, "Command", UsharpSeverity.Error, "port 未声明", "action, port"),
        E(CommandOpRefUnknown, "Command", UsharpSeverity.Error, "key op= 未声明", "action, op"),
        E(CommandDefaultUnknown, "Command", UsharpSeverity.Error, "default=/fallback= 未声明", "action, op"),
        E(CommandLineUnparsed, "Command", UsharpSeverity.Error, "[Command] 续行不可解析", "action, line"),

        E(SkillBackendUnknown, "Agent.Skill", UsharpSeverity.Error, "[Skill] backend= 不在工具注册表", "skillId, backend"),
        E(SkillBandUndeclared, "Agent.Skill", UsharpSeverity.Error, "[Profile] bands= 未声明", "profileId, band"),
        E(SkillBaseBandMissing, "Agent.Skill", UsharpSeverity.Error, "[Profile] base=on 缺 bands", "profileId"),
        E(PortFnUnknown, "Agent.Port", UsharpSeverity.Error, "[Node] fn= 不在函数注册表", "nodeId, fn"),
        E(ToolTrackUnknown, "Agent.Tool", UsharpSeverity.Error, "轨 id 不在实现注册表", "face, track"),
        E(BehaviorActionUnknown, "Agent.Behavior", UsharpSeverity.Error, "[Rule] action= 不在 [Node]/动作注册表", "ruleId, action"),

        E(PortSkillUndeclared, "Agent.Port", UsharpSeverity.Error, "[Node] skill= 未声明", "nodeId, skill"),
        E(PortExecutorNotExclusive, "Agent.Port", UsharpSeverity.Error, "[Node] 执行体归属非恰一", "nodeId"),
        E(PortKindUnknown, "Agent.Port", UsharpSeverity.Error, "[Node] kind= 越界", "nodeId, kind"),

        E(ReadModelDuplicate, "ReadModel", UsharpSeverity.Error, "[ReadModel] 模型 id 重复声明", "modelId"),
        E(ReadModelSourceMissing, "ReadModel", UsharpSeverity.Error, "[ReadModel] source= 缺失（至少一个源键）", "modelId"),
        E(ReadModelVersionUnknown, "ReadModel", UsharpSeverity.Error, "[ReadModel] version= 不在词表", "modelId, version"),
        E(ReadModelTtlInvalid, "ReadModel", UsharpSeverity.Error, "[ReadModel] version=Ttl 但 ttl= 缺失或非正", "modelId, ttl"),
        E(ReadModelProjectorMissing, "ReadModel", UsharpSeverity.Error, "[ReadModel] projector= 缺失", "modelId"),
        E(ReadModelLineUnparsed, "ReadModel", UsharpSeverity.Error, "[ReadModel] 续行不可解析", "modelId, line"),
        E(ReadModelOpRefUnknown, "ReadModel", UsharpSeverity.Error, "[Command] op model= 指向未声明读模型", "action, op, model"),
        E(ReadModelUnused, "ReadModel", UsharpSeverity.Error, "[ReadModel] 声明无任何 op 引用（死声明）", "modelId"),
        E(SegmentFieldDuplicate, "Segment", UsharpSeverity.Error, "[Segment] field= 重复声明", "segmentId, field"),
        E(SegmentTypeUnknown, "Segment", UsharpSeverity.Error, "[Segment] type= 不在词表", "segmentId, type"),
        E(ReadModelFieldsUndeclared, "ReadModel", UsharpSeverity.Error, "[ReadModel] fields= 引用未声明段", "modelId, segment"),
        E(ReadModelFieldsEmpty, "ReadModel", UsharpSeverity.Error, "[ReadModel] fields= 解析后为空", "modelId"),
        E(ReadModelFieldNoField, "ReadModel", UsharpSeverity.Error, "[ReadModel] fields= 引用段缺 field=", "modelId, segment"),
        E(SegmentFieldMissing, "Segment", UsharpSeverity.Warning, "[Segment] 缺 field=（未进 DTO）", "segmentId"),

        E(GraphBackendUnavailable, "Graph", UsharpSeverity.Info, "图后端未装配", "-"),
        E(ObsBackendUnavailable, "Obs", UsharpSeverity.Info, "观测后端未装配", "-"),
        E(ObsRegistrationConflict, "Obs", UsharpSeverity.Error, "观测契约登记冲突", "contractKey"),

        E(RelationDuplicate, "Relation", UsharpSeverity.Error, "[Relation] 操作名重复声明", "operation"),
        E(RelationEdgeUndeclared, "Relation", UsharpSeverity.Error, "[Relation] edge= 未声明", "operation, edge"),
        E(RelationEndpointMismatch, "Relation", UsharpSeverity.Error, "[Relation] src/tgt 未声明或与 [Edge] 不一致", "operation, src, tgt"),
        E(RelationFlowUnknown, "Relation", UsharpSeverity.Error, "[Relation] flow= 不存在或执行体不是 fn=relation_apply", "operation, flow"),
        E(RelationNamespaceUnknown, "Relation", UsharpSeverity.Error, "[Relation] namespace= 未声明", "operation, namespace"),
        E(RelationFieldInvalid, "Relation", UsharpSeverity.Error, "[Relation] duplicate/on_missing/arity 非法", "operation, field"),
        E(RelationMountMissing, "Relation", UsharpSeverity.Error, "归属边缺少 mount_* operation（或有多个）", "edge"),
        E(RelationEmitUndeclared, "Relation", UsharpSeverity.Error, "[Relation] emit= 事件未声明", "operation, emit"),
        E(InvariantDuplicate, "Invariant", UsharpSeverity.Error, "[Invariant] 名重复声明", "invariant"),
        E(InvariantEdgeUndeclared, "Invariant", UsharpSeverity.Error, "[Invariant] edge= 未声明", "invariant, edge"),
        E(InvariantKindUnknown, "Invariant", UsharpSeverity.Error, "[Invariant] kind= 非法", "invariant, kind"),
        E(InvariantOnViolationInvalid, "Invariant", UsharpSeverity.Error, "[Invariant] on_violation= 非法", "invariant, value"),
        E(InvariantScopeUndeclared, "Invariant", UsharpSeverity.Error, "[Invariant] scope= 未声明", "invariant, scope"),
        E(InvariantDuplicateShape, "Invariant", UsharpSeverity.Error, "[Invariant] (edge,kind,scope) 重复声明", "invariant, edge, kind"),
        E(DeriveDuplicate, "Derive", UsharpSeverity.Error, "[Derive] 名重复声明", "derive"),
        E(DeriveEndpointUndeclared, "Derive", UsharpSeverity.Error, "[Derive] from/to 未声明", "derive, type"),
        E(DeriveEdgeUndeclared, "Derive", UsharpSeverity.Error, "[Derive] via 含未声明边", "derive, edge"),
        E(DeriveViaBroken, "Derive", UsharpSeverity.Error, "[Derive] via 首尾不相接", "derive, via"),
        E(DeriveFieldInvalid, "Derive", UsharpSeverity.Error, "[Derive] op/normalize/order/empty 非法", "derive, field"),
        E(DeriveEdgeDeprecated, "Derive", UsharpSeverity.Error, "[Derive] via 含废弃边", "derive, edge"),
        E(DeriveDuplicateShape, "Derive", UsharpSeverity.Error, "[Derive] (from,to,via) 重复声明", "derive"),
        // 计算层（[Compute]）：静态 + 运行/版本。
        E(ComputeHeaderInvalid, "Compute", UsharpSeverity.Error, "计算单元声明头非法", "calcId"),
        E(ComputeBoundaryViolation, "Compute", UsharpSeverity.Error, "计算边界违规（声明头承载计算/声明体出现计算）", "calcId"),
        E(ComputeSyntaxInvalid, "Compute", UsharpSeverity.Error, "计算语法非法", "calcId"),
        E(ComputeNameUndeclared, "Compute", UsharpSeverity.Error, "计算标识未声明", "name"),
        E(ComputeTypeMismatch, "Compute", UsharpSeverity.Error, "计算类型不匹配", "calcId"),
        E(ComputeBindingDuplicate, "Compute", UsharpSeverity.Error, "计算绑定重复", "name"),
        E(ComputeWriteImmutable, "Compute", UsharpSeverity.Error, "写入不可变值", "name"),
        E(ComputeReadBeforeDefine, "Compute", UsharpSeverity.Error, "读在定义之前", "name"),
        E(ComputeCalleeInvalid, "Compute", UsharpSeverity.Error, "被调计算单元非法", "calcId"),
        E(ComputeBudgetMissing, "Compute", UsharpSeverity.Error, "计算预算缺失（已停用码位）", "calcId"),
        E(ComputeBudgetInvalid, "Compute", UsharpSeverity.Error, "计算预算/深度非法", "calcId"),
        E(ComputePurityInvalid, "Compute", UsharpSeverity.Error, "计算纯度声明非法", "calcId"),
        E(ComputeEffectUndeclared, "Compute", UsharpSeverity.Error, "效果未声明", "calcId"),
        E(ComputeShareExceeded, "Compute", UsharpSeverity.Error, "共享额度超限", "calcId"),
        E(ComputeLoopInvalid, "Compute", UsharpSeverity.Error, "循环声明非法", "calcId"),
        E(ComputeRecursionBudgetMissing, "Compute", UsharpSeverity.Error, "递归预算缺失（已停用码位）", "calcId"),
        E(ComputeRecursionNotEnabled, "Compute", UsharpSeverity.Error, "递归未启用（已停用码位）", "calcId"),
        E(ComputeProgramNotProducible, "Compute", UsharpSeverity.Error, "计算程序不可产出", "calcId"),
        E(ComputeBudgetExceeded, "Compute", UsharpSeverity.Error, "计算预算耗尽（运行）", "calcId"),
        E(ComputeStackResourceExceeded, "Compute", UsharpSeverity.Error, "计算栈资源耗尽（运行）", "calcId"),
        E(ComputeHeapResourceExceeded, "Compute", UsharpSeverity.Error, "计算堆资源耗尽（运行）", "calcId"),
        E(ComputeEffectDenied, "Compute", UsharpSeverity.Error, "计算效果被拒（运行）", "calcId"),
        E(ComputeCancelled, "Compute", UsharpSeverity.Error, "计算被取消（运行）", "calcId"),
        E(ComputeWatchdogTimeout, "Compute", UsharpSeverity.Error, "计算看门狗超时（运行）", "calcId"),
        E(ComputeStateDiscarded, "Compute", UsharpSeverity.Error, "计算状态被丢弃（运行）", "calcId"),
        E(ComputePortFailure, "Compute", UsharpSeverity.Error, "计算端口失败（运行）", "calcId"),
        E(ComputeArithmeticError, "Compute", UsharpSeverity.Error, "计算算术错误（运行）", "calcId"),
        E(ComputeVersionRejected, "Compute", UsharpSeverity.Error, "计算快照版本被拒（运行）", "calcId"),

        E(RelationPlanNotProducible, "RelationEmit", UsharpSeverity.Error, "关系计划不可产出", "reason"),
        E(MountDuplicate, "Mount", UsharpSeverity.Error, "[Mount] MountId 重复声明", "mount"),
        E(MountRelationUndeclared, "Mount", UsharpSeverity.Error, "[Mount] relation= 未在 [Relation] 声明", "mount, relation"),
        E(MountTriggerUnknown, "Mount", UsharpSeverity.Error, "[Mount] trigger= 未声明事件或不在内置触发集", "mount, trigger"),
        E(MountFieldInvalid, "Mount", UsharpSeverity.Error, "[Mount] stage/family/coalesce/posture/order 非法或出现禁用字段", "mount, field"),
        E(MountRelationUnbound, "Mount", UsharpSeverity.Error, "ensure 关系操作缺少 [Mount] 绑定", "relation"),
        E(InvariantGuardInvalid, "Invariant", UsharpSeverity.Error, "[Invariant] guard.pre/guard.post/posture 非法", "invariant, field"),
        E(ProductDuplicate, "Product", UsharpSeverity.Error, "[Product] 产品键重复声明", "product"),
        E(ProductFieldInvalid, "Product", UsharpSeverity.Error, "[Product] 必填字段缺失或非法（level/role/out/idempotency）", "product, field"),
        E(ProductLevelUndeclared, "Product", UsharpSeverity.Error, "[Product] level= 指向未声明层", "product, level"),
        E(ProductLineUnparsed, "Product", UsharpSeverity.Error, "[Product]/[Face] 续行不可解析", "decl, line"),
        E(ProductAcceptsInvalid, "Product", UsharpSeverity.Error, "[Product] accepts= 形态非法（须 owner:…,channel:…）", "product, accepts"),
        E(FaceDuplicate, "Face", UsharpSeverity.Error, "[Face] 面键重复声明", "face"),
        E(FaceProductUndeclared, "Face", UsharpSeverity.Error, "[Face] product= 未在 [Product] 声明", "face, product"),
        E(FaceFieldNotSubset, "Face", UsharpSeverity.Error, "[Face] fields= 不是产品出字段子集", "face, field"),
        E(FaceFieldsEmpty, "Face", UsharpSeverity.Error, "[Face] fields= 解析后为空", "face"),
        E(ProductGraphNotProducible, "ProductEmit", UsharpSeverity.Error, "产品图不可产出（无 [Product]/[Face]）", "reason"),
        E(IdentityEntityInvalid, "Entity", UsharpSeverity.Error, "[Entity] scope/container/cardinality/role/authority 缺失或非法", "entity, field"),
        E(IdentityAuthorityNotSingle, "Entity", UsharpSeverity.Error, "每个 [Entity] 在 family 表中的 authority=true 权威面须恰一个", "entity, count"),
        E(IdentityLexiconOverlap, "KeyLexicon", UsharpSeverity.Error, "[KeyLexicon] 词表互斥被破坏（同一词条出现在两个词表）", "lexicon, value"),
        E(IdentityShapeInvalid, "Shape", UsharpSeverity.Error, "[AnswerShape]/[WindowShape] 缺必填约束或 default 未声明", "shape, field"),
        E(IdentityPolicyInvalid, "KeyPolicy", UsharpSeverity.Error, "[KeyPolicy] entity/cardinality/writer/on_unresolvable 缺失", "policy, field"),
        E(IdentityBridgeInvalid, "KeyBridge", UsharpSeverity.Error, "[KeyBridge] from/to/rule 缺失或 reversible 未声明", "bridge, field"),
        E(IdentityAuthorityPending, "Entity", UsharpSeverity.Info, "[Entity] 尚无 authority=true 的 family（语义层已声明；语法族待接）", "entity"),
        E(IdentityLineUnparsed, "Identity", UsharpSeverity.Error, "身份声明行含无法解析/重复的字段段（[Entity]/[KeyLexicon]/[AnswerShape]/[WindowShape]/[KeyPolicy]/[KeyBridge]）", "declaration, segment"),
        E(ConstTargetInvalid, "Const", UsharpSeverity.Error, "[Const] target 须为「命名空间.类型」（至少两段）", "target"),
        E(ConstKindInvalid, "Const", UsharpSeverity.Error, "[Const] kind/valueType 不在受控词域", "target, field"),
        E(ConstModifierInvalid, "Const", UsharpSeverity.Error, "[Const] modifier 与 kind 组合非法", "target, modifier"),
        E(ConstMemberInvalid, "Const", UsharpSeverity.Error, "[Const] 成员名非法（文法或关键字）", "target, member"),
        E(ConstMemberDuplicate, "Const", UsharpSeverity.Error, "[Const] 成员名重复（单元内/同 target）", "target, member"),
        E(ConstTargetConflict, "Const", UsharpSeverity.Error, "[Const] 同 target 多单元 kind/modifier 不一致", "target"),
        E(ConstValueExpressionInvalid, "Const", UsharpSeverity.Error, "[Const] 值表达式不在白名单", "target, member, expression"),
        E(ConstLineUnparsed, "Const", UsharpSeverity.Error, "[Const] 续行无法解析为 Name = Expr", "target, line"),
        E(MachineSpaceUnknown, "Machine", UsharpSeverity.Error, "[Machine] over= 缺失/未声明/非 kind=terms 空间", "machine, space"),
        E(MachineTermUndeclared, "Machine", UsharpSeverity.Error, "[Machine] 状态/事件词元未在 over 空间声明", "machine, axis, term"),
        E(MachineTransitionDuplicate, "Machine", UsharpSeverity.Error, "[Machine] (from,event) 重复声明", "machine, from, event"),
        E(MachineTerminalOutgoing, "Machine", UsharpSeverity.Error, "[Machine] 终态存在出边", "machine, state"),
        E(MachineShapeInvalid, "Machine", UsharpSeverity.Error, "[Machine] 声明形态非法（缺字段/未知字段/行不可解析）", "machine, detail"),
        E(MachineStepUndeclared, "Machine", UsharpSeverity.Error, "[Machine] step= 未在声明闭包注册", "machine, step"),
        E(MachineInstanceFieldForbidden, "Machine", UsharpSeverity.Error, "[Machine] 含实例字段（定义只允许类型级事实）", "machine, field"),
        E(MachineUnreachableState, "Machine", UsharpSeverity.Error, "[Machine] 状态从 initial 不可达", "machine, state"),
        E(MachineIdDuplicate, "Machine", UsharpSeverity.Error, "同名 [Machine] 重复声明", "machine"),
        E(FragmentShapeInvalid, "Fragment", UsharpSeverity.Error, "[Fragment] 声明形态非法（缺 id/未知字段/行不可解析/含实例字段）", "fragment, detail"),
        E(FragmentKindUnknown, "Fragment", UsharpSeverity.Error, "[Fragment] kind 缺失或不在闭集（node|task|history|turn）", "fragment, kind"),
        E(FragmentPortInvalid, "Fragment", UsharpSeverity.Error, "[Fragment] 端口缺失/为空/重复", "fragment, port"),
        E(FragmentBindingUnknown, "Fragment", UsharpSeverity.Error, "[Fragment] 绑定不可解析（machine/effect）", "fragment, binding"),
        E(FlowGraphCycle, "FlowGraph", UsharpSeverity.Error, "[Flow] 组合图存在环", "flowId"),
        E(FlowGraphEntryNotSingle, "FlowGraph", UsharpSeverity.Error, "[Flow] 弱连通组件入口流不唯一", "flowId"),
        // ── US14xx 事实内核声明面（UFK）──────────────────────────────────
        E(FactEntityDuplicate, "FactEntity", UsharpSeverity.Error, "[FactEntity] 实体重复声明", "entity"),
        E(FactEntityShapeInvalid, "FactEntity", UsharpSeverity.Error, "[FactEntity] 声明形态非法（缺 owner/lifecycle/cascade）", "entity, field"),
        E(CarrierDuplicate, "Carrier", UsharpSeverity.Error, "[Carrier] 载体 id 重复声明", "carrier"),
        E(CarrierEntityUnknown, "Carrier", UsharpSeverity.Error, "[Carrier] entity= 未在 [FactEntity] 声明", "carrier, entity"),
        E(CarrierShapeInvalid, "Carrier", UsharpSeverity.Error, "[Carrier] 声明形态非法（place/key/required/probe 缺失或非法）", "carrier, field"),
        E(CriterionDuplicate, "Criterion", UsharpSeverity.Error, "[Criterion] 判据 id 重复声明", "criterion"),
        E(CriterionShapeInvalid, "Criterion", UsharpSeverity.Error, "[Criterion] 声明形态非法（carrier/key/expect 缺失或分支词非法）", "criterion, field"),
        E(ScenarioDuplicate, "Scenario", UsharpSeverity.Error, "[Scenario] 场景 id 重复声明", "scenario"),
        E(ScenarioShapeInvalid, "Scenario", UsharpSeverity.Error, "[Scenario] 声明形态非法（criteria 为空 / root 非法 / recompute 缺失）", "scenario, field"),
        E(ScenarioCriterionUnknown, "Scenario", UsharpSeverity.Error, "[Scenario] criteria= 引用未声明判据", "scenario, criterion"),
        E(CarrierRequiredMissing, "Carrier", UsharpSeverity.Error, "[FactEntity] 无任何 required 载体（实体可用性不可判定）", "entity"),
        E(CarrierProducerMissing, "Carrier", UsharpSeverity.Error,
            "[Carrier] required 载体未声明 producer=（无人写 ⇒ 供给面为空，关系写必然自拒）", "carrier, field"),
    };

    /// <summary>全部码值（声明序）。</summary>
    public static readonly IReadOnlyList<string> Codes = All.Select(s => s.Code).ToArray();

    private static readonly IReadOnlyDictionary<string, UsharpCodeSpec> ByCode =
        All.ToDictionary(s => s.Code, StringComparer.Ordinal);

    /// <summary>按码取值取登记事实（未登记 ⇒ false）。</summary>
    /// <param name="code">诊断码。</param>
    /// <param name="spec">登记事实。</param>
    public static bool TryGet(string? code, out UsharpCodeSpec spec)
    {
        if (!string.IsNullOrWhiteSpace(code) && ByCode.TryGetValue(code, out var found))
        {
            spec = found;
            return true;
        }

        spec = null!;
        return false;
    }

    /// <summary>码值唯一性断言（重复即抛；供单测与装配期自检）。</summary>
    public static void AssertUnique()
    {
        var duplicate = All.GroupBy(s => s.Code, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();
        if (duplicate.Length > 0)
            throw new InvalidOperationException($"诊断码重复：{string.Join(", ", duplicate)}");
    }

    private static UsharpCodeSpec E(string code, string owner, UsharpSeverity severity, string message, string parameters)
        => new(code, owner, severity, message, parameters);
}
