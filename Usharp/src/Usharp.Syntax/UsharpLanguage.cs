namespace Usharp.Syntax;

/// <summary>
/// Usharp 语言面常量（单一真源）：五前缀由本包自持（见 <see cref="UsharpPrefixes.Scope"/>，
/// 已注册到 <c>Plate.DslMethod.Parsing.DslPrefixRegistry</c>，<b>不写入框架核心表</b>），
/// 本类只登记「字段名 / 空间种类」等语言层词汇，避免在语法/语义两处各写一份字面量。
/// 前缀注册表是唯一权威（新增前缀 = 在 <see cref="UsharpPrefixes.Scope"/> 增条目，文法不变）。
/// </summary>
public static class UsharpLanguage
{
    /// <summary>空间声明前缀（坐标空间）。</summary>
    public const string SpacePrefix = "[Space]";

    /// <summary>矩阵声明前缀（空间上的一次变换）。</summary>
    public const string MatrixPrefix = "[Matrix]";

    /// <summary>流声明前缀（链 / 工作流）。</summary>
    public const string FlowPrefix = "[Flow]";

    /// <summary>
    /// 状态机声明前缀（类型级状态机定义：<c>[Machine] agent.conversation.turn: over=… | initial=… | terminal=…</c>）。
    /// <para>只承载类型级事实（状态/事件/迁移/步骤引用）；实例状态归状态内核，不进声明。</para>
    /// </summary>
    public const string MachinePrefix = "[Machine]";

    /// <summary><c>[Machine]</c> 头字段：初始态 / 终态集（版本复用 <see cref="FieldVersion"/>；空间绑定复用 <see cref="FieldOver"/>）。</summary>
    public const string FieldInitial = "initial";
    public const string FieldTerminal = "terminal";

    /// <summary><c>[Machine]</c> 迁移行首词（<c>transition from=… | event=… | to=… [| step=…]</c>）。</summary>
    public const string MachineRowMarker = "transition";

    /// <summary><c>[Machine]</c> 迁移行字段名（from/to/priority 复用既有字段；event/step/guard/internal 为本单元新增）。</summary>
    public const string FieldEvent = "event";
    public const string FieldStep = "step";
    public const string FieldTransitionGuard = "guard";
    public const string FieldInternal = "internal";

    /// <summary><c>[Machine]</c> 权威来源字段（<c>authority=declared|external</c>；缺省 declared）。</summary>
    public const string MachineFieldAuthority = "authority";

    /// <summary><c>[Machine]</c> 外部实现引用（<c>impl=</c>；authority=external 时必填）。</summary>
    public const string MachineFieldImpl = "impl";

    /// <summary>状态机权威闭集：declared=C# 声明拓扑；external=外部实现（本处只登记引用，禁复制拓扑）。</summary>
    public static readonly string[] MachineAuthorities = { "declared", "external" };

    // ---- 基础片段语言单元（[Fragment]；node/task/history/turn 的声明式片段）----

    /// <summary>
    /// 基础片段声明前缀（<c>[Fragment] frag.task.lifecycle: kind=task | in=a,b | out=c | machine=agent.task.lifecycle</c>）。
    /// <para>片段 = 可引用、可组合的最小声明单元；只承载类型级事实（端口/绑定），禁实例字段。</para>
    /// </summary>
    public const string FragmentPrefix = "[Fragment]";

    /// <summary>片段种类字段（<c>kind=node|task|history|turn</c>；闭集，越界闸A 红）。</summary>
    public const string FragmentFieldKind = "kind";

    /// <summary>片段绑定的状态机 id（<c>machine=</c>；须已声明 <c>[Machine]</c>）。</summary>
    public const string FragmentFieldMachine = "machine";

    /// <summary>片段绑定的效果原语（<c>effect=commit|transition|record</c>；对齐 IStateGateway 三原语）。</summary>
    public const string FragmentFieldEffect = "effect";

    /// <summary>片段读取面（<c>read=history|node|task|context</c>；空 = 不读）。</summary>
    public const string FragmentFieldRead = "read";

    /// <summary>片段写入面（<c>write=history.append|node.write|task.state</c>；空 = 不写）。</summary>
    public const string FragmentFieldWrite = "write";

    /// <summary>片段增益分量（<c>component=M|T|C</c>；闭集，声明面为归因唯一来源）。</summary>
    public const string FragmentFieldComponent = "component";

    /// <summary>片段期望数据增益（<c>expected=&lt;非负整数&gt;</c>；缺省 = 无承诺）。</summary>
    public const string FragmentFieldExpected = "expected";

    /// <summary>增益分量闭集（M=记忆/上下文，T=工具/外部调用，C=控制流）。</summary>
    public static readonly string[] FragmentComponents = { "M", "T", "C" };

    /// <summary>片段种类闭集（闸A 唯一判据）。</summary>
    public static readonly string[] FragmentKinds = { "node", "task", "history", "turn" };

    /// <summary>效果原语闭集（与 IStateGateway 三原语同词面：Commit / Transition / Record）。</summary>
    public static readonly string[] FragmentEffects = { "commit", "transition", "record" };

    /// <summary>引用声明前缀（带空间归属的引用）。</summary>
    public const string RefPrefix = "[Ref]";

    /// <summary>观测声明前缀（第五语言单元：作用域 / 实体 / 事件；子类由 <c>kind=</c> 区分）。</summary>
    public const string ObsPrefix = "[Obs]";

    /// <summary>键空间声明前缀（数据层之上的键声明面：族/模板/面/轴/端口/策略/回退链）。</summary>
    public const string KeySpacePrefix = "[KeySpace]";

    /// <summary>连接点命令声明前缀（action/op → channel/intent/handler/projector/ports + 键配方）。</summary>
    public const string CommandPrefix = "[Command]";

    /// <summary>读模型声明前缀（模型 id → 源键/版本源/投影器/参数名表；<c>[ReadModel]</c>）。</summary>
    public const string ReadModelPrefix = "[ReadModel]";

    // ---- 产品图声明语言单元（[Product] / [Face]）----
    // 产品 = 层内唯一键 + 角色 + 字段契约 + 幂等键（声明源 → DeclaredGraph）；
    // 面 = 产品可见性（owner/channel 肯定式白名单），是「哪些行出现在哪一面」的唯一声明点。

    /// <summary>产品声明前缀（<c>[Product]</c>：产品键 → 层/角色/入出字段/幂等键）。</summary>
    public const string ProductPrefix = "[Product]";

    /// <summary>面声明前缀（<c>[Face]</c>：面键 → 产品引用 + owner/channel 白名单）。</summary>
    public const string FacePrefix = "[Face]";

    /// <summary>产品所属层（<c>level=</c>；须为已声明 <c>[Space]</c> 的层 Id）。</summary>
    public const string ProductFieldLevel = "level";

    /// <summary>产品角色（<c>role=</c>：source / derive / view / entity …；开放受控词）。</summary>
    public const string ProductFieldRole = "role";

    /// <summary>产品入字段契约（<c>in=</c>：逗号分隔；source 角色可空）。</summary>
    public const string ProductFieldIn = "in";

