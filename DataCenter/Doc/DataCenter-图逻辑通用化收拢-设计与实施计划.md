# DataCenter 图逻辑通用化收拢：设计与实施计划

> **For agentic workers:** 实施时按 B0–B7 分批执行；每批完成后单独汇报。未获用户明确放行，不构建、不跑测试、不启动程序、不写 Git。不得为通过测试放宽环检测、预算、字段闭合或边界判据。
>
> **日期：** 2026-12-04  
> **状态：** 实施中；B0/B1 已落盘，尚未取得图测试全绿证据  
> **范围：** `Frame\DataCenter` 的数据流图、标准关系图、声明校验及其直接上游；`Frame\CsharpPrj` 中被重复实现的图算法；Agent/Usharp 的直接适配点。  
> **非目标：** 不合并标准表达式 AST、JSON 台账模型、CSG CanonicalForm 投影和运行时状态注册表；不重写 Agent 业务循环；不处理与图无关的 `LoopDecision` 域逻辑。

**Goal：** 同一类图算法、血缘解析和声明规则在仓内只有一个实现；DataCenter 各图模型只保留领域事实、边族策略、诊断编码和公共契约。

**Architecture：** 通用图机制统一承载于 `GraphFoundation.Kernel`，包括图索引、遍历、拓扑排序、关系闭包、字段匹配、字段对语法及通用声明文本规则。`GraphFoundation` 同时保留可变图、存储、事务、事件和快照；DataCenter `Protocol/Core/Standards` 与 `DeclarativeLedger` 只做领域适配。所有产品血缘在进入 `GraphSchemaSpec` 前完成唯一一次降级，运行期查询只认统一边视图。

**Tech Stack：** .NET 10、C#、MSBuild 烘焙二进制引用、MSTest、既有 `invoke-verify` 验证流程。

---

## 1. 结论

上一轮“是否有多套图逻辑”的答案是肯定的，但重复不在所有图模型之间，而在以下四层：

1. **算法层重复：** DataCenter 私有 DFS/BFS/Kahn、标准关系图 BFS、`LedgerRelationGraph` BFS、`GraphFoundation.GraphTopology` 并存。
2. **图读模型重复：** `GraphQuery` 与 `RecomputePlanner` 各自合并声明边/观测边、判定数据边、匹配字段。
3. **声明规则重复：** 通用合成器、Iteration 四闸、Standards C16/C17、Usharp ProductGate 各自维护 Id、字段、幂等键和 `derives` 语法。
4. **血缘入口重复：** Agent `ProductGraphDeclarationSource` 手工把 `dependsOn + derives` 拆成边，`DeclarativeTopologyLineage` 又能从边属性生成同族边；后者在生产装配中仅用于探测日志，没有成为唯一合成管道。

因此，本轮不是再写一个 `GraphHelper`，而是建立**唯一图内核 + 唯一数据流边视图 + 唯一声明降级管道**。

“彻底收拢”的验收含义是：

- 同一种算法只在内核中有一份循环实现；
- DataCenter 不再自行合并声明边和观测边；
- `dependsOn/derives` 不再被多个调用方分别解释；
- 字段血缘、产品影响面和重算只由统一数据边视图驱动；归属祖先/后代仍由 `structure.owns` 图查询负责；
- 各域可以有不同规则和诊断码，但不能复制基础判据；
- 公共查询契约保持兼容，调用方不重写业务代码。

---

## 2. 代码证据与收拢对象

### 2.1 边集合与字段匹配

| 位置 | 现有实现 | 问题 |
|---|---|---|
| `DataCenter.Core/Dataflow/GraphQuery.cs:223-246` | `DataEdges()` 合并声明/观测边；`IsData()`；`Matches()` | 与 RecomputePlanner 重复 |
| `DataCenter.Core/Dataflow/RecomputePlanner.cs:169-194` | `AllEdges()`；`IsDataEdge()`；`MatchesField()` | 同一规则第二份实现 |
| `DataCenter.Core/Dataflow/LineageProjector.cs:40-70` | 分别投影声明边、观测边和归属声明 | 保留 CanonicalForm 投影职责，但边来源应使用同一合并结果 |

当前合并顺序均为“先声明边、后观测边，同 `EdgeId` 后者覆盖”。该顺序必须显式固化为契约，不能在收拢时意外反转。

### 2.2 遍历、闭包与拓扑

| 位置 | 算法 | 差异 |
|---|---|---|
| `GraphQuery.Walk:146-221` | 归属边反向/正向 DFS，深度和节点预算、当前路径环检测 | 返回 `Skipped/Truncated` |
| `RecomputePlanner.BuildPlan:66-128` | 数据边下游 BFS 闭包 | 节点数达到预算后截断 |
| `RecomputePlanner.Topological:130-167` | Kahn + `SortedSet<string>` | 确定性 Ordinal；但显式忽略自环 |
| `Standards/StandardRelations.cs:94-111` | `RelationGraph.Impact` BFS | 输出再做 Ordinal 排序；无预算 |
| `DeclarativeLedger/Rules/LedgerRelationGraph.cs:53-71` | 另一份 `Impact` BFS | BFS 顺序，不排序 |
| `GraphFoundation/Topology/Topology.cs:76-175` | Kahn、DFS 拓扑、环判断、连通分量 | 面向 `IReadOnlyGraph`；节点顺序不等于 DataCenter 的稳定序 |

**裁决：** 自环也是环，删除 `RecomputePlanner` 对自环的特殊忽略。该变化按缺陷修复处理，并增加回归测试。

平行边必须按边逐条计入 Kahn 入度；不能先把边去重后只减一次入度。遍历闭包的邻居可去重，拓扑计数不可错误去重。

### 2.3 声明校验

