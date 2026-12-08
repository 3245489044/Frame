using Plate.DslMethod.Abstractions;

namespace Plate.DslMethod;

/// <summary>DSL 定义层：符号类型枚举。</summary>
public enum DslSymbolKind
{
    Axiom, Type, Def, Gate, Sm, Lo, Strategy, Sep, Dr, Bind,
    Profile, Pattern, Attention, Level,
    Param, Theorem, AntiPattern, Symbol, AxiomBlock,
    Node, Edge, Constraint,
    Template, Schema,
    // Ushar 语言层（Frame\Ushar）：空间 / 矩阵 / 流 / 引用（见 Ushar README「语言规范」）
    Space, Matrix, Flow, Ref,
    // Ushar 第五语言单元：观测声明（作用域 / 实体 / 事件；见 Ushar README「观测接入」）
    Obs,
    // Ushar 控制流语言单元（R3）：分支 / 多路分派 / 调用（声明式控制流；见 Usharp README「控制流接入」）
    Branch, Switch, Call,
    // Ushar 区域语言单元（R3+）：区域声明（父层单节点 + 子计划迭代；区域 → 电路子电路）
    Region,
    // Ushar 容错/门控语言单元（R3+）：受控边（When）/ 受护作用域（Guard）
    When, Guard,
    // Ushar 域定义语言单元：节点域定义面（identity / placements / selections / retentions；见 Usharp README「域定义」）
    Domain,
    // Ushar 聚拢声明语言单元：[Gather] 收集端口（族 / 塑形词表；见 U2 落地方案 §1）
    Gather,
    // Ushar 数据层语言单元（数据即声明）：[Table] 表结构声明 / [Record] 记录载荷声明
    // （见 Frame\Usharp\README「数据层」；使编译与数据配置同语法）
    Table, Record,
    // Ushar 表命名空间语言单元（[NameSpace]）：族 → 物理名前缀（唯一派生点；表按 ns= 归属族）。
    NameSpace,
    // Ushar 配置/规则语言单元（[Config] 配置面 / [Rule] 规则面；见 L5 施工单 §2）
    Config, Rule,
    // Agent 技能语言单元（U-V4 唯一新增）：[Skill] 技能声明（元数据进 .ushar；正文经 body= 引用 SKILL.md，Usharp 管理引用）
    Skill,
    // LLM 判定契约语言单元（[LLMDecl]）：把 LLM 判定点的「判定形状与契约」（prompt/输入/输出 schema）外置为声明。
    // 前置缀由 Usharp 领域包自持（UsharpPrefixes），此仅登记符号类型（核心零领域语义：GateEngine 不分支于它）。
    LlmDecl,
    // 提示词段声明语言单元（[Segment]）：段键/组/序/适用性/需求量/可空/别名/开关的唯一声明面。
    // 与 [Skill] 同范式：核心表仅登记符号类型，消费（facet provider / 段注册）由领域包承担。
    Segment,
    // 键空间声明语言单元（[KeySpace]）：族/模板/面/轴/端口/策略/回退链的声明面（生成物供 Modules.KeySpace 消费）。
    KeySpace,
    // 连接点命令声明语言单元（[Command]）：action/op → channel/intent/handler/projector/ports + 键配方。
    Command,
    // 读模型声明语言单元（[ReadModel]）：模型 id → 源键/版本源/投影器/参数名表（生成物 = ui-commands-v2.readModels）。
    ReadModel,
    // 产品图声明语言单元（[Product] / [Face]）：产品键/层/角色/字段契约（声明源 → DeclaredGraph）
    // + 面（owner/channel 可见性；肯定式白名单的唯一声明点）。
    Product, Face,
    // 关系声明语言单元（[Relation] / [Invariant] / [Derive]）：关系操作 / 关系不变量 / 派生成员集
    // （唯一声明面 → relation.plan.generated.json → Frame 关系内核；见 2026-10-28 节点任务历史重构方案 §3）。
    Relation, Invariant, Derive,
    // 挂载绑定声明语言单元（[Mount]）：MountId → 关系操作 + 触发/阶段/族/顺序/姿态/投影（唯一组合点）。
    Mount,
    // 键身份语义层（与语法轴 family/surface 正交）：语义轴（是什么）+ 形状/策略/跨域契约。
    // [Entity] 实体类型 / [KeyLexicon] 受控词表 / [AnswerShape] 终答形状 / [WindowShape] 窗口形状 /
    // [KeyPolicy] 写侧策略 / [KeyBridge] 跨域映射（核心零领域语义：规则与消费由 Usharp 包承担）。
    Entity, KeyLexicon, AnswerShape, WindowShape, KeyPolicy, KeyBridge,
    // Ushar 成员级声明语言单元（[Const]）：C# 类型成员（名 + 值 + 类型身份）的唯一声明面。
    // 插在 Unknown 之前：Unknown 为哨兵（尾部语义），不得被新成员越过。
    Const,
    // Ushar 状态机声明语言单元（[Machine]）：类型级状态机定义（states/transitions/step/guard；
    // 禁实例字段）。运行时解释归 BasicMethod.StateMachine.Hierarchy（本表只登记符号类型）。
    Machine,
    // Ushar 基础片段语言单元（[Fragment]）：node/task/history/turn 的声明式片段
    // （kind + 强类型端口 in/out + 绑定 machine/effect/read/write）。组合算子见 [Flow] step/~/connects。
    Fragment,
    // 事实内核语言单元（[FactEntity]/[Carrier]/[Criterion]/[Scenario]）：实体载体集合 / 判据载体绑定 / 场景裁决。
    // 与键身份 [Entity] 语义正交（[Entity] 答「键是什么」，[FactEntity] 答「实体可用需要哪些载体」）。
    FactEntity, Carrier, Criterion, Scenario,
    Unknown,
}