    /// <summary>产品出字段契约（<c>out=</c>：逗号分隔；恒非空，对外承诺）。</summary>
    public const string ProductFieldOut = "out";

    /// <summary>产品幂等键表达式（<c>idempotency=</c>：结构事实；禁易变时间/序号分量）。</summary>
    public const string ProductFieldIdempotency = "idempotency";

    /// <summary>产品版本（<c>version=</c>：正整数，单调不减）。</summary>
    public const string ProductFieldVersion = "version";

    /// <summary>产品阶段（<c>stage=</c>；null = 未声明）。</summary>
    public const string ProductFieldStage = "stage";

    /// <summary>上游产品引用（<c>depends_on=</c>：逗号分隔）。</summary>
    public const string ProductFieldDependsOn = "depends_on";

    /// <summary>产品接受面（<c>accepts=</c>：<c>owner:…,channel:…</c> 形态；面可见性的声明来源）。</summary>
    public const string ProductFieldAccepts = "accepts";

    /// <summary>
    /// 产品派生绑定（<c>derive=</c>：对应 <c>[Derive]</c> 的声明 Id）。
    /// <para>声明面把「派生 Id ↔ 产品键」显式化：消费方按此建映射，禁在 C# 侧按命名约定拼产品键。</para>
    /// </summary>
    public const string ProductFieldDerive = "derive";

    /// <summary>
    /// 字段级血缘（<c>derives=</c>：<c>源字段-&gt;目标字段</c>，多项 <c>;</c> 分隔）。
    /// <para>语义：被声明产品的**单一上游**（<c>depends_on</c> 恰 1 项）哪些字段供给本产品的哪些出字段；
    /// 消费方据此生成 <c>data.derives</c> 边（键口径见 <c>TopologyLineageKeys</c>）。</para>
    /// </summary>
    public const string ProductFieldDerives = "derives";

    /// <summary>面引用的产品键（<c>product=</c>；须已声明 <c>[Product]</c>）。</summary>
    public const string FaceFieldProduct = "product";

    /// <summary>面允许的 owner 集（<c>owner=</c>：逗号分隔；空 = 不限）。</summary>
    public const string FaceFieldOwner = "owner";

    /// <summary>面允许的 channel 集（<c>channel=</c>：逗号分隔；空 = 不限）。</summary>
    public const string FaceFieldChannel = "channel";

    /// <summary>面渲染字段（<c>fields=</c>：产品出字段子集；空 = 全部出字段）。</summary>
    public const string FaceFieldFields = "fields";

    /// <summary>提示词段声明前缀（段键 → 组/序/适用性/需求量/别名/开关/字段名/字段类型；<c>[Segment]</c>）。</summary>
    public const string SegmentPrefix = "[Segment]";

    // ---- 键身份语义层（语义轴；与语法轴 family/surface 正交）----

    /// <summary>实体类型声明前缀（<c>[Entity]</c>：scope/container/cardinality/role/authority）。</summary>
    public const string EntityPrefix = "[Entity]";

    /// <summary>受控词表声明前缀（<c>[KeyLexicon]</c>：词表名 + 值列表）。</summary>
    public const string KeyLexiconPrefix = "[KeyLexicon]";

    /// <summary>终答形状契约前缀（<c>[AnswerShape]</c>）。</summary>
    public const string AnswerShapePrefix = "[AnswerShape]";

    /// <summary>窗口形状契约前缀（<c>[WindowShape]</c>）。</summary>
    public const string WindowShapePrefix = "[WindowShape]";

    /// <summary>键写侧策略前缀（<c>[KeyPolicy]</c>：基数/终结/唯一写者/不可判处置）。</summary>
    public const string KeyPolicyPrefix = "[KeyPolicy]";

    /// <summary>键跨域映射前缀（<c>[KeyBridge]</c>：语义 → 语义，不含语法形）。</summary>
    public const string KeyBridgePrefix = "[KeyBridge]";

    // ---- 关系声明语言单元（[Relation] / [Invariant] / [Derive]）----
    // 唯一声明面：关系操作（写哪种边）/ 关系不变量 / 派生成员集；编译为 relation.plan.generated.json。

    /// <summary>关系操作声明前缀（<c>[Relation]</c>：operation → edge/src/tgt/flow/namespace）。</summary>
    public const string RelationPrefix = "[Relation]";

    /// <summary>关系不变量声明前缀（<c>[Invariant]</c>：单父 / 无环 / M:N / 端点存在）。</summary>
    public const string InvariantPrefix = "[Invariant]";

    /// <summary>派生成员集声明前缀（<c>[Derive]</c>：from → via 有序边链 → to）。</summary>
    public const string DerivePrefix = "[Derive]";

    // ---- 挂载绑定语言单元（[Mount]）----

    /// <summary>挂载绑定声明前缀（<c>[Mount]</c>：MountId → relation + trigger/stage/…）。</summary>
    public const string MountPrefix = "[Mount]";

    /// <summary>绑定的关系操作 id（<c>relation=</c>；必须已在 <c>[Relation]</c> 声明）。</summary>
    public const string FieldRelation = "relation";

    /// <summary>触发事件 id 集（<c>trigger=</c>：逗号分隔；事件须为 <c>[Obs] kind=event</c> 或内置触发）。</summary>
    public const string FieldTrigger = "trigger";

    /// <summary>触发阶段类（<c>stage=live|provision|settle|explicit|rebuild</c>）。</summary>
    public const string FieldStage = "stage";

    /// <summary>批内去重口径（<c>coalesce=edge|none</c>）。</summary>
    public const string FieldCoalesce = "coalesce";

    /// <summary>失败姿态（<c>posture=require|best-effort|reduced</c>）。</summary>
    public const string FieldPosture = "posture";

    /// <summary>读投影 id（<c>projection=</c>，可空）。</summary>
    public const string FieldProjection = "projection";

    // 字段名（复用既有：edge/src/tgt/flow/kind/scope/emit/from/to/order；不造别名）

    /// <summary>写边作用域轴（<c>namespace=</c>：键空间轴名 / <c>workflow_id</c> / <c>none</c>）。</summary>
    public const string FieldNamespace = "namespace";

    /// <summary>写前端点存在性探针范围（<c>exists=src|tgt|src,tgt|none</c>）。</summary>
    public const string FieldExists = "exists";

    /// <summary>重复边处置（<c>duplicate=keep|replace|reject</c>）。</summary>
    public const string FieldDuplicate = "duplicate";

    /// <summary>端点缺失处置（<c>on_missing=reject|report</c>）。</summary>
    public const string FieldOnMissing = "on_missing";

    /// <summary>目标基数（<c>arity=one|many</c>）。</summary>
    public const string FieldArity = "arity";

    /// <summary>不变量违反处置（<c>on_violation=reject|report</c>）。</summary>
    public const string FieldOnViolation = "on_violation";

    /// <summary>派生路径（<c>via=</c>：有序边类型链，逗号分隔）。</summary>
    public const string FieldVia = "via";

    /// <summary>派生运算（<c>op=chain</c>；当前仅 chain）。</summary>
    public const string FieldOp = "op";