| 规则 | 多份实现 | 已观察到的漂移 |
|---|---|---|
| 产品 Id | `DeclarativeGraphComposer.ProductKeyPattern`；`IterationDeclarationGraph.ProductIdPattern` | 正则相同但有两份 |
| 字段非空、重名、非法名 | Composer `NormalizeFields`；Iteration `ValidateProducts`；Standards C16 | 检查范围和诊断码不同 |
| 边端点与目标字段 | Composer `ValidateClosure`；Iteration `ValidateEdges` | Iteration 同时检查源/目标字段；Composer 主要对 data 边检查目标字段 |
| 边唯一性 | Composer `EdgeIdOf`；Iteration 私有 `from|kind|to` 键 | Iteration 不含 Label，和多标签边契约冲突 |
| 幂等键 | Composer D06；Iteration P3；Standards C17；Usharp ProductGate | 词表、分词、子串匹配均不同；Composer 注释称检查易变分量，实际只见缺失检查 |
| `derives` 字段对 | `TopologyLineageKeys.TryParsePairs`；Usharp `UsharpProductGate` | Usharp 复制分隔符和切分逻辑 |

**边界：** C16 的角色/入字段要求、Iteration 的层闭包、Usharp 的文件/行号诊断属于领域策略，继续留在原工程；只把通用判定原语收拢。

### 2.4 血缘与依赖双轨

- `ProductGraphDeclarationSource.cs:100-180` 读取 `DependsOn`、`Derives`，自行调用 `TopologyLineageKeys.TryParsePairs`，按父产品出字段筛选后直接构造 `data.derives` 边。
- `DeclarativeTopologyLineage.Project` 又能读取边属性 `derives`，生成同规范的 `data.derives` 边。
- `AgentGraphComposition.cs:200-217` 在 `GraphWiring.Build` 之后重新收集所有源、再跑一次 lineage，但结果只用于 `probe` 和日志；实际 `components.Schema` 来自此前的 Composer。
- `DataProductSpec.DependsOn` 会进入指纹，但 `GraphQuery` 和 `RecomputePlanner` 不直接遍历它。

**结论：** `dependsOn` 不应继续作为第二张隐式依赖图；它只能是声明输入的上游提示，最终必须变成显式边，或被删除。

### 2.5 Diff 双口径

`DeclarativeGraphComposer.Diff` 已比较产品和边的完整形状；`GraphQuery.Diff` 只比较产品 `Version`。跨代查询应复用同一形状比较器，并把边变化纳入结果。现有 `GraphDiffResult` 的 `Added/Removed/Changed` 是字符串列表，可继续承载产品键和边 Id，不破坏公共签名。

---

## 3. 目标架构

### 3.1 唯一内核的位置

当前位置（2026-12-04 起）：

```text
Frame\CsharpPrj\BasicMethod\Map\GraphFoundation\Kernel\
├── GraphArc.cs
├── GraphTraversal.cs
├── GraphTopologyKernel.cs
├── RelationGraphCore.cs
└── DeclarationTextRules.cs
```

程序集与命名空间：

```text
GraphFoundation
GraphFoundation.Kernel
```

Kernel 目录仍遵守以下硬约束：

- 不知道 DataCenter、Agent、Usharp、Iteration、LoopDecision；
- 不使用 IO，不引入新的第三方包或 ProjectReference；
- 不含 `data.derives`、`structure.owns`、C16/C17 等领域常量；
- 不复制 `CoreGraph` 的存储、锁、事务和事件。

**结构修订：** B1 最初建立独立 `BasicMethod.GraphKernel` 工程；同日按用户要求并入既有 `GraphFoundation` 工程。原独立模块路径、程序集和烘焙项已删除，源码与算法不变。`GraphFoundation` 原有的 `System.Reactive` 依赖和可变图/存储模型不向 Kernel 源码扩散；消费方只使用上述 Kernel 类型。

`Frame\CsharpPrj\modules.json` 只保留 `GraphFoundation` 模块路径；变更后运行既有 `Generate-ModulePaths.ps1` 更新生成的路径 props。生成文件不手工编辑。

### 3.2 依赖方向

```text
GraphFoundation.Kernel  ← 通用图机制（位于 GraphFoundation 程序集）
        ↑
        ├── GraphFoundation.Topology / Navigation（薄适配；保留原公共 API）
        ├── BasicMethod.Declarative.Ledger（LedgerRelationGraph 薄适配）
        ├── DataCenter.Protocol（字段/Id/字段对通用原语）
        ├── DataCenter.Core（边视图、遍历、拓扑、降级、Diff）
        ├── DataCenter.Standards（关系图与 C16/C17 规则）
        ├── DataCenter.Extensions.Iteration（域规则适配）
        └── Usharp.Semantics（字段对与幂等键原语，经烘焙引用）
```

`DataCenter.Core` 不被 `DataCenter.Standards` 反向引用。共享规则只能放在 Kernel 或 Protocol；需要状态/ provenance 的实现留在 Core。

`CsharpBakeRefs.props` 保留既有 `GraphFoundation` 烘焙项，不再单列 `BasicMethod.GraphKernel`。DataCenter 各工程按实际使用显式添加 `<Reference Include="GraphFoundation" ... Private="false" />`；不要依赖二进制引用的传递性。

### 3.3 内核 API 基线

以下签名是实施基线；可增加重载，但不得再在消费工程复制同义算法。