/// <summary>前缀注册条目：行前缀 → 符号类型 + STYP 缩写（[CR] 目标匹配用）。</summary>
public sealed record DslPrefixDef(string Prefix, DslSymbolKind Kind, string Stub);

/// <summary>
/// DSL 定义层：框架核心前缀表与契约维度常量。
/// <para>
/// 本表是<b>框架核心前缀集</b>（通用 DSL 词汇，<b>不含任何领域前缀</b>）；领域前缀由各领域包在自身程序集内
/// 声明为 <see cref="Parsing.DslPrefixSet"/> 并注册到 <see cref="Parsing.DslPrefixRegistry"/>
/// （如 Usharp 的 <c>[Space]</c>/<c>[Matrix]</c>/<c>[Flow]</c>/<c>[Ref]</c>/<c>[Obs]</c>）。
/// 新增核心前缀 = 在此增条目（文法不变，对齐 dsl.md §4.5「新增 STYP = 增条目」扩展规则）。
/// </para>
/// </summary>
public static class DslConstants
{
    /// <summary>注册的 DSL 行前缀（含 clinerules STYP 与 [Bind] 契约符号）。</summary>
    public static readonly IReadOnlyList<DslPrefixDef> Prefixes = new DslPrefixDef[]
    {
        new("[AX]",       DslSymbolKind.Axiom,     "AX"),
        new("[AX-CORE]",  DslSymbolKind.Axiom,     "AX-CORE"),
        new("[AX-META]",  DslSymbolKind.Axiom,     "AX-META"),
        new("[AX-FRAME]", DslSymbolKind.Axiom,     "AX-FRAME"),
        new("[BAX]",      DslSymbolKind.Axiom,     "BAX"),
        new("[BAX-IDI]",  DslSymbolKind.Axiom,     "BAX-IDI"),
        new("[BAX-TIME]", DslSymbolKind.Axiom,     "BAX-TIME"),
        new("[BAX-C]",    DslSymbolKind.Axiom,     "BAX-C"),
        new("[BAX-D]",    DslSymbolKind.Axiom,     "BAX-D"),
        new("[BAX-X]",    DslSymbolKind.Axiom,     "BAX-X"),
        new("[Type]",     DslSymbolKind.Type,      "Type"),
        new("[Def]",      DslSymbolKind.Def,       "Def"),
        new("[Gate]",     DslSymbolKind.Gate,      "Gate"),
        new("[SM]",       DslSymbolKind.Sm,        "SM"),
        new("[LO]",       DslSymbolKind.Lo,        "LO"),
        new("[Strategy]", DslSymbolKind.Strategy,  "Strategy"),
        new("[SEP]",      DslSymbolKind.Sep,       "SEP"),
        new("[DR]",       DslSymbolKind.Dr,        "DR"),
        new("[Bind]",     DslSymbolKind.Bind,      "Bind"),
        new("[Profile]",  DslSymbolKind.Profile,   "Profile"),
        new("[Pattern]",  DslSymbolKind.Pattern,   "Pattern"),
        new("[Attention]",DslSymbolKind.Attention, "Attention"),
        new("[Level]",    DslSymbolKind.Level,     "Level"),
        // UniversalReference 引用 Schema 词汇表：资源节点类型 / 引用类型 / 配对约束
        new("[Node]",       DslSymbolKind.Node,       "Node"),
        new("[Edge]",       DslSymbolKind.Edge,       "Edge"),
        new("[Constraint]", DslSymbolKind.Constraint, "Constraint"),
        // Agent 储存模板 DSL：模板 = 数据点直接储存契约（表 / 模式 / 解析列 / 保留 / 衰减 / 预算），无价值判定
        new("[Template]",   DslSymbolKind.Template,   "Template"),
        // 结构化 Schema 声明（format.system.md 等；字段/必填/枚举），对齐 clinerules dsl.md §4.5
        new("[Schema]",     DslSymbolKind.Schema,     "Schema"),
        // Agent 技能语言单元（U-V4 唯一新增）：[Skill] 技能声明。登记进核心表 ⇒ 任何 DSL 解析路径（含 UsharpParser）
        // 均可解析；其领域消费（facet provider / 闸规则 / 投影器）由 Usharp.Adapters.Agent 领域包承担（I1：核心零领域语义）。
        new("[Skill]",      DslSymbolKind.Skill,      "Skill"),
        // 提示词段声明语言单元：段声明面（键/组/序/适用性/需求量/可空/别名/开关）的单一权威。
        new("[Segment]",    DslSymbolKind.Segment,    "Segment"),
        // 注：Usharp 五前缀（[Space]/[Matrix]/[Flow]/[Ref]/[Obs]）不在此核心表 —— 由 Usharp 领域包自持并
        //     注册到 DslPrefixRegistry（见 Frame\Usharp\src\Usharp.Syntax\UsharpPrefixes.cs）。
    };