    /// <summary>派生结果归一（<c>normalize=node-key|identity|none</c>）。</summary>
    public const string FieldNormalize = "normalize";

    /// <summary>派生空因词（<c>empty=</c>：逗号分隔；禁静默空集）。</summary>
    public const string FieldEmpty = "empty";

    /// <summary>不填 Location 的命名空间取值。</summary>
    public const string RelationNamespaceNone = "none";

    /// <summary>按 workflow 作用域解析 Location 的命名空间取值。</summary>
    public const string RelationNamespaceWorkflow = "workflow_id";

    /// <summary>存在性探针范围取值（<c>exists=</c>；<c>src,tgt</c> 为默认）。</summary>
    public const string RelationExistsSource = "src";
    public const string RelationExistsTarget = "tgt";

    /// <summary>目标基数取值。</summary>
    public const string RelationArityOne = "one";
    public const string RelationArityMany = "many";

    /// <summary>重复边处置受控词表。</summary>
    public static readonly string[] RelationDuplicateModes = { "keep", "replace", "reject" };

    /// <summary>端点缺失处置受控词表。</summary>
    public static readonly string[] RelationOnMissingModes = { "reject", "report" };

    /// <summary>目标基数受控词表。</summary>
    public static readonly string[] RelationArities = { RelationArityOne, RelationArityMany };

    /// <summary>写意图取值。</summary>
    public const string RelationIntentEnsure = "ensure";
    public const string RelationIntentRemove = "remove";

    /// <summary>维护意图（一次性 admin 回填；禁启动期自动执行）。</summary>
    public const string RelationIntentRepair = "repair";

    /// <summary>写意图受控词表。</summary>
    public static readonly string[] RelationIntents = { RelationIntentEnsure, RelationIntentRemove, RelationIntentRepair };

    /// <summary>关系不变量种类受控词表。</summary>
    public static readonly string[] InvariantKinds =
        { "target_single_parent", "source_single_target", "acyclic", "many_to_many", "target_exists" };

    /// <summary>不变量违反处置受控词表。</summary>
    public static readonly string[] InvariantOnViolations = { "reject", "report" };

    /// <summary>写前守卫谓词字段（<c>guard.pre=</c>；逗号分隔，合取）。</summary>
    public const string FieldGuardPre = "guard.pre";

    /// <summary>写后守卫谓词字段（<c>guard.post=</c>；逗号分隔，合取）。</summary>
    public const string FieldGuardPost = "guard.post";

    /// <summary>守卫姿态受控词表（与 [Mount] 的 posture 同词表，语义不同：守卫姿态只影响阻断）。</summary>
    public static readonly string[] GuardPostures = { "require", "reduced", "best-effort" };

    /// <summary>派生运算受控词（当前仅 chain）。</summary>
    public const string DeriveOpChain = "chain";
    public static readonly string[] DeriveOps = { DeriveOpChain };

    /// <summary>派生归一受控词表。</summary>
    public static readonly string[] DeriveNormalizes = { "node-key", "identity", "none" };

    /// <summary>派生排序受控词表。</summary>
    public static readonly string[] DeriveOrders = { "key-ordinal", "edge-order", "none" };

    /// <summary>关系编排唯一执行体函数名（<c>fn=relation_apply</c>；闸A R4 判据）。</summary>
    public const string RelationApplyFunction = "relation_apply";

    /// <summary>读模型源键字段（<c>source=</c>：<c>Slot.&lt;HostPort&gt;</c> / <c>Service.&lt;TypeName&gt;</c>，逗号或 <c>+</c> 分隔）。</summary>
    public const string ReadModelFieldSource = "source";

    /// <summary>读模型版本源字段（<c>version=</c>：None|Ttl|Event|GraphMembership|Declared）。</summary>
    public const string ReadModelFieldVersion = "version";

    /// <summary>读模型缓存存活期字段（<c>ttl=</c>；仅 Ttl 模式必填）。</summary>
    public const string ReadModelFieldTtl = "ttl";

    /// <summary>读模型投影器名（<c>projector=</c>；每名恰一实现）。</summary>
    public const string ReadModelFieldProjector = "projector";

    /// <summary>读模型允许的读参数名（<c>args=</c>；缺省空 = 无参）。</summary>
    public const string ReadModelFieldArgs = "args";

    /// <summary>读模型字段面（<c>fields=</c>：引用 <c>[Segment]</c> 段键表；生成物发射解析后的字段表）。</summary>
    public const string ReadModelFieldFields = "fields";

    // ---- 提示词段声明字段（[Segment]；与 [ReadModel] 同层，消费方 = 段注册 / 读模型字段表）----

    /// <summary>段所属投喂组（<c>group=</c>；兼容旧写法 <c>target=</c>）。</summary>
    public const string SegmentFieldGroup = "group";

    /// <summary>段投喂组兼容键（<c>target=</c>）。</summary>
    public const string SegmentFieldTarget = "target";

    /// <summary>段序（<c>order=</c>；与 CacheBand 同源）。</summary>
    public const string SegmentFieldOrder = "order";

    /// <summary>段序兼容键（<c>band=</c>）。</summary>
    public const string SegmentFieldBand = "band";

    /// <summary>适用性（<c>when=always|continue|replan</c>）。</summary>
    public const string SegmentFieldWhen = "when";

    /// <summary>需求量（<c>requirement=required|optional</c>）。</summary>
    public const string SegmentFieldRequirement = "requirement";

    /// <summary>可空位（<c>allow_empty=on|off</c>）。</summary>
    public const string SegmentFieldAllowEmpty = "allow_empty";

    /// <summary>兼容来源键表（<c>aliases=a,b</c>；顺序即优先级）。</summary>
    public const string SegmentFieldAliases = "aliases";

    /// <summary>档案开关名（<c>toggle=…</c>）。</summary>
    public const string SegmentFieldToggle = "toggle";

    /// <summary>段提供方（<c>provider=…</c>）。</summary>
    public const string SegmentFieldProvider = "provider";

    /// <summary>分段族展开标记（<c>expand=band</c>）。</summary>
    public const string SegmentFieldExpand = "expand";

    /// <summary>分段族展开取值（<c>expand=band</c> 的 <c>band</c>）。</summary>
    public const string SegmentExpandBands = "band";

    /// <summary>该段在 DTO 中的字段名（<c>field=</c>；唯一，重复 ⇒ 闸A 红）。</summary>
    public const string SegmentFieldField = "field";

    /// <summary>该段字段类型（<c>type=</c>；受控词表见 <see cref="SegmentTypes"/>）。</summary>
    public const string SegmentFieldType = "type";

    /// <summary>段字段类型受控词表（越界 ⇒ 闸A 红）。</summary>
    public static readonly string[] SegmentTypes = { "text", "texts", "bands", "bool", "int" };

    /// <summary>表结构声明前缀（数据层：让数据库表由声明派生；<c>[Table]</c>）。</summary>
    public const string TablePrefix = "[Table]";

    /// <summary>表命名空间声明前缀（数据层：族 → 物理名前缀的唯一派生面；<c>[NameSpace]</c>）。</summary>
    public const string NameSpacePrefix = "[NameSpace]";