```csharp
namespace GraphFoundation.Kernel;

public sealed record GraphArc<TNode>(
    TNode From,
    TNode To,
    string? Id = null);

public sealed record GraphWalkOptions(
    int MaxNodes,
    int MaxDepth,
    bool IncludeRoot = false,
    bool DetectCycles = true,
    bool SortNeighbors = false);

public sealed record GraphWalkResult<TNode>(
    IReadOnlyList<TNode> Nodes,
    bool IsTruncated,
    bool HasCycle,
    TNode? CycleNode);

public static class GraphTraversal
{
    public static GraphWalkResult<TNode> BreadthFirst<TNode>(
        IEnumerable<TNode> nodes,
        IEnumerable<GraphArc<TNode>> arcs,
        IEnumerable<TNode> roots,
        GraphWalkOptions options,
        IEqualityComparer<TNode>? equality = null,
        IComparer<TNode>? order = null) where TNode : notnull;

    public static GraphWalkResult<TNode> DepthFirst<TNode>(
        IEnumerable<TNode> nodes,
        IEnumerable<GraphArc<TNode>> arcs,
        IEnumerable<TNode> roots,
        GraphWalkOptions options,
        IEqualityComparer<TNode>? equality = null,
        IComparer<TNode>? order = null) where TNode : notnull;
}

public sealed record TopologicalOrder<TNode>(
    IReadOnlyList<TNode> Ordered,
    IReadOnlyList<TNode> Remaining,
    bool HasCycle);

public static class GraphTopologyKernel
{
    public static TopologicalOrder<TNode> Kahn<TNode>(
        IEnumerable<TNode> nodes,
        IEnumerable<GraphArc<TNode>> arcs,
        IEqualityComparer<TNode>? equality = null,
        IComparer<TNode>? order = null,
        bool stableReadyOrder = false) where TNode : notnull;
}

public sealed class RelationGraphCore
{
    public RelationGraphCore(
        IEnumerable<string> nodes,
        IEnumerable<GraphArc<string>> edges,
        IEqualityComparer<string>? equality = null);

    public IReadOnlyList<GraphArc<string>> Outgoing(string node);
    public IReadOnlyList<GraphArc<string>> Incoming(string node);
    public IReadOnlyList<string> Reach(string root, bool sortResult = false);
}

public static class FieldPathMatcher
{
    public static bool Matches(string declaredField, string target);
}

public static class FieldPairExpression
{
    public const char PairSeparator = ';';
    public const string FieldSeparator = "->";

    public static bool TryParse(
        string? raw,
        out IReadOnlyList<(string From, string To)> pairs,
        out IReadOnlyList<string> malformed);
}

public static class NodeIdRules
{
    public static bool IsDottedIdentifier(string? id);
}

public static class FieldContractRules
{
    public static IReadOnlyList<string> FindEmptyNames(
        IEnumerable<string>? fieldNames,
        string context);

    public static IReadOnlyList<string> FindDuplicateNames(
        IEnumerable<string>? fieldNames,
        string context);
}

public sealed record IdempotencyKeyPolicy(
    IReadOnlySet<string> VolatileTokens);

public static class IdempotencyKeyRules
{
    public static IReadOnlyList<string> FindVolatileComponents(
        string? key,
        IdempotencyKeyPolicy policy);
}
```

内核不定义 `GraphQueryStatus`。DataCenter 适配层把 `HasCycle`、`IsTruncated` 映射为 `Skipped/Truncated`，并保持 `cycle-detected`、`limit-truncated` 文案。

---

## 4. DataCenter 唯一读模型

新增 `DataCenter.Core/Dataflow/DataflowEdgeSet.cs`，但不缓存跨调用的 provenance 快照：

```csharp
internal static class DataflowEdgeSet
{
    public static IReadOnlyList<DataDependencyEdge> Load(
        GraphSchemaSpec schema,
        IProvenanceStore provenance,
        bool dataOnly);

    public static bool IsDataEdgeKind(string edgeKind);
}
```

约定：

1. 每次查询从 `schema.DeclaredEdges` 和 `provenance.ObservedEdges()` 重新加载，避免观测边更新后读到旧缓存。
2. 先声明、后观测；以 `EdgeId` 为键，同键观测边覆盖声明边。
3. `dataOnly` 仅允许 `DataEdgeKinds.Derives`、`DataEdgeKinds.Aggregates`。
4. 输出按 `EdgeId` Ordinal 排序。
5. `GraphQuery.DataEdges()`、`RecomputePlanner.AllEdges()` 全部删除，统一调用 `Load`。
6. `GraphQuery` 与 `RecomputePlanner` 的字段匹配统一调用 `FieldPathMatcher.Matches`。
7. `LineageProjector` 不使用“覆盖后的查询视图”：CanonicalForm 需保留 declared 与 observed 两层证据。它只复用统一的边读取/排序/端点校验原语，分别投影两类边；`structure.owns` 的状态声明仍单独读取 `IGraphStore`。不能为了去重而把观测证据覆盖掉。

`GraphQuery.Impact` 已委托 `IRecomputePlanner`，保留这一唯一入口，禁止在 `GraphQuery` 再写第二套闭包。

### 4.1 遍历预算与状态映射

内核不返回 `GraphQueryStatus`，由 DataCenter 适配层统一映射：

- `HasCycle` → `Skipped/cycle-detected`；
- 无环但 `IsTruncated` → `Truncated/limit-truncated`；
- 否则 `Ok`。

重算规划继续保持“起点包含在 `RecomputePlan.Steps` 中、拓扑排序包含起点”的现有行为。`Ancestors/Descendants` 的返回数组仍只含亲属、不含起点，但内部 `MaxNodes` 计数统一按“已发现节点含根”计算；达到深度边界且存在未访问邻居时标记截断。

多根字段影响面使用一次多源遍历，不在外层逐根拼接，避免不同根重复计数和截断顺序漂移。邻居在确定性模式下按产品 Id Ordinal 排序；非确定性关系闭包可保留调用方顺序，由 `sortResult` 控制最终输出。

---

## 5. 唯一声明降级管道

### 5.1 管道顺序

`DeclarativeGraphComposer.Compose` 调整为：

```text
各 IDeclarationSource.Declare()
  → 收集产品、层、原始边
  → ProductDependencyLowering（产品 dependsOn + derives，生成原始 EdgeDeclaration）
  → 原始边去重前的 D09 检查（EdgeIdOf 含 Label）
  → EdgeFieldLowering（每条原始边至多一次：属性 derives 覆盖/校验边字段）
  → 产品/层/边通用结构校验
  → 跨源端点与字段闭合
  → GraphSchemaSpec
```

`GraphWiring.Build` 只调用 `ComposeOrThrow`，不得在其后再次执行 lineage。

`AgentGraphComposition` 删除第 200–217 行的二次 `Declare + Project + probe planner` 生产探测；需要 lineage 统计时，从统一 composition 结果或显式诊断结果读取。不得为了探测另建一张图。