    /// <summary>按前缀查核心表条目（未注册返回 null；领域前缀请用 <see cref="Parsing.DslPrefixSet.Find"/>）。</summary>
    public static DslPrefixDef? Find(string prefix)
    {
        foreach (var p in Prefixes)
            if (string.Equals(p.Prefix, prefix, StringComparison.Ordinal)) return p;
        return null;
    }
}

/// <summary>契约维度常量：模块簇 / 轴 / 关系种类 / 状态 / 层级。</summary>
public static class ContractDimensions
{
    /// <summary>实现模块簇（对应代码目录，module 字段取值集合）。</summary>
    public static readonly string[] Modules =
    {
        "engine.loopframework",
        "agent.core.loops",
        "agent.core.boundaries",
        "agent.core.prompts",
        "agent.core.infrastructure",
        "agent.l0.contracts",
    };

    /// <summary>公理轴（axis 字段取值集合）。</summary>
    public static readonly string[] Axes =
    {
        "termination", "error", "round", "boundary", "output", "infra",
    };

    /// <summary>绑定关系种类（kind 字段取值集合）：单一事实源 = <see cref="BindKind"/>（implement/derive/guard）。</summary>
    public static readonly string[] Kinds = Enum.GetNames<BindKind>().Select(n => n.ToLowerInvariant()).ToArray();

    /// <summary>绑定状态（status 字段取值集合）：单一事实源 = <see cref="BindStatus"/>（aligned/gap/drift）。</summary>
    public static readonly string[] Statuses = Enum.GetNames<BindStatus>().Select(n => n.ToLowerInvariant()).ToArray();
}