    /// <summary>命名空间前缀字段（<c>prefix=ur_</c>；缺省/空 = 不加前缀）。</summary>
    public const string FieldPrefix = "prefix";

    /// <summary>表归属命名空间字段（<c>ns=core</c>；缺省 = 未归属，门禁判红）。</summary>
    public const string FieldTableNamespace = "ns";

    /// <summary>表采集策略字段（<c>capture=full|probe|off</c>；门禁要求每表显式声明）。</summary>
    public const string FieldCapture = "capture";

    /// <summary>采集策略受控词：整行账 + 内容捕获。</summary>
    public const string CaptureFull = "full";

    /// <summary>采集策略受控词：只做行形状探针（不写行级主账）。</summary>
    public const string CaptureProbe = "probe";

    /// <summary>采集策略受控词：显式排除（不捕获、不记覆盖缺口）。</summary>
    public const string CaptureOff = "off";

    /// <summary>采集策略受控词表（闸A / 门禁唯一判据）。</summary>
    public static readonly string[] CaptureKinds = { CaptureFull, CaptureProbe, CaptureOff };

    /// <summary>非 SQLite 集合形态（<c>kind=litedb</c>；行形状目录按本字段排除）。</summary>
    public const string KindLiteDb = "litedb";

    /// <summary>记录载荷声明前缀（数据层：行/文档的 USharp 化载体；<c>[Record]</c>）。</summary>
    public const string RecordPrefix = "[Record]";

    /// <summary>配置声明前缀（配置面：让配置项由声明派生；<c>[Config]</c>）。</summary>
    public const string ConfigPrefix = "[Config]";

    /// <summary>规则声明前缀（规则面：条件 → 动作；<c>[Rule]</c>）。</summary>
    public const string RulePrefix = "[Rule]";

    /// <summary>成员级声明前缀（<c>[Const]</c>：C# 类型成员名 + 值 + 类型身份；生成同名 <c>partial</c> 成员）。</summary>
    public const string ConstPrefix = "[Const]";

    /// <summary><c>[Const]</c> 类型种类字段（<c>kind=class|record|struct</c>；缺省 <c>class</c>）。</summary>
    public const string ConstFieldKind = "kind";

    /// <summary><c>[Const]</c> 类型修饰字段（<c>modifier=static|sealed|abstract|plain</c>）。</summary>
    public const string ConstFieldModifier = "modifier";

    /// <summary><c>[Const]</c> 成员值类型字段（<c>valueType=string|int</c>；缺省 <c>string</c>）。</summary>
    public const string ConstFieldValueType = "valueType";

    /// <summary><c>[Const]</c> 类型种类受控词（<c>interface</c> 明确拒绝：C# 接口不能有 const）。</summary>
    public static readonly string[] ConstKinds = { "class", "record", "struct" };

    /// <summary><c>[Const]</c> 修饰受控词（<c>static record</c> 不存在 ⇒ 组合判据见闸A）。</summary>
    public static readonly string[] ConstModifiers = { "static", "sealed", "abstract", "plain" };

    /// <summary><c>[Const]</c> 成员值类型受控词（成员值表达式白名单见闸A）。</summary>
    public static readonly string[] ConstValueTypes = { "string", "int" };

    // ---- LLM 判定契约语言单元（[LLMDecl]；判定时机/契约/输出→动作解析外置；LLM 推理不进声明语言）----

    /// <summary>LLM 判定契约声明前缀（<c>[LLMDecl]</c>）：描述一个 LLM 判定点的形状与契约。</summary>
    public const string LlmDeclPrefix = "[LLMDecl]";

    /// <summary>契约归属空间字段（<c>over=</c>：I/O 词元空间 id）。</summary>
    public const string LlmFieldOver = "over";

    /// <summary>系统提示词正文文件字段（<c>system_body=</c>：相对声明文件的 .md 路径；正文外置，不入声明）。</summary>
    public const string LlmFieldSystemBody = "system_body";

    /// <summary>用户提示词正文文件字段（<c>user_body=</c>：相对声明文件的 .md 路径；占位符 <c>{字段}</c>）。</summary>
    public const string LlmFieldUserBody = "user_body";

    /// <summary>输入字段集字段（<c>input=</c>：逗号列表，对应空间 I 区词元）。</summary>
    public const string LlmFieldInput = "input";

    /// <summary>输出契约字段（<c>output=</c>：<c>&lt;根&gt;|&lt;字段&gt;… -&gt; &lt;类型&gt;</c>，对应空间 O 区词元）。</summary>
    public const string LlmFieldOutput = "output";

    /// <summary>采样温度字段（<c>temp=</c>）。</summary>
    public const string LlmFieldTemp = "temp";

    /// <summary>候选上限字段（<c>max_candidates=</c>；防提示词无界）。</summary>
    public const string LlmFieldMaxCandidates = "max_candidates";

    // ---- 配置/规则语言单元字段名（[Config]/[Rule]）----
    // 单源：禁在声明类/装载器各写一份字面量。`scope` 复用 <see cref="FieldScope"/>（不造别名）。

    /// <summary>配置叶值字段（<c>value=</c>）。</summary>
    public const string FieldValue = "value";

    /// <summary>配置节/规则集引用字段（<c>rules=</c>）。</summary>
    public const string FieldRules = "rules";

    /// <summary>规则名 / 具名键字段（<c>name=</c>）。</summary>
    public const string FieldName = "name";

    /// <summary>规则条件字段（<c>condition=</c>）。</summary>
    public const string FieldCondition = "condition";

    /// <summary>规则动作字段（<c>action=</c>）。</summary>
    public const string FieldAction = "action";

    /// <summary>规则理由字段（<c>reason=</c>）。</summary>
    public const string FieldReason = "reason";

    /// <summary>规则启用位字段（<c>enabled=</c>）。</summary>
    public const string FieldEnabled = "enabled";

    /// <summary>规则子树根词：<c>require</c>（治理谓词树；<c>when</c>/<c>then</c> 复用 <see cref="FieldWhen"/>/<see cref="FieldThen"/>）。</summary>
    public const string FieldRequire = "require";

    /// <summary>规则续跑提示字段（<c>next_prompt_hint=</c>；循环规则集 <c>RuleSet</c> 用）。</summary>
    public const string FieldNextPromptHint = "next_prompt_hint";

    // ---- 数据层字段名（[Table]/[Record]）----

    /// <summary>表/记录所属容器（<c>container=</c>：nodes/tasks/resources/endpoints/events）。</summary>
    public const string FieldContainer = "container";

    /// <summary>表主键列名（<c>key=</c>；表声明头 / 记录声明头共用）。</summary>
    public const string FieldTable = "table";

    /// <summary>索引列集（<c>index=(a,b)</c>；表声明头）。</summary>
    public const string FieldIndex = "index";

    /// <summary>表列类型受控词（数据层值域）。</summary>
    public static readonly string[] ColumnTypes =
        { "string", "int", "decimal", "bool", "record", "list", "bytes" };