### 5.2 两种原始声明入口，一个字段解析器

兼容期待两种输入：

1. 产品上的 `DependsOn + Derives`：由 `ProductDependencyLowering` 按上游出字段归属，每个上游生成一条 `EdgeDeclaration`；同一上游的多组字段对合并进该边的 `FromFields/ToFields`，不按字段拆边。
2. 显式边上的 `Properties["derives"]`：由 `EdgeFieldLowering` 解析一次，用字段对填充/校验该边的 `FromFields/ToFields`，随后清除仅用于 lowering 的 `derives` 属性或明确保留为原始证据；不得在原边之外再生成同 Id 的第二条边。

二者共用 `FieldPairExpression.TryParse` 和字段归属算法，边 Id 只由 `DeclarativeGraphComposer.EdgeIdOf` 生成。`DeclarativeTopologyLineage` 保留为兼容入口，内部直接调用同一 lowering；生产 Composer 不再先收原边、后追加一批生成边。

`ProductGraphDeclarationSource` 不再自行拆分字段对、筛选父产品出字段并直接发射数据边。它只负责把原始 `Derives` 带入声明模型；在 `ProductDeclaration` 末尾增加可选参数：

```csharp
string? Derives = null
```

现有 `DependsOn` 是倒数第二个可选参数，新增参数必须位于 `Migration` 之后，避免改变既有位置参数的含义。已有位置构造调用不需要重排。`DataProductSpec` 是 canonical 产品模型，不增加 `Derives`；降级完成后只保留显式边。

同一原始 `EdgeId` 的重复声明仍按 D09 报告，不能静默“去重后选一条”。产品 shorthand 生成的边与显式边撞 Id 时同样报 D09；如确需共存，必须在输入声明中提供不同 Label，而不是由 lowering 自动改 Id。

### 5.3 `dependsOn` 的最终语义

采用以下明确规则：

- `dependsOn` **不是运行期依赖边**，`GraphQuery`、`RecomputePlanner`、指纹和 Diff 不再把它当第二张图遍历。
- 带 `derives` 的 `dependsOn` 是字段级血缘的上游选择器，降级为显式 `data.derives` 边。
- 不带 `derives` 的 bare `dependsOn` 必须对应至少一条从所声明上游到该产品的显式依赖边；`structure.owns` 不能冒充数据/执行依赖。
- 不根据 bare `dependsOn` 自动猜测字段，也不自动生成空字段数据边。
- 对不参与图组合、仅作台账说明的 `dependsOn`，从图 canonical 模型移除；若 JSON DTO 为兼容仍保留该字段，必须标注“原始声明元数据，不参与图查询”。

当前 Iteration 目录在启用“bare dependsOn 必须有显式依赖边”前，需要逐条裁决，不能批量自动补边：

- `Plan ← Workflow`、`Step ← Plan` 目前主要只有归属关系；
- `ChangeJournal ← ChangeSet` 未见到对应显式依赖边；
- 其余 ContextFrame、ChangeSet、VerifyReport、GoalVerdict、CostLedger 已有数据/聚合边支撑。

处理方式只有两种：补上真实的 `data.derives`、`data.aggregates` 或 `control.sequence` 声明；或删除名不副实的 `dependsOn`。不得用 `structure.owns` 凑数。

先产出基线差异报告，再决定目录修改；若现有产品台账出现非预期红灯，立即停下汇报，不自行放宽规则。

### 5.4 canonical 模型瘦身

完成调用方迁移后：

- 从 `DataProductSpec` 删除 `DependsOn`；
- 从 `DeclaredGraphFingerprint` 删除独立的 `DependsOn` 指纹段；
- `DeclarativeGraphComposer` 不再把 `product.DependsOn` 复制进 canonical spec；
- `GraphQuery.Diff` 的产品比较不再比较该属性；
- `ProductGraphDocument` 和 JSON 读取 DTO 可继续保留原始输入字段，但它们不是图查询依据。

若外部消费方仍读取 `DataProductSpec.DependsOn`，先提供一个批次的 `[Obsolete]` 兼容属性并显式标记“仅原始声明信息”，最终在 B6 删除；不得让兼容属性重新进入遍历或指纹。

---

## 6. 校验规则归属

### 6.1 内核只提供判据原语

| 通用原语 | DataCenter 适配 |
|---|---|
| `NodeIdRules.IsDottedIdentifier` | D01、Iteration P1；Usharp 自己的简单 DeriveId 规则不混用 |
| `FieldContractRules` | D08、Iteration P2、Standards C16；保留各自上下文和诊断码 |
| `FieldPairExpression` | `TopologyLineageKeys` 转发；Usharp ProductGate 调用同一解析器 |
| `IdempotencyKeyRules` | D06、Iteration P3、C17、Usharp ProductGate |
| 边 Id/端点/字段闭包 | Composer 统一实现；Iteration 只提供域策略和问题编码，不复制循环 |
| 边族与断言白名单 | 仍由 `GraphEdgeFamilySpec` 和各域策略提供 |

### 6.2 幂等键词表必须先做基线裁决

当前至少有四种口径：

- Standards：正则 `\b(at|seq|round|timestamp)\b`；
- Iteration：非字母数字分词，词表含 `time/now/guid/uuid/random/createdat/...`；
- Usharp：`Contains` 子串匹配，词表又不同；
- Composer：注释声明检查，实际仅检查空值。

终态使用**一个词表 + 一种分词算法**。推荐采用“稳定分量词元精确匹配”，并把 `at`、`createdat`、`updatedat` 纳入词表；不对 CamelCase 做主观拆词，而是先把整个 key 转小写，再按非字母数字切分。因此 `createdAt` 规范化为 `createdat` 后可被精确命中，普通单词 `relation` 不会因包含 `at` 被误报。

幂等键先按 `|` 拆分量：空或全空白分量必须报告；不得使用 `RemoveEmptyEntries` 将其静默丢弃。每个非空分量再按非字母数字切词，逐个与统一词表做 OrdinalIgnoreCase 精确比较。