    /// <summary>表列标志受控词（数据层标声明；无 DDL 实现的标志不入词表，避免「可写但无效果」的假声明）。</summary>
    public static readonly string[] ColumnFlags =
        { "auto", "unique", "source", "blob" };


    /// <summary>分支声明前缀（R3 声明式控制流：判定键 → then/else 激活/抑制）。</summary>
    public const string BranchPrefix = "[Branch]";

    /// <summary>多路分派声明前缀（R3：选择键取值 → 路由目标）。</summary>
    public const string SwitchPrefix = "[Switch]";

    /// <summary>调用声明前缀（R3：承载节点 → 子流调用）。</summary>
    public const string CallPrefix = "[Call]";

    /// <summary>区域声明前缀（R3+：父层单节点 + 子计划迭代 → 电路子电路/区域）。</summary>
    public const string RegionPrefix = "[Region]";

    /// <summary>受控边声明前缀（R3+：<c>judge</c> 判真后 <c>from → to</c> 边才激活）。</summary>
    public const string WhenPrefix = "[When]";

    /// <summary>受护作用域声明前缀（R3+：作用域内节点失败 → 吞并继续）。</summary>
    public const string GuardPrefix = "[Guard]";

    /// <summary>域定义声明前缀（节点域定义面：identity / placements / selections / retentions）。</summary>
    public const string DomainPrefix = "[Domain]";

    /// <summary>聚拢声明前缀（收集端口：族 → kind 集 + kind 塑形词表；U2）。</summary>
    public const string GatherPrefix = "[Gather]";

    /// <summary>聚拢声明续行首词（<c>[Gather]</c>）：判别字段 / 二级分组字段 / 族声明 / 塑形声明。</summary>
    public const string MarkerKindField = "kind-field";
    public const string MarkerGroupBy = "group-by";
    public const string MarkerFamily = "family";
    public const string MarkerShaping = "shaping";

    /// <summary>
    /// 聚拢声明续行首词（<c>[Gather]</c> 的读轴段）：键集取得方式与归一/排序/空因的受控词。
    /// <para>读轴是**数据**（声明一行），不是 C# 分支；未声明 ⇒ 走既有容器轴默认（零回归）。</para>
    /// </summary>
    public const string MarkerReadScope = "read-scope";
    public const string MarkerReadSource = "read-source";
    public const string MarkerReadEdge = "read-edge";
    public const string MarkerReadNormalize = "read-normalize";
    public const string MarkerReadOrder = "read-order";
    public const string MarkerReadEmpty = "read-empty";

    /// <summary>
    /// 聚拢声明续行首词（<c>[Gather]</c> 的**读适配器段**）：适配器种类 / 键族 / 读选择 / 读域。
    /// <para>适配器构造是**数据**（声明一行），装配层只按词解析工厂；未声明 ⇒ 通用域读适配器（零回归）。</para>
    /// </summary>
    public const string MarkerReadAdapter = "read-adapter";
    public const string MarkerReadKeyFamily = "read-key-family";
    public const string MarkerReadSelection = "read-selection";
    public const string MarkerReadDomain = "read-domain";

    /// <summary>读适配器受控词（闭集；闸A 唯一判据）。</summary>
    public static readonly string[] ReadAdapters = { "domain-node", "stream-frame", "observability", "store", "db-root", "composite", "archive", "run-state" };

    /// <summary>帧级键族受控词（闭集；仅 <c>stream-frame</c> 使用）。</summary>
    public static readonly string[] ReadKeyFamilies = { "process", "message-stream", "segment-stream", "session-view" };

    /// <summary>
    /// 聚拢声明续行首词（<c>[Gather]</c> 的**投影段**）：折叠身份键 / 折叠策略 / 窗口上限。
    /// <para>投影段是**数据**（声明一行），表达「同一事实只占一行」与「单页上限」；未声明 ⇒ 不折叠不分页（零回归）。</para>
    /// </summary>
    public const string MarkerIdentity = "identity";
    public const string MarkerCollapse = "collapse";
    public const string MarkerWindow = "window";

    /// <summary>投影段受控词（折叠策略取值域；闸A 唯一判据）。</summary>
    public static readonly string[] CollapseModes = { "none", "first", "last", "count" };

    /// <summary>
    /// 聚拢声明续行首词（<c>[Gather]</c> 的**呈现身份段**）：读哪些帧 / 终答身份策略 / 附加气泡锚点。
    /// <para>
    /// 呈现身份是**数据**（声明一行）：渲染层不得再按位置（本轮最后一条）或 role+kind 写死判定；
    /// 未声明 ⇒ 消费方按缺省（零回归）。
    /// </para>
    /// </summary>
    public const string MarkerFrameSelection = "frame-selection";
    public const string MarkerTerminalPromotion = "terminal-promotion";
    public const string MarkerBubbleAnchor = "bubble-anchor";

    /// <summary>终答身份策略受控词（闸A 唯一判据；词→枚举映射单源 = <c>TerminalPromotionWords</c>）。</summary>
    public static readonly string[] TerminalPromotions = { "none", "last-trace-in-round", "entity-only" };

    /// <summary>塑形字段名：呈现类（<c>presentation=</c>；受控词由宿主声明，选择表达式消费）。</summary>
    public const string FieldPresentation = "presentation";

    /// <summary>读轴受控词（scope / source / normalize / order / empty 的取值域；闸A 唯一判据）。</summary>
    public static readonly string[] ReadScopes = { "task", "history", "node", "container", "full" };
    public static readonly string[] ReadSources = { "edge", "container", "key-prefix", "full" };
    public static readonly string[] ReadNormalizes = { "nodeEndpoint" };
    public static readonly string[] ReadOrders = { "nodeKeyOrdinal" };
    public static readonly string[] ReadEmptyReasons =
        { "no-binding", "source-unavailable", "foreign-namespace", "unparsable-key", "empty-key", "edge-target-missing" };

    /// <summary>塑形字段名（<c>shaping</c> 行内 <c>k=v</c>；与 JSON 键名同形）。</summary>
    public const string FieldFamily = "family";
    public const string FieldTitleKey = "titleKey";
    public const string FieldSummary = "summary";
    public const string FieldBadge = "badge";
    public const string FieldTimeKey = "timeKey";
    public const string FieldShaped = "shaped";

    /// <summary>域定义面取用语义词表子块名（U3）：<c>marks</c>（名→序值）/ <c>origins</c>（受控词集）。</summary>
    public const string FieldMarks = "marks";
    public const string FieldOrigins = "origins";

    /// <summary>域定义面通用标签框架子块名：<c>tags</c>（轴级词表：<c>axis.token = 位值</c>）/ <c>behaviors</c>（行为名 → 触发表达式）。</summary>
    public const string FieldTags = "tags";
    public const string FieldBehaviors = "behaviors";

    /// <summary>
    /// 流↔聚拢视图绑定（<c>[Flow] X: … | view=&lt;viewKey&gt;</c>）：该流的上下文由哪个聚拢视图提供
    /// （一个流至多一个；缺省 = 未绑定，运行期不取视图数据）。
    /// </summary>
    public const string FieldView = "view";

    /// <summary>控制流声明字段名（R3，<c>[Branch]/[Switch]/[Call]</c> 共用）：所属流 / 承载节点 / 判定键 / 选择键 / 目标。</summary>
    public const string FieldFlow = "flow";
    public const string FieldNode = "node";
    public const string FieldJudge = "judge";
    public const string FieldSelector = "selector";
    public const string FieldThen = "then";
    public const string FieldElse = "else";

    /// <summary>控制流声明字段名（R3）：路由集 / 默认目标 / 被调 Kind / 子流号 / 入映射 / 出映射。</summary>
    public const string FieldRoutes = "routes";
    public const string FieldDefault = "default";
    public const string FieldCallee = "callee";
    public const string FieldChildFlow = "child";
    public const string FieldInBindings = "in";
    public const string FieldOutBindings = "out";

    /// <summary>区域声明字段名（R3+，<c>[Region]</c>）：子流 / 迭代方式 / 迭代上限（判定端口复用 <see cref="FieldJudge"/>）。</summary>
    public const string FieldIteration = "iter";
    public const string FieldMaxIterations = "max";

    /// <summary>受控边字段名（R3+，<c>[When]</c>）：前驱 / 后继 / 判定键（<c>from=</c>/<c>to=</c>/<c>judge=</c>）。</summary>
    public const string FieldFrom = "from";
    public const string FieldTo = "to";

    /// <summary>受护作用域字段名（R3+，<c>[Guard]</c>）：受护节点集（<c>nodes=a;b;c</c>）。</summary>
    public const string FieldNodes = "nodes";

    /// <summary>区域迭代方式取值：<c>iter=once|while_true|until_true</c>（对齐引擎 <c>RegionIterationPlan</c>）。</summary>
    public const string IterationOnce = "once";
    public const string IterationWhileTrue = "while_true";
    public const string IterationUntilTrue = "until_true";

    /// <summary>观测声明子类取值：<c>kind=file|scope|entity|event</c>。</summary>
    public const string KindFile = "file";
    public const string KindScope = "scope";
    public const string KindEntity = "entity";
    public const string KindEvent = "event";

    /// <summary>[Obs] 字段名：父作用域 / 所属作用域 / 实体类型 / 必填字段 / 度量键 / 枚举域 / 版本。</summary>
    public const string FieldParent = "parent";
    public const string FieldScope = "scope";
    public const string FieldEntity = "entity";
    public const string FieldRequired = "required";
    public const string FieldFields = "fields";
    public const string FieldMetrics = "metrics";
    public const string FieldEnum = "enum";
    public const string FieldVersion = "version";

    /// <summary>[Flow] 步骤行的发射绑定字段（<c>step &lt;key&gt; emit=k1,k2</c>）。</summary>
    public const string FieldEmit = "emit";

    /// <summary><c>enum=</c> 多字段分段符（<c>|</c> 与 <c>,</c> 已被字段/列表占用）。</summary>
    public const char EnumFieldSeparator = ';';

    /// <summary>空间种类字段名（<c>kind=keys|values</c>）。</summary>
    public const string FieldKind = "kind";

    /// <summary>矩阵/流绑定空间字段名（<c>over=&lt;SpaceId&gt;</c>）。</summary>
    public const string FieldOver = "over";

    /// <summary>
    /// 子空间划分字段（<c>contains=&lt;ParentSpaceId&gt;:&lt;EdgeType&gt;</c>；多父层以 <c>;</c> 分段）——
    /// 本空间是父空间的**坐标子集**（垂直轴的划分归属，见设计方案 §3.1）。
    /// 方向 = 子声明父（与内核 <c>HierarchyContainment</c> 的父子方向一致，避免反向推导双实现）。
    /// </summary>
    public const string FieldContains = "contains";

    /// <summary>
    /// 层处理器绑定字段（<c>process=&lt;ProcessId&gt;</c>；<c>[Matrix]</c>/<c>[Flow]</c> 共用）——
    /// 「小矩阵 = 该层的处理代数」（喂 <c>HierarchyLevelSpec.ProcessId</c>，见设计方案 §3.1）。
    /// 一层恰一个声明者（多者 → US1011）。
    /// </summary>
    public const string FieldProcess = "process";

    /// <summary>
    /// 处理编排字段（<c>order=</c> / <c>stop=</c> / <c>budget=</c>；<c>[Flow]</c> 专属）——
    /// 喂内核 <c>HierarchyProcessPlan</c>（方向 / 展开止层 / 预算）。
    /// </summary>
    public const string FieldOrder = "order";
    public const string FieldStop = "stop";
    public const string FieldBudget = "budget";

    /// <summary>遍历方向取值（<c>order=</c>；书写面 = 内核 <c>HierarchyTraversalOrder</c> 的合法值域）。</summary>
    public const string OrderBottomUp = "bottom_up";
    public const string OrderTopDown = "top_down";

    /// <summary>
    /// 链间连接字段（<c>connects=&lt;上游流号&gt;:&lt;连接边类型&gt;</c>；多上游以 <c>;</c> 分段）——
    /// **方向即语义**（上游在前）；补齐「块间连接」既有能力的前端声明面（连接算法仍归 WorkFlowMethod）。
    /// </summary>
    public const string FieldConnects = "connects";

    /// <summary>引用字段：所属空间 / 坐标键 / 源 / 目标 / 意图 / 边类型。</summary>
    public const string FieldSpace = "space";
    public const string FieldKey = "key";
    public const string FieldSrc = "src";
    public const string FieldTgt = "tgt";
    public const string FieldIntent = "intent";
    public const string FieldEdge = "edge";

    /// <summary>
    /// <c>[Domain]</c> 字段名（节点域定义面）：身份模板 / 上下文坐标 / 序数坐标 / 位置块 / 选择词表 / 保留词表——
    /// 语言面字段名单源（禁在解析/发射各写一份字面量）。
    /// </summary>
    public const string FieldIdentity = "identity";
    public const string FieldContext = "context";
    public const string FieldSequence = "sequence";
    public const string FieldPlacements = "placements";
    public const string FieldSelections = "selections";
    public const string FieldRetentions = "retentions";

    /// <summary>
    /// <c>placement</c> 项字段名（位置块内逐条声明）：id / level / carrier / key / form / retention / selection / writer / state。
    /// <c>key</c> 复用 <see cref="FieldKey"/>（同一键字段名，禁造别名）。
    /// </summary>
    public const string FieldId = "id";
    public const string FieldLevel = "level";
    public const string FieldCarrier = "carrier";
    public const string FieldForm = "form";
    public const string FieldRetention = "retention";
    public const string FieldSelection = "selection";
    public const string FieldWriter = "writer";
    public const string FieldState = "state";

    /// <summary><c>[Edge]</c> 声明的 UR 词汇表显式映射字段（<c>ur=Dependency</c>）——语言面字段名单源。</summary>
    public const string FieldUr = "ur";

    /// <summary>[Flow] 成功准则字段（<c>success=decision|run_to_end</c>；缺省 decision，对齐既有骨架契约口径）。</summary>
    public const string FieldSuccess = "success";