这会改变 Usharp 的子串误报和 Standards 的覆盖范围，不能宣称“行为零变化”。B4 先对现有 `products.json`、graph.ushar、Iteration 产品目录跑只报告基线：

- 新增命中；
- 消除的误报；
- 空分量；
- 实际使用的分隔符。

基线经确认后再启用阻断。禁止为了让现有数据通过而删词或加白名单；如发现真实存量违规，按用户要求立即停下汇报。

### 6.3 Iteration 四闸的保留方式

`IterationDeclarationGraph.Validate()` 可以继续作为 Agent 装配前的隔离预检，避免单个扩展污染源导致整图 fail-fast；但其内部不得再复制通用规则：

- 产品/字段/Id/幂等检查调用 Kernel 或共享 `ProductDeclarationRules`；
- 层闭包继续使用 `IterationLevels.All`；
- 边键必须使用含 Label 的通用 `EdgeIdOf`；
- 源字段、目标字段检查范围由 Iteration 域策略显式决定；
- 汇总问题仍使用 `[P1]/[P2]/[P3]/[E*]` 原文格式。

“预检和总合成各执行一次同一规则”可以接受；不允许保留两份规则实现。

---

## 7. 兼容与迁移映射

### 7.1 GraphFoundation

`GraphFoundation.Topology.GraphTopology` 保留现有公开签名，内部构造 `GraphArc<TKey>` 后委托 `GraphTopologyKernel`。

- `TopologicalSort`、`TopologicalSortDFS`、`HasCycle`、`ShortestPath`、连通分量逐步改为适配；
- `CoreGraph`、存储、事务、事件不搬进 Kernel；
- `GraphNavigationExtensions.TopologicalSort` 不再另写排序；
- 既有调用方无需改源码；
- `CycleNodes` 的语义在适配层保持“Kahn 后剩余节点”，不要谎称精确 SCC 环成员。

`RelationGraphCore` 只负责可达性和索引；`GraphFoundation` 与 DataCenter 的节点排序策略由各自适配层决定。

### 7.2 DeclarativeLedger

`LedgerRelationGraph` 和 `LedgerEdge` 是现有 public API，且有导出面棘轮，不能直接删除。

- 保留类型与命名空间；
- 内部持有 `RelationGraphCore`；
- `Impact` 的现有测试只要求集合等价，可在适配层排序以对齐 Standards；
- `Dangling()` 仍按 `LedgerEdge.Detail` 判定，这是台账策略，不移入 Kernel；
- 更新 `DeclarativeLedger.csproj` 增加 Kernel 的烘焙/项目引用后，仍需修改框架自守卫中“零 ProjectReference”的表述和断言。

**依赖裁决：** `DeclarativeLedger` 保持零程序集 ProjectReference，使用 `<Reference Include="GraphFoundation">` 烘焙引用，并以 `ReferenceOutputAssembly="false"` 的 GraphFoundation 顺序边保证构建顺序；守卫只允许这一例外。不得通过复制 `RelationGraphCore` 来维持名义上的零依赖。

### 7.3 Standards

`RelationGraph` 保留 `RelationKind`、节点 Id 形态、`Dangling` 和 `BoundSchemaNodes`；删除私有 `_outgoing/_incoming` 索引和 BFS，改为持有 `RelationGraphCore`。

`Impact` 继续返回 Ordinal 排序结果，保持现有测试和诊断基线。

C16 的角色、入字段规则留在 `StandardConsistency`；C17 只保留违规文案和判据编号，调用共享幂等键规则。

### 7.4 Usharp

`UsharpProductGate`：

- 删除 `DerivesPairSeparator`、`DerivesFieldSeparator` 和切分循环；
- 删除 `VolatileTokens` 与 `Contains` 判定；
- 调用 `FieldPairExpression` 和 `IdempotencyKeyRules`；
- 保留文件、行号、UsharpCodes 与现有诊断结构。

Usharp 使用 `CsharpBakeRefsGlob=true`，新增 Kernel 烘焙产物后应确认能被解析；若 glob 排除清单或新鲜度守卫要求显式登记，再补明确条目。不改变 Usharp 核心零 UniversalReference 的边界。

---

## 8. 分批实施与验收

> 下列验证命令是实施期建议，不代表已执行。实际构建/测试必须按用户的构建窗口和 `invoke-verify` 安排逐批申请；同一区分力命题不重复执行。

### B0 · 行为基线与回归网

**修改：**

- `Environment/CentralTest/Frame/CSharpTest/Operation.Tests/DataCenter.Tests/`
- `Environment/CentralTest/Frame/CSharpTest/Operation.Tests/Declarative.Ledger.Tests/`
- `Environment/CentralTest/Project/Plug/AgentTest/Agent.Launcher.Tests/Node/`

新增或补齐：

1. 同 `EdgeId` 时 observed 覆盖 declared；
2. 多条平行边的拓扑入度正确；
3. 自环返回 `Skipped/cycle-detected`；
4. `a.out` 与 `out` 匹配，`out` 不应误匹配 `without`；
5. MaxNodes 含根、MaxDepth 根为 1、截断状态与 reason；
6. 多 Label 边键不冲突，Iteration 旧边键不能误判重复；
7. `dependsOn + derives` 只生成一次边；
8. 同一产品同时有直接 derives 边和原始 shorthand 时必须报重复，不得静默覆盖；
9. GraphQuery.Diff 能发现边字段或端点变化，而不仅是版本变化；
10. 幂等键四种实现的现状样本清单，只报告、不修改数据。

**完成判据：** 测试能分别锁定当前行为与已确认的缺陷修复预期；基线报告落档。未获放行不执行。

### B1 · 建立 GraphKernel

> 结构更新：独立 `GraphKernel.csproj` 已在 B2/B3 完成后并入 `GraphFoundation/Kernel`；本节保留首批实施名称，当前文件位置和依赖以第 3.1、3.2 节为准。

**新增：** 第 3.1 节所列 Kernel 源文件（最初为独立工程，现并入 GraphFoundation）。