    /// <summary>[Flow] 必填提示词端口（<c>required_prompt_ports=system,l1,l2</c>；缺省 = 不覆盖执行体底线）。</summary>
    public const string FieldRequiredPromptPorts = "required_prompt_ports";

    /// <summary><c>[Node]</c> 必填端口（<c>required=system,l1</c>）：绑定前须实际注入（机读步骤契约）。</summary>
    public const string FieldRequiredPorts = "required";

    /// <summary><c>[Node]</c> 结果适配器名（<c>result_adapter=return-spec</c>）：函数返回值 → 归一结果。</summary>
    public const string FieldResultAdapter = "result_adapter";

    /// <summary><c>[Node]</c> 决策适配器名（<c>decision_adapter=rule-decision</c>）：域决策词 → stop/continue/error。</summary>
    public const string FieldDecisionAdapter = "decision_adapter";

    /// <summary><c>[Node]</c> 错误映射（<c>error_map=key=code,…</c>）：函数错误键 → 框架错误码。</summary>
    public const string FieldErrorMap = "error_map";

    /// <summary>流步骤行的行首标记（<c>step &lt;key&gt;</c> / <c>step: &lt;key&gt;</c> / <c>step=&lt;key&gt;</c>）。</summary>
    public const string StepMarker = "step";

    /// <summary>
    /// 步骤行是否带 <c>step</c> 标记：标记后须跟分隔符（<c>:</c> / <c>=</c> / 空白），或整行即标记。
    /// 用于防止裸键名（<c>steps</c> / <c>step2</c> / <c>step_count</c>）被误剥前缀而静默改写成另一坐标。
    /// </summary>
    public static bool HasStepMarker(string text)
        => UsharpLineReader.HasMarkerBoundary(text, StepMarker, wholeLineMatches: true, allowed: ":=");

    /// <summary>子流引用标记（<c>step cline_execute ~ session-cline</c>）——工作流连接链的唯一语法。</summary>
    public const char SubFlowMarker = '~';

    /// <summary>键型空间（坐标无值域，不可比较）。</summary>
    public const string KindKeys = "keys";

    /// <summary>值型空间（坐标有值域：flag / ordinal / numeric）。</summary>
    public const string KindValues = "values";

    /// <summary>值型空间的合法值类（Usharp 语言层词汇；数值语义由 BasicMethod.Declarative.Spec.ParameterKind 承担）。</summary>
    public const string KindFlag = "flag";
    public const string KindOrdinal = "ordinal";
    public const string KindNumeric = "numeric";

    /// <summary>合法值类集合（单源：矩阵侧映射表 <c>UsharpValueKindMap</c> 由其派生）。</summary>
    public static readonly string[] ValueKinds = { KindFlag, KindOrdinal, KindNumeric };

    /// <summary>
    /// 第三空间种类：词元空间（<c>kind=terms</c>）—— 坐标带**词元集**（命名枚举，不可量化、不可比较），
    /// 与值型空间的「值域」互斥。书写面 = <c>&lt;轴&gt; | zone=&lt;象限&gt; | terms=&lt;t1&gt;,&lt;t2&gt;</c>；
    /// 装配产物 = 判据读法（<c>DecisionGraph</c>），非值域矩阵（见 E1 施工计划 §2/§4）。
    /// </summary>
    public const string KindTerms = "terms";

    /// <summary>
    /// 空间种类取值集合（**单源**）：<c>[Space] kind=</c> 的合法性判据（<c>US0006</c>）与书写模板由此派生，
    /// 禁在注册表/语法/发射各写一份取值域。
    /// </summary>
    public static readonly string[] SpaceKinds = { KindKeys, KindValues, KindTerms };

    /// <summary><c>[Space] kind=terms</c> 词元行字段名：象限归属 / 词元集。</summary>
    public const string FieldZone = "zone";
    public const string FieldTerms = "terms";

    /// <summary>
    /// <c>[Flow]</c> 外部入参面（<c>input=a,b</c>）：流程输入契约的**唯一声明位置**。
    /// <para>
    /// 为什么必须有：流程内节点的 inport 有三个合法来源（同流上游 outport / 端口词表 / 外部入参），
    /// 前两者可静态推导，第三者此前**无处声明** —— 只能靠运行时「少传一个键」发现。
    /// 本字段把第三者的真源收进声明面；与 <see cref="FieldOutput"/>（<c>[Matrix]</c> 判据读法）同名不同义，
    /// 故另立常量，禁一词双义。
    /// </para>
    /// </summary>
    public const string FieldFlowInput = "input";

    /// <summary><c>[Flow]</c> 外部出参面（<c>output=x,y</c>）：供上层流程或调用方取的键（子流并入上游产出面的依据）。</summary>
    public const string FieldFlowOutput = "output";

    /// <summary><c>[Matrix]</c> 判据读法的层 / 规则字段名（E1）。</summary>
    public const string FieldOutput = "output";
    public const string FieldAbsorb = "absorb";

    /// <summary><c>[Matrix]</c> 判据读法的规则字段名：面内优先级 / 必需词元集 / 产出标签（E1）。</summary>
    public const string FieldPriority = "priority";
    public const string FieldWhen = "when";
    public const string FieldLabel = "label";

    /// <summary><c>[Matrix]</c> 判据读法的续行首词（层 / 规则 / 复合特征）。</summary>
    public const string RowLayerMarker = "layer";
    public const string RowRuleMarker = "rule";
    public const string RowCrossMarker = "cross";

    /// <summary>词元引用 <c>&lt;轴&gt;.&lt;词元&gt;</c> 的分隔符（禁用 <c>-</c>，坐标名文法见 <see cref="UsharpIdentifier"/>）。</summary>
    public const char TermSeparator = '.';

    /// <summary>判据读法续行首词集合（<see cref="TryReadRowMarker"/> 的判据源；声明序）。</summary>
    public static readonly string[] RowMarkers = { RowLayerMarker, RowRuleMarker, RowCrossMarker };

    /// <summary>
    /// 续行首词判据（<c>layer</c>/<c>rule</c>/<c>cross</c>）：首词后须跟分隔符（空白 / <c>|</c>），或整行即首词
    /// —— 与 <see cref="HasStepMarker"/> 同款防裸键误剥（<c>layer_count</c> 不得被判为层行）。
    /// </summary>
    /// <param name="text">续行原文（调用方已 Trim）。</param>
    /// <param name="marker">out：命中的首词（未命中 = 空串，调用方据 false 判定）。</param>
    public static bool TryReadRowMarker(string text, out string marker)
    {
        marker = string.Empty;
        if (string.IsNullOrEmpty(text)) return false;

        foreach (var candidate in RowMarkers)
        {
            if (!UsharpLineReader.HasMarkerBoundary(text, candidate, wholeLineMatches: true, allowed: "|")) continue;
            marker = candidate;
            return true;
        }

        return false;
    }

    /// <summary><c>[Table] write:</c> 续行首词（写面声明；与列行同处于续行，须先行分流）。</summary>
    public const string WriteRowMarker = "write";