**修改：** `Frame/CsharpPrj/modules.json`、共享烘焙清单、必要的模块路径生成结果。

**测试：** 在 `Environment/CentralTest/Frame/CSharpTest/Operation.Tests/DataCenter.Tests/` 新增 `GraphKernelRulesTests.cs` 与纯算法测试文件，覆盖 B0 中所有不依赖 DataCenter 类型的案例，并额外验证空图、未知根、环、平行边、确定性顺序。若 Kernel 被 DataCenter 以外的多个平台消费，B7 再将这些纯算法测试迁到独立 `GraphKernel.Tests`；B1 不新建测试工程和解决方案接线。

**完成判据：** Kernel 无 IO、无第三方、无 DataCenter/Usharp 词汇；生成路径可解析。

### B2 · 收拢关系图与 GraphFoundation 拓扑

**修改：**

- `DeclarativeLedger/Rules/LedgerRelationGraph.cs`
- `DataCenter.Standards/StandardRelations.cs`
- `GraphFoundation/Topology/Topology.cs`
- `GraphFoundation/Navigation/GraphNavigationExtensions.cs`
- 对应 csproj 与框架守卫

**删除：** 三处各自的 `Impact` BFS、邻接索引构建和 Kahn 主循环。

**完成判据：** 原有 `LedgerRelationGraphTests`、`StandardRelationsTests`、GraphFoundation 相关测试通过；输出排序差异仅出现在适配层且有测试固定。

### B3 · 统一 DataCenter 边视图、遍历和拓扑

**新增：** `DataflowEdgeSet.cs`。  
**修改：** `GraphQuery.cs`、`RecomputePlanner.cs`、`LineageProjector.cs`、Core csproj。

**删除：** `GraphQuery.DataEdges/IsData/Matches`、`RecomputePlanner.AllEdges/IsDataEdge/MatchesField/Topological` 及私有 DFS/BFS 主循环。

**完成判据：**

- `Impact` 与重算计划仍同源；
- 观测边更新无需重建 planner 即可在下次查询可见；
- 自环不再被忽略；
- 预算和环状态不被放宽；
- 现有 `DataflowQueryTests`、`DataflowRecomputeTests`、`InvalidationDiffTests` 通过。

### B4 · 统一声明原语与幂等键口径

**修改：**

- `DeclarativeGraphComposer.cs`
- `IterationDeclarationSource.cs`
- `StandardConsistency.cs`
- `UsharpProductGate.cs`
- `TopologyLineage.cs`
- 各工程引用

**删除：** 重复正则、字段循环、分词/词表副本、`derives` 分隔符副本。

**完成判据：**

- 通用规则只有 Kernel 一份；
- 各域诊断编码和文案保持；
- C16 角色/入字段、Iteration 层闭包仍在域内；
- 幂等键基线差异已经用户确认；
- 未通过新增白名单或放宽判据消除非预期存量问题。

### B5 · 收拢血缘降级与 dependsOn

**修改：**

- `DeclarativeGraphComposer.cs`
- `DeclarativeTopologyLineage.cs`
- `ProductGraphDeclarationSource.cs`
- `AgentGraphComposition.cs`
- `ProductDeclaration` / `DataProductSpec` / `DeclaredGraphFingerprint`
- Iteration 产品目录（仅按已确认的真实依赖裁决修改）

**完成判据：**

- `GraphWiring.Build` 是唯一合成入口；
- Agent 不再二次 Project lineage；
- 每条 shorthand 只产生一组 canonical 边；
- `dependsOn` 不再被任何查询直接解释；
- 重复边显式报 D09；
- 产品图测试、Agent Launcher 测试和 DataCenter 全量图测试通过。

### B6 · Diff 统一与旧实现删除

**修改：** `GraphQuery.Diff`、`DeclarativeGraphComposer.Diff`、指纹与兼容属性。

**删除：**

- `DataProductSpec.DependsOn` 的图语义及兼容包装；
- 已无调用的旧 lineage 探测代码；
- 私有重复正则、匹配器、遍历器；
- 失效注释和“唯一实现”虚假声明。

**完成判据：** 全仓搜索不到第二份同算法实现；公共 `IGraphQuery` 签名不变；跨代 Diff 能报告产品/边完整形状变化。

### B7 · 防回退门禁与文档收尾

增加结构守卫，扫描以下模式：

- DataCenter 内再次出现 `DeclaredEdges` 与 `ObservedEdges()` 手工合并；
- `GraphQuery`/`RecomputePlanner` 再写字段后缀匹配；
- Standards/Iteration/Usharp 再声明幂等词表或 `derives` 分隔符；
- Agent 在 `GraphWiring.Build` 后再次调用 `DeclarativeTopologyLineage.Project`；
- 新代码直接遍历 `DependsOn` 计算影响面；
- `GraphFoundation.Kernel` 出现领域命名空间或新增 IO/第三方依赖。

守卫应针对明确文件和语义模式，避免把合理的适配层调用误判为重复。

最后更新既有数据流图文档中“当前实现位置”和本计划状态；不新建第二份总体设计。

---

## 9. 明确不合并的内容

| 对象 | 处理方式 | 原因 |
|---|---|---|
| `StandardNodeWalk` / `ExprStandardWalker` | 保留 | 已成为标准表达式树唯一子槽遍历；不是产品图 |
| `ProductGraphDocument` 与 `StandardJson.ReadProducts` | 不合并解析器 | 分别读取 Usharp 生成产物和标准台账，字段格式、阶段、错误策略不同 |
| `GraphRegistry` / `TierStateProjector` | 保留 | 负责 CSG 注册与运行时状态投影，不是依赖闭包算法 |
| `RelationKind`、C16 角色规则、Iteration 层闭包 | 保留在域内 | 属于业务语义，不是通用图机制 |
| `CoreGraph` 存储/事务/事件/快照 | 留在 GraphFoundation | 与 DataCenter 只读声明图职责不同 |
| `LoopDecision` | 不纳入本次图重构 | 是状态审计扩展，不是图逻辑 |

---

## 10. LoopDecision 引用清单（附录）

### 10.1 工程与构建

- `DataCenter.slnx` 纳入项目；
- `DataCenter.csproj` 聚合引用；
- `Projects/BuildFramework/Graph/props/FrameBinaryRefs.props:56-62` 提供 DLL；
- Agent 在 `Projects/Plug/Agent/Directory.Build.props:90-96` 全局开启 `UseDataCenterBinaries`，由 `Directory.Build.targets:8-13` 导入。

### 10.2 生产调用链

唯一已确认的生产用途是 **Agent 每轮写决策快照**：

```text
AgentRunner.Assembly.cs
  → RunnerPorts.DecisionCenter
  → AgentRunner.RecordDecisionAsync
  → DecisionCenter.Record
  → LayeredStoreClient
  → Session: decision.latest
```

关键位置：

- `AgentRunner.cs:101-104`：`new DecisionCenter(StateCenter?)`；
- `AgentRunner.cs:660-666`：注册 `OnRoundDecision = RecordDecisionAsync`；
- `AgentRunner.Persistence.cs:61-94`：写入 Decision/Word/Eval/Error/Reason/Source；
- `DecisionCenter.cs:36-50`：`Record` 与 `Recent`。

未发现 Agent 或其他生产代码调用 `DecisionCenter.Recent`。仓内可确认的 `Recent` 调用在测试中；不能排除仓外消费者按相同 StateKey 读取。

### 10.3 LoopStateStore 与边界

- 仓内 `new LoopStateStore(...)` 仅见于 `StateHoldDriven.Tests/LoopStateStoreTests.cs`；
- 注释提到的 `StateDrivenRoundLifecycle` 在本仓未找到实际实现或生产调用；
- `Check-AgentDecisionCoreBoundary.ps1` 禁止 Agent 接 `LoopStateStore`、`CoreStateView` 和显式程序集引用；
- 当前允许的边界是：Agent 只经 `DecisionCenter.Record` 写审计快照，不把 LoopStateStore 作为第二套确定性核心状态。

`Share.TaskStatusPool.Loops.LoopDecision` 枚举被 LoopFold、Agent 等大量逻辑使用，不能与 `DataCenter.Extensions.LoopDecision` 程序集混为一谈。

---

## 11. 待确认的两个策略点

实施前只需确认以下默认裁决；确认后 B0–B6 不再逐批询问相同问题：

1. **bare `dependsOn`：** 采用“必须有真实显式依赖边，否则删除该提示”的严格方案；不自动猜字段、不用归属边凑数。
2. **幂等键：** 采用统一词元精确匹配及合并词表；先报告存量差异，再阻断。若希望完全保持现有 C17 四项最小词表，也必须删除其他词表并明确接受覆盖范围缩小，不能保留多套规则。

其余 API 兼容、自环按环处理、观测边覆盖声明边、Diff 使用完整形状比较，按本文默认执行。

---

## 12. 实施记录

### 2026-12-04 · B0/B1

已落盘：

- `Frame/CsharpPrj/BasicMethod/GraphKernel/`：工程、图弧/遍历/拓扑/关系闭包、字段与幂等键规则。
- `modules.json`、`Frame/generated/ModulePaths.generated.props`、`BasicMethod.csproj`、`CsharpBakeRefs.props` 接线。
- `DataCenter.Tests` 新增 `GraphKernelRulesTests`，并在 Query/Recompute/DeclarativeGraph 测试中补充回归。
- 冻结验证计划：`Data/Tests/graph-kernel-b0-b1.verify-plan.json`（临时执行产物，不作为交付文档）。

验证事实：

1. 第一次 Invoke-Verify：CsharpPrj 编译失败，原因是 `allNodes.Count` 方法组误用；已改为 `allNodes.Length`。
2. 第二次 Invoke-Verify：CsharpPrj 烘焙和 `GraphKernel` 编译成功；测试工程编译失败。新增测试的 `IReadOnlyList` 断言参数已修正，Recompute 的 `Product` 辅助方法已补齐出字段参数。
3. 同一测试工程中的既有 `InstanceStateDataCellTests.cs` 因 `InstanceStoreDataCell` 已迁至 Agent.DataCenter、构造函数要求 `IInstancePort` 而无法编译。经用户明确授权，仅修改该测试：复用现有 `PlaneInstancePort(InMemoryInstanceStore)`，并用别名固定原有 `DataChangeKind`；未改产品代码。
4. 定向测试首次执行结果：39 项中 34 通过、5 失败。`GraphKernelRulesTests` 11 项全部通过；失败项正好是自环、归属预算、多标签边键、D06 易变键和完整 Diff 五条未来行为断言，没有额外回归。

B1 完成，进入 B2。

### 2026-12-04 · B2/B3

已落盘：

- `RelationGraphCore` 泛型化以保留各域原始边类型，并保留非泛型字符串便捷形式。
- `LedgerRelationGraph`、Standards `RelationGraph` 已删除私有邻接索引与 BFS，改为内核薄适配；公共 API 不变。
- `GraphTopology.TopologicalSort` 的 Kahn 主循环已委托内核，保留原节点枚举顺序与 `CycleNodes` 剩余集语义；`BuildAdjacency` 仅保留 DFS 所需邻接表，删除已无调用的入度分支。
- `GraphFoundation` 使用 ProjectReference；`DeclarativeLedger` 保持零程序集 ProjectReference，仅使用 Kernel 烘焙引用和 `ReferenceOutputAssembly=false` 顺序边；Standards 增加 Kernel 烘焙引用和顺序边。
- B3 新增 `DataflowEdgeSet`：声明边与 observed 边按 EdgeId 实时合并，仅保留 `data.derives` / `data.aggregates`。`GraphQuery` 的字段血缘和归属遍历、`RecomputePlanner` 的根选择/BFS/Kahn 已改用 Kernel；自环按环处理，根计入节点预算，环优先于截断。
- `LineageProjector` 未改用合并边视图：CanonicalForm 仍需分别保留 declared / observed 证据，且投影覆盖所有边族。