    /// <summary><c>write:</c> 段字段名（写面声明受控词，单源；禁在声明类/适配层各写一份）。</summary>
    public const string WriteFieldEditable = "editable";
    public const string WriteFieldEditor = "editor";
    public const string WriteFieldKeyImmutable = "keyImmutable";
    public const string WriteFieldFields = "fields";
    public const string WriteFieldAllowTypes = "allowTypes";
    public const string WriteFieldAfterWrite = "afterWrite";
    public const string WriteFieldReason = "reason";

    /// <summary>
    /// <c>[Machine]</c> 迁移行首词判据（<c>transition</c>）：首词后须跟空白 / <c>|</c> / <c>:</c> / <c>=</c>，或整行即首词
    /// —— 与 <see cref="HasStepMarker"/> 同款防裸键误剥（<c>transitions</c> 不得被判为迁移行）。
    /// </summary>
    public static bool TryReadMachineRowMarker(string text, out string rest)
    {
        rest = string.Empty;
        if (string.IsNullOrEmpty(text)) return false;
        var marker = MachineRowMarker;
        if (!UsharpLineReader.HasMarkerBoundary(text, marker, wholeLineMatches: true, allowed: ":|=")) return false;
        if (text.Length == marker.Length) return true;
        rest = text[marker.Length..].TrimStart(' ', '\t', ':', '=');
        return true;
    }

    /// <summary>
    /// 续行首词判据（<c>write</c>）：首词后须跟 <c>:</c> 或空白（防裸键 <c>write_count</c> 误判为写面行）。
    /// </summary>
    /// <param name="text">续行原文（调用方已 Trim）。</param>
    /// <param name="rest">out：<c>write:</c> 后的字段正文（未命中 = 空串）。</param>
    public static bool TryReadWriteMarker(string text, out string rest)
    {
        rest = string.Empty;
        if (string.IsNullOrEmpty(text)) return false;
        var marker = WriteRowMarker;
        if (!UsharpLineReader.HasMarkerBoundary(text, marker, wholeLineMatches: true, allowed: ":")) return false;
        if (text.Length == marker.Length) return true;
        if (text[marker.Length] == ':') { rest = text[(marker.Length + 1)..].Trim(); return true; }
        rest = text[marker.Length..].TrimStart(' ', ':').Trim();
        return true;
    }

    /// <summary>
    /// 多段字段切分（`;` 分段、去空段、逐段去空白）—— `enum=` / `contains=` / `connects=` / `budget=`
    /// 共用同一分段口径（`|` 与 `,` 已被字段/列表占用）。
    /// </summary>
    public static string[] SplitSegments(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Array.Empty<string>()
            : value.Split(EnumFieldSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>按**首个** `:` 切为两段（无 `:` → 第二段空串；两段均去空白）——「名 : 类型」形状的统一切口。</summary>
    public static (string Left, string Right) SplitPair(string segment)
    {
        ArgumentNullException.ThrowIfNull(segment);

        var colon = segment.IndexOf(':');
        return colon < 0
            ? (segment.Trim(), string.Empty)
            : (segment[..colon].Trim(), segment[(colon + 1)..].Trim());
    }

    // ---- 事实内核语言单元（UFK：FactEntity / Carrier / Criterion / Scenario）----
    // 与键身份 [Entity] 区分：本组答「实体可用需要哪些载体、判据读哪个载体、场景失败的唯一根因」。

    /// <summary>可物化实体声明前缀（<c>[FactEntity] task: 任务 | owner=… | lifecycle=… | cascade=…</c>）。</summary>
    public const string FactEntityPrefix = "[FactEntity]";

    /// <summary>载体声明前缀（<c>[Carrier] task.row: … | entity=task | place=… | key=… | required=… | probe=… | repair=…</c>）。</summary>
    public const string CarrierPrefix = "[Carrier]";

    /// <summary>判据声明前缀（<c>[Criterion] … | carrier=… | key=… | expect=… | on_missing=… | on_unknown=…</c>）。</summary>
    public const string CriterionPrefix = "[Criterion]";

    /// <summary>场景声明前缀（<c>[Scenario] … | script=… | criteria=… | recompute=… | root=…</c>）。</summary>
    public const string ScenarioPrefix = "[Scenario]";

    /// <summary>载体落点（<c>place=</c>：存储域/图/池；由适配器解析）。</summary>
    public const string FieldPlace = "place";

    /// <summary>载体探针（<c>probe=</c>：声明面符号，由适配器解析）。</summary>
    public const string FieldProbe = "probe";

    /// <summary>载体修复（<c>repair=</c>：声明面符号，由适配器解析；空 = 不可修复）。</summary>
    public const string FieldRepair = "repair";

    /// <summary>
    /// 载体生产者（<c>producer=</c>：required 载体「谁写」的声明面 id）。
    /// <para>供给闭包口径 <c>supply = producer ∪ repair</c>：<c>repair=unsupported</c> 的行载体必须登记生产者，
    /// 否则该关系在运行期必然自拒（US1412）。</para>
    /// </summary>
    public const string FieldProducer = "producer";

    /// <summary>实体归属者（<c>owner=</c>：唯一物化入口的调用方声明）。</summary>
    public const string FieldOwner = "owner";

    /// <summary>实体生命周期状态根（<c>lifecycle=</c>：状态写点唯一面）。</summary>
    public const string FieldLifecycle = "lifecycle";

    /// <summary>实体级联配方（<c>cascade=</c>；none = 不级联）。</summary>
    public const string FieldCascade = "cascade";

    /// <summary>判据期望值（<c>expect=</c>：结构事实表达式）。</summary>
    public const string FieldExpect = "expect";

    /// <summary>不可判定时动作（<c>on_unknown=</c>：block|visible；⊥ 不得折算 T）。</summary>
    public const string FieldOnUnknown = "on_unknown";

    /// <summary>场景脚本（<c>script=</c>：集成脚本路径；空 = 无外部脚本）。</summary>
    public const string FieldScript = "script";

    /// <summary>场景判据集（<c>criteria=</c>：逗号分隔，须全可解析）。</summary>
    public const string FieldCriteria = "criteria";

    /// <summary>场景复算命令（<c>recompute=</c>；macro 判据必备）。</summary>
    public const string FieldRecompute = "recompute";

    /// <summary>场景根因策略（<c>root=</c>：unique|multi）。</summary>
    public const string FieldRoot = "root";

    /// <summary>载体必要性闭集。</summary>
    public static readonly string[] CarrierRequirements = { "required", "derived", "optional" };

    /// <summary>判据未知分支闭集。</summary>
    public static readonly string[] CriterionOnUnknown = { "block", "visible" };

    /// <summary>判据缺失分支闭集。</summary>
    public static readonly string[] CriterionOnMissing = { "reject", "report" };

    /// <summary>场景根因策略闭集。</summary>
    public static readonly string[] ScenarioRoots = { "unique", "multi" };

    /// <summary>空白即 null（否则去空白）—— 声明可空字段的统一切口（单源 = <see cref="UsharpLineReader"/>）。</summary>
    public static string? NullIfEmpty(string? value) => UsharpLineReader.NullIfEmpty(value);
}