验证事实：

1. 冻结计划 `Data/Tests/graph-kernel-b2-b3.verify-plan.json`。首次编译发现 `RelationGraphCore<TEdge>` 为 sealed，无法由非泛型便捷类继承；已改为可继承类。第二次 Invoke-Verify 中 CsharpPrj / DataCenter 权威烘焙及两个测试工程均编译成功，但在测试执行前因 `Agent.Launcher.dll` 测试装载面不一致被阻断。
2. 经运行器 `-SyncTestFace` 整铺 14 件后，DataCenter.Tests 208 项：203 通过、4 失败、1 跳过；Declarative.Ledger.Tests 99 项：96 通过、2 失败、1 跳过。图相关新增/修改断言中，B3 的自环、预算、并行边、观测覆盖、字段匹配、环状态和多根预算均通过；当时剩余的图相关失败为 B4 D06 易变键、B6 完整 Diff，以及多标签边 Id 新测试。后者经核实并非产品缺陷：当前 `EdgeIdOf` 已包含 Label，失败仅因测试期望把手写边族写成 `derives`，而权威常量为 `data.derives`；测试期望已改用真实 Id 字面量 `alpha.raw|data.derives|beta.view|first/second`。
3. 另外三项失败为：`ReadModelHostTests.Read_SameVersion_HitsCache_SecondCallDoesNotProject`、`LedgerEnumPlanTests.Apply_SecondEditRelocatesAfterFirst`、`LedgerFrameworkGuardTests.ExportedSurface_IsStable`。前两项的产品实现及对应测试不在本批改动面；缓存失败可定位为 `ReadModelHost.CacheKey` 值类型被装箱后交给基于 `ConditionalWeakTable` 的 `VersionedSnapshotCache`，不同装箱对象无相同引用身份。导出面差集为 19 个既有 Reconcile/Health 公开类型，本批未给 Ledger 增加公开类型。未修改这些范围外实现，也未登记 known-fail。
4. `DataCenter.Standards.Tests.StandardRelationsTests` 6 项全部通过。GraphFoundation 已随 CsharpPrj 解决方案编译；未找到直接针对 `GraphTopology` 的独立测试工程，因此不宣称其未覆盖的 DFS / 连通分量 / 最短路径已有专项测试。
5. 删除 Foundation 入度死分支后，`Build-Product` 曾在 Usharp 闭包因 GraphFoundation 作用域陈旧触发 BAKE001；改经 `Bake-CsharpPrj.ps1` 完成权威烘焙、manifest/stamp 与构建身份刷新，CsharpPrj 188 个程序集和 DataCenter 均为 0 错误。
6. 多标签边 Id 测试修正期望后单独复跑通过。`Agent.Launcher.Tests.InvalidationDiffTests` 2 项全部通过，字段级失效集与声明血缘对拍未回归。

### 2026-12-04 · GraphKernel 并入 GraphFoundation

按用户明确要求，将原 `BasicMethod/GraphKernel` 的 5 个源文件迁入 `BasicMethod/Map/GraphFoundation/Kernel`，命名空间统一为 `GraphFoundation.Kernel`，算法内容不变。删除独立 `GraphKernel.csproj`、`BasicMethod.GraphKernel` 程序集及烘焙项；`modules.json` 重新生成后为 180 个模块。

DataCenter Core/Standards、DeclarativeLedger、DataCenter.Tests 均改为引用 `GraphFoundation.dll`。Ledger 仍保持零程序集 ProjectReference，仅保留 `ReferenceOutputAssembly=false` 的 GraphFoundation 顺序边；框架守卫同步更新。旧权威输出与测试装载面中的 `BasicMethod.GraphKernel.*` 已删除，防止旧副本被误加载。

验证事实：

- CsharpPrj 解决方案编译 0 错误（35 个既有警告），权威 manifest 记录 182 个程序集；反射确认 `GraphFoundation.dll` 同时包含 `GraphFoundation.Kernel` 与原有 `GraphFoundation.Topology` 类型，旧 `BasicMethod.GraphKernel` 命名空间不存在。
- `GraphKernelRulesTests|DataflowQueryTests|DataflowRecomputeTests` 共 31 项：30 通过，唯一失败为已登记的 B6 `Diff_SameVersionButFieldAndEdgeShapeChanged_ReportsChanges` 未来断言，无新增失败。
- 首次整包收尾发现 `DataCenter.Standards.dll` 未随解决方案重编且晚于其工程文件；`Build-Product -TargetIds datacenter` 随后完成 DataCenter 全部 10 个工程及 Agent 消费闭包，均为 0 错误。为更新工程注释造成的时间戳，最后再经 `Bake-CsharpPrj.ps1` 刷新 CsharpPrj 指纹，并再次执行 DataCenter 目标；DataCenter、Agent 闭包均为 0 错误。
- 逐文件与 Git 索引中的移动前版本比较，5 个 Kernel 源文件除 `BasicMethod.GraphKernel` → `GraphFoundation.Kernel` 外内容一致（忽略行尾与末尾换行），算法未改。
- `StandardRelationsTests` 6/6 通过；Ledger 的 `LedgerRelationGraphTests` 与修改后的 `Csproj_HasNoProjectReference`、`Sources_ReferenceNoConsumerNamespace` 共 8/8 通过（测试装载面同步 49 件后执行）。
- Agent 失效集两次复跑均未进入测试：其他并行 `Invoke-Verify` 更新权威 provenance，Agent 工程的全量 BAKE001 判定失败；第二次还遇到 CentralTest `SpecSourceGen.TaskHost.dll` 被其他 .NET Host 进程锁定（MSB3021/MSB3027）。只读分程序集检查中，`GraphFoundation`、`BasicMethod.Declarative.Ledger`、`DataCenter.Core`、`DataCenter.Standards` 均为 Fresh；因此全量阻断不归因于本次合并。未终止其他进程、未清理其锁、未使用跳过新鲜度参数，Agent 失效集在本节点记为“未复跑”，不记为测试通过或失败。
