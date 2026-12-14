# 编排计算的语义无关通用化重构方案

> 配套文档：`REFACTOR-AUDIT.md`（原语收敛与分层审计）、`DECLARATIVE-REFACTOR.md`（命令式 → 策略表 + 求解器）、`FRAMEWORK-INTEGRATION.md`（三条落位链与两套口径整合）、`DECLARATIVE-REMAINING.md`（剩余步骤与暂缓项）。
> 本文回答一个更上层的问题：**把"调度各阶段、传递中间产物、收集诊断、重试兜底、派生随机流"的编排控制流，从房间/门/墙/建筑等布局语义中剥离出来，抽象成一套与领域无关（domain-agnostic）的通用生成管线内核；布局域退化为接入该内核的一套阶段实现、规格数据与策略适配器。**
> 状态：架构规划稿；任何落地步骤均受既有底线约束（bit-exact 摘要、等价抽取优先、纯函数、公开 API 不变、两套模型未锁回归前不强合并）。

---

## 1. 定位与边界

### 1.1 本文与既有文档的分工

| 文档 | 抽象层次 | 解决的问题 |
| --- | --- | --- |
| `REFACTOR-AUDIT.md` | 代码层 | 重复原语、死代码、巨型文件拆分 |
| `DECLARATIVE-REFACTOR.md` | 布局域内 | 排布规则命令式分支 → 策略表 + 统一求解流水线 |
| `FRAMEWORK-INTEGRATION.md` | 布局域内 | 三条落位链、两套抽取/避让口径整合成一套域内框架 |
| **本文** | **编排控制流层** | **调度骨架本身与布局语义解耦：通用管线内核 + 领域适配包** |

既有整合仍默认"内核就是布局生成器"：阶段顺序、产物名、角色、错误码、流名都写死在布局流程里。本文是在这些分层与策略表之上的**再上一层**——把编排骨架抽成可被其他程序化生成/分配/调度问题复用的中性引擎，布局只是它的第一个接入域。

### 1.2 什么是这里的"编排计算"

编排计算 ≠ 几何计算或选件计算。它指**控制流层面**的计算：

1. **阶段调度**：按什么顺序跑哪些步骤，前一步产物如何交给后一步；
2. **上下文传递**：各阶段共享的中间状态（房间、门、墙、物件、锚点、分配结果、禁区）放在哪里、如何不可变更新；
3. **重试与兜底**：失败判据、派生流重试、best-of 选择、空计划兜底、重试备注；
4. **诊断收集**：分级（error / warning / info）收集、阻断条件、诊断码归属；
5. **随机上下文**：seed → 互不干扰的派生序列，按相位/实体取流；
6. **候选编排骨架**：生成 → 过滤 → 打分 → 落位的循环控制；
7. **校验与摘要钩子**：不变量按序执行、哪些产物进结构/内容摘要。

几何谓词、加权抽取、亲和打分、墙体切洞等**领域算法**不属于编排计算，留在布局适配层。

### 1.3 目标形态一句话

> 内核只认识「上下文黑板、阶段、策略端口、诊断通道、随机作用域、校验/摘要钩子」；所有"房间是什么、门怎么选、入口撤离是谁、哪些码可重试"都由布局域通过端口注入。换一个生成域（如纯道具布置、关卡点位排布、编队生成）时，内核原样复用，只换阶段实现与规格。

---

## 2. 现状编排全景（核实于 2026-12-14）

### 2.1 主入口数据流

```
LayoutConfig
  │  normalizeLayoutConfig（补缺省、规整区间）
  ▼
validateLayoutConfig ── error ──▶ emptyPlan（仍带双摘要）
  │ 通过
  ▼
重试循环（MAX_ATTEMPTS = 4，派生流 `${seed}#retry-N`）
  │
  ├─ 分支 A：config.groups 存在 ──▶ buildClusterGraph（簇群/多层路径）
  │
  └─ 分支 B：退化路径
        主线生长 → 走廊 → 支线（3 基点各试一次取最多）→ 撤离角色
        → 房间对象 → 邻接收集 → 选门 → 门归属 → 建墙
  ▼
finishPlan（两条路径共用收尾链）
  program 分配 → purpose 分配 → 区域索引/选择 → 禁区盒
  → 自动排布 或 模板件 + 散件 → 锚点 → 大门锚点外移
  → 结构/内容双摘要 → 标签回填 → 计划拼装 → validateLayout 复检
  ▼
LayoutPlan
  ▼
layoutToSceneDecl（固定顺序实体族映射）→ SceneDecl
```

### 2.2 编排阶段溯源表

| # | 阶段 | 现状位置 | 输入 | 产出 / 回写 | 消耗随机流 | 诊断码（域） |
| --- | --- | --- | --- | --- | --- | --- |
| S0 | 配置规范化 | `config/normalize.ts` `normalizeLayoutConfig` | 原始 `LayoutConfig` | `NormalizedLayoutConfig` | 无 | — |
| S1 | 配置校验 | `config/validate.ts` `validateLayoutConfig` | 归一化配置 | 诊断包；error 阻断 | 无 | `Config*` 系列 |
| S2 | 重试调度 | `generation/graph.ts` `generateLayout / needsRetry` | 配置、网格 | 选中的一次计划；重试备注 | 派生 salt | `Retried`；可重试集 `PathShort/GroupShort/MissingEntry/MissingExit/PlanEmpty/LevelUnreachable` |
| S3a | 簇群生长编排 | `generation/clusters.ts` `buildClusterGraph` | 配置、网格、流、邻接余量 | rooms/doors/walls/groups/openings/zone/programs/purposes/stairs/floors/clusters | groups / spaces / doors / facade / `random` | `GroupShort/LevelUnreachable/DoorNarrow` 等 |
| S3b | 退化生长编排 | `generation/graph.ts` `buildLayout` | 配置、网格、流 | seeds → rooms/doors/walls | rooms / doors | `PathShort/BranchShort/DoorNarrow` |
| S4 | 内容程序分配 | `assignment/programs.ts` `assignContentPrograms` | 房间、程序表、流 | 房间回写 program；`byRoom` 表 | `random`（`content/program/<roomId>`） | 程序相关 |
| S5 | 用途身份分配 | `assignment/purposeAssign.ts` `assignPurposes` | 房间、用途表、邻接表、流 | 房间回写 purpose；`byRoom` 表 | `random` | 用途相关 |
| S6 | 内容区域划分 | `generation/regions.ts` `buildRegionIndex / selectContentRegions` | 房间/墙/门/楼梯/层 | 选中区域、区域倍率、禁区盒 | 配置规则 | 区域相关 |
| S7a | 自动排布编排 | `generation/autolayout.ts` `runAutoLayout` → `autoplace.ts` `planAutoProps` | 房间、门、资产、骨架、主题、用途、禁区 | props + anchors + 诊断 | 相位流 / `random` | `PropNoSeat/PropCoverageBudget` 等 |
| S7b | 模板 + 散件编排 | `generation/template.ts` `pickTemplate/placeTemplateProps/placeScatterProps` | 房间、模板表、装饰表、门 | props；模板 id 回写房间 | templates / decor | `TemplateNoFit/PropBlocksDoor` 等 |
| S8 | 锚点编排 | `generation/anchors.ts` `placeAnchors` | 房间、门、配置、流、物件占地 | anchors | loot / spawn | `AnchorOutOfRoom/AnchorCrowded` |
| S9 | 大门锚点外移 | `generation/autolayout.ts` `gateAnchors` | 锚点、场地、房间、进深 | 外移后的锚点 | 无 | — |
| S10 | 摘要计算 | `plan/digest.ts` `structureDigest / contentDigestOf` | 结构产物 / 内容产物 | 两条摘要 | 无（纯函数） | — |
| S11 | 计划复检 | `validation/validate.ts` `validateLayout` | 拼装后的计划 | 追加诊断 | 无（纯判定） | `RoomOverlap/Disconnected/DoorOutsideWall/...` |
| S12 | 场景桥接编排 | `scene/assemble.ts` `layoutToSceneDecl` | 计划、选项 | SceneDecl（有序实体族节点） | 无 | — |

### 2.3 已成型、可直接复用的中性能力

下列部分已经与布局语义弱耦合，是内核抽取的现成原料：

- **诊断通道**：`scene-framework` 的 `DiagnosticBag / Diagnostic`（分级、merge、toArray）本身通用；布局只提供码表。
- **随机作用域**：`random/sceneRandom.ts` 的路径树派生（`at(path)` 纯函数 hash、缓存、子作用域）已是通用 RNG 树；耦合点仅在 `random/registry.ts` 的根名登记表。
- **加权抽取器**：`assignment/assets/weight.ts` `weightedPick<T>` 已是通用泛型抽取器，权重函数注入。
- **几何谓词**：`geo/rect.ts`、`geo/spatial.ts` 是纯数学，与领域无关。
- **候选四步骨架雏形**：`autoplace` 已形成"候选池 → 座位枚举 → 评分排序 → 落位"主干（见 `FRAMEWORK-INTEGRATION.md` §4.3），但仅 autoplace 一条链成型。

---

## 3. 语义耦合点解剖

把现状编排控制流逐段拆开，标注**通用骨架**与**布局语义耦合点**。耦合点即通用化重构需要剥离、上提为端口/数据的位置。

### 3.1 阶段顺序与分支选择写死在命令式流程里

| 耦合点 | 现状位置 | 语义内容 | 通用化方向 |
| --- | --- | --- | --- |
| 主流程顺序硬编码 | `graph.ts` `generateLayout → buildLayout → finishPlan` | 规范化→校验→生长→门墙→内容→锚点→摘要→复检的顺序以函数调用顺序固定 | 阶段注册表 + 依赖声明，管线按拓扑序调度 |
| 双路径分支硬编码 | `graph.ts:104` `if (config.groups)`；`finishPlan` 内 `if (!useAuto)` | 簇群/退化、自动排布/模板散件两条路径由配置字段分叉 | 分支条件与路径选择下沉为路由策略（route predicate），内核只执行选中的阶段序列 |
| 阶段产物具名直传 | `finishPlan` 形参 `rooms/doors/walls/parts`，逐字段拼装 `LayoutPlan` | 阶段间以具名领域对象传递，产物名与领域类型绑定 | 类型化上下文黑板（key 注册、按端口读写），阶段不直接互引具体字段 |
| 收尾链顺序依赖随机流顺序 | `finishPlan` 中 program → purpose → region → auto/template → anchor 的先后 | 顺序同时是"数据流依赖"和"随机消耗顺序"，二者缠在一起 | 上下文只表达数据依赖；随机消耗顺序由阶段注册顺序显式声明并锁定 |

### 3.2 角色语义贯穿编排

| 耦合点 | 现状位置 | 语义内容 | 通用化方向 |
| --- | --- | --- | --- |
| 房间角色枚举 | `plan.ts` `LayoutRole`（entry/main/branch/exit/corridor）；`graph.ts` 生长时打 role | 角色驱动生长目标、撤离选取、校验、锚点词表 | 角色退化为域标签字符串；角色规则（优先级、归属条件）为域策略，内核不认识角色含义 |
| 入口/撤离选取 | `graph.ts:213–227`、`clusters.ts:199–222` | 离入口最远、贴撤离侧、同房兜底等规则 | 选择器作为注入策略（`pickAnchorEntities`），内核只提供"候选集合 + 度量 + 选择钩子" |
| 角色进入结构摘要 | `digest.ts` 剥离 `contentKey/purposeId`，保留 role 等 | 摘要白名单是领域知识 | 摘要字段白名单由域以 `DigestHook` 声明 |

### 3.3 重试与诊断与领域码表耦合

| 耦合点 | 现状位置 | 语义内容 | 通用化方向 |
| --- | --- | --- | --- |
| 可重试错误码集合 | `graph.ts:83–91` `RETRY_ON_ERROR` | 哪些 error 属"结构没长成形"可换流重试，哪些属"内容/配置问题"不重试 | 重试谓词由域注入：`retryable(diagnostic) => boolean`；内核只实现"跑 → 判据 → 换 salt 再跑 → best-of" |
| 重试 salt 形态 | `graph.ts:99` `${seed}#retry-${attempt}` | salt 拼接规则 | 域提供 `saltFor(seed, attempt)`；内核只接受派生后的 seed |
| 诊断码表 | `diagnostics.ts` 全表 | 布局专属稳定码与前缀 `layout/` | 内核只定义严重级别与通道；码表、前缀、消息模板归域 |
| 阻断条件 | `generateLayout` 配置 error 即空计划；`needsRetry` 按码判定 | 哪些诊断阻断生成 | 阻断/重试/仅记录三级策略由域配置 |

### 3.4 随机流名与相位划分耦合

| 耦合点 | 现状位置 | 语义内容 | 通用化方向 |
| --- | --- | --- | --- |
| 命名流与相位流 | `util/streams.ts` `LayoutStreamName`、getter 路径表 | rooms/doors/groups/spaces/facade/templates/loot/spawn/decor/building | 流名注册表由域提供；内核提供"seed → RNG 作用域树"与惰性取流机制 |
| 根路径登记表 | `random/registry.ts` `STREAM_ROOTS` | layout/loot/spawn/decor/building/content/terrain/art/fx/rt | 根表域注册；`isRegistered/streamRootOf` 为中性校验器 |
| 实体子路径 | `streams.random.at("content/program/<roomId>")`、`layout/spaces/<level>` 等 | 按实体/层派生子流 | 内核提供 `scope(child)` 派生；路径段由域命名 |

### 3.5 领域约束与校验耦合在编排循环中

| 耦合点 | 现状位置 | 语义内容 | 通用化方向 |
| --- | --- | --- | --- |
| 生长几何约束 | `grow.ts`、`rooms.ts`：共边生长、最小重叠格、错位穷举 | 空间邻接规则 | 域阶段实现；内核不涉及格/矩形概念 |
| 计划不变量集合 | `validation/validate.ts` 顺序执行：越界、重叠、门宽、共边、连通 BFS、房内、墙段合法 | 一组领域谓词 | 校验器内核按序跑注入的谓词列表；每条谓词是域实现 |
| 连通性模式分叉 | `validate.ts:118` 有组/开口时改走逐组校验 | 结构模式判定 | 模式选择为域谓词；内核提供 BFS 连通分量原语（中性图遍历） |

### 3.6 配置覆盖与装配分支耦合

| 耦合点 | 现状位置 | 语义内容 | 通用化方向 |
| --- | --- | --- | --- |
| 三层覆盖链 | `normalize.ts` / `archetype.ts` / `autoplace.ts`：默认 → 角色原型 → 逐房 | 缺省与兜底优先级 | 域规格解析；内核可提供通用 `resolveOverlay(layers, key)` 归约器（顺序由域声明） |
| 实体族映射顺序 | `assemble.ts:29–37` 固定 floor→surface→wall→door→prop→group→gate→stair→anchor | 桥接编排顺序与实体族 mapper | 映射阶段注册表；内核按序调用注入的 mapper 列表，维护落点表（matrix/locs） |
| 外壳/层/楼梯装配分支 | `clusters.ts` 每层循环、多层分支 | 竖向装配规则 | 域装配阶段；内核不认识楼层/楼梯 |

---

## 4. 目标架构：内核层 + 适配层

依赖方向单向，禁止反向引用；内核零领域类型、零 THREE、零 DOM、零全局随机；随机只经注入的作用域。

```
┌─────────────────────────────────────────────────────────────────┐
│ 布局适配层（domain adapter）                                       │
│  布局阶段实现 · 角色规则 · 流名/码表注册 · 几何谓词 · 实体族 mapper  │
│  LayoutConfig / LayoutPlan 域契约 · 现有 geo/doors/assignment/...  │
├─────────────────────────────────────────────────────────────────┤
│ 通用编排内核（domain-agnostic engine）                              │
│  Context 黑板 · Stage/Pipeline · RetryPolicy · RandomPort          │
│  CandidatePipeline · ValidatorRunner · DigestHook · DiagnosticPort  │
└─────────────────────────────────────────────────────────────────┘
```

### 4.1 分层职责

| 层 | 职责 | 不允许出现 |
| --- | --- | --- |
| **内核 `engine/`** | 阶段注册与拓扑调度、上下文读写、重试/兜底循环、随机作用域装配、候选四步骨架、校验器顺序执行、摘要钩子装配、诊断通道 | 房间/门/墙/锚点/建筑/loot/spawn 等任何领域名词；领域几何；领域阈值 |
| **布局适配层** | 实现各布局阶段；提供角色/选边/选房策略；注册流名与诊断码表；提供几何谓词与实体族 mapper；持有 `LayoutConfig/LayoutPlan` 契约 | 重写调度循环、自行实现重试/摘要骨架 |

### 4.2 内核与现有模块的归置关系

- 内核不新造一套随机/诊断/加权：直接复用 `scene-framework` 的 `Rng / DiagnosticBag` 与现有 `SceneRandom`、`weightedPick`，内核只包一层调度与上下文。
- 现有 `geo/`、`doors/`、`assignment/`、`ground/`、`roof/`、`modular/` 全部留在适配层；本文不改动其算法。
- 现有 `generation/graph.ts`、`clusters.ts`、`autoplace.ts` 的编排体，按 §6 映射为"阶段记录 + 域策略"，函数体等价搬迁。

---

## 5. 内核抽象设计（类型签名规划）

> 以下为规划稿类型；泛型参数表达"内核不持有领域具体类型"。落地时优先以接口 + 泛型约束实现，避免在阶段签名里引入 `LayoutPlan`。

### 5.1 上下文黑板 `GenerationContext`

阶段间产物不通过具名形参互传，而写入类型化黑板；每个产物以注册过的 key 存取，不可变更新（阶段返回新上下文或局部回写）。

```ts
/** 类型化产物键：域侧注册 key 与值类型的对应表。 */
interface ContextKeys {
  // 示例由布局域在适配层声明：
  // rooms: readonly LayoutRoom[];
  // doors: readonly LayoutDoor[];
  // walls: readonly LayoutWall[];
  // props: readonly LayoutProp[];
  // anchors: readonly LayoutAnchor[];
  // config: NormalizedLayoutConfig;
}

interface GenerationContext<K extends ContextKeys = ContextKeys> {
  /** 读产物；未注册/未产出返回 undefined。 */
  get<T extends keyof K>(key: T): Readonly<K[T]> | undefined;
  /** 回写产物（不可变语义：阶段结束时统一提交）。 */
  set<T extends keyof K>(key: T, value: Readonly<K[T]>): void;
  /** 域侧私有袋：放阶段临时状态（如组状态、占用表），不进摘要。 */
  scratch(): Map<string, unknown>;
  /** 诊断通道句柄。 */
  diagnostics(): DiagnosticChannel;
  /** 随机作用域句柄。 */
  random(): RandomPort;
  /** 快照：供重试回滚到上一稳定上下文。 */
  snapshot(): this;
}
```

**要点**：内核不认识 `rooms/doors` 的含义，只按 key 读写；key 表由适配层声明。临时状态（如 `GroupState`、全局同款计数）走 `scratch()`，不污染产物契约。

### 5.2 阶段与管线 `Stage / Pipeline`

```ts
interface StageInput<C extends ContextKeys> {
  ctx: GenerationContext<C>;
  // 域注入的策略与服务（见 5.7 端口表），内核不解释其内部结构。
  services: Readonly<Record<string, unknown>>;
}

interface Stage<C extends ContextKeys> {
  readonly id: string;
  /** 声明本阶段读取/回写的 key，供管线做依赖拓扑与缺失检查。 */
  readonly reads?: readonly (keyof C)[];
  readonly writes?: readonly (keyof C)[];
  /** 阶段体：纯函数；可经 services 取域策略，经 ctx.random 取随机。 */
  run(input: StageInput<C>): GenerationContext<C> | void;
  /** 可选：阶段失败是否可被外层重试（默认否）。 */
  readonly retryable?: boolean;
}

interface Pipeline<C extends ContextKeys> {
  /** 注册阶段；later 阶段可声明依赖 earlier 阶段的 key。 */
  register(stage: Stage<C>): this;
  /** 按依赖拓扑 + 注册序执行；短路条件由域策略给出。 */
  run(ctx: GenerationContext<C>): GenerationContext<C>;
}
```

**现状映射**：`finishPlan` 的 program→purpose→region→placement→anchor→digest→validate 段，拆成 7 个 `Stage`；`graph.ts` 的主线→走廊→支线→撤离→门墙段拆为生长编排内的子阶段（或一个域阶段内的有序步骤，按耦合度决定粒度）。

### 5.3 重试策略 `RetryPolicy`

把 `graph.ts` 的重试循环提成通用策略对象，判定与 salt 由域注入。

```ts
interface RetryOutcome {
  readonly accepted: boolean;      // 是否采纳本次结果
  readonly retryNote?: Diagnostic; // 重试备注钩子（对应 withRetryNote）
}

interface RetryPolicy<C extends ContextKeys> {
  /** 最大尝试次数（现状 4）。 */
  readonly maxAttempts: number;
  /** 派生第 attempt 次的 seed；salt 拼接规则归域。 */
  saltFor(seed: string, attempt: number): string;
  /** 是否需要换流重试：遍历诊断，域判定哪些 error 可重试。 */
  retryable(ctx: GenerationContext<C>): boolean;
  /** 多次都不合格时的 best-of 选择器（现状：房间数最多）。 */
  pickBest(candidates: readonly GenerationContext<C>[]): GenerationContext<C>;
  /** 失败兜底：产出空计划/空上下文（现状 emptyPlan 仍带双摘要）。 */
  fallback(ctx: GenerationContext<C>, diagnostics: readonly Diagnostic[]): GenerationContext<C>;
}
```

**现状等价点**：`MAX_ATTEMPTS`、`RETRY_ON_ERROR` 集合、`needsRetry`、`best` 比较、`withRetryNote`、`emptyPlan` 分别落到上述字段/钩子；内核循环只做 `attempt 循环 → 跑管线 → 判 retryable → 换 salt → pickBest/fallback`。

### 5.4 随机端口 `RandomPort`

复用现有 `SceneRandom` 树，内核只暴露中性取流接口；流名/根表由域注册。

```ts
interface RandomPort {
  /** 按路径取一条 RNG；同路径同序列（纯函数派生，缓存）。 */
  at(path: string): Rng;
  /** 派生子作用域。 */
  scope(child: string | number): RandomPort;
}

/** 域侧注册表：合法根路径与相位流名。 */
interface RandomStreamRegistry {
  readonly roots: readonly string[];
  isRegistered(path: string): boolean;
}
```

**现状等价点**：`createLayoutStreams` 的 getter 惰性取流、`registry.ts` 根表、`sceneRandom.ts` 路径树分别下沉；内核不出现 `loot/spawn/decor` 等名字。

### 5.5 候选管线 `CandidatePipeline`

承接 `FRAMEWORK-INTEGRATION.md` §4.3，把"生成 → 过滤 → 打分 → 落位"抽成通用四步骨架，三条落位链（template / sampling / autoplace）以策略接入。

```ts
interface CandidatePipeline<Candidate, Placement, Ctx> {
  /** 1 生成候选：只抽样，不互斥、不排序。 */
  generate(ctx: Ctx): readonly Candidate[];
  /** 2 约束过滤：返回保留的候选；否决理由入诊断。 */
  filter(candidates: readonly Candidate[], ctx: Ctx): readonly Candidate[];
  /** 3 打分排序：分值 -Infinity 表示否决，降序。 */
  score(candidates: readonly Candidate[], ctx: Ctx): readonly Scored<Candidate>[];
  /** 4 落位：按序提交，回填占用/组状态。 */
  place(scored: readonly Scored<Candidate>[], ctx: Ctx): readonly Placement[];
}
```

**现状等价点**：autoplace 的 `buildSeats → 通用过滤 → rankSeats → 落位`已是该骨架雏形；template/sampling 两条链的差异（亲和生成器、避让半径策略、密度权重）以策略记录注入，主干不再分叉。**前置约束不变**：两套避让半径口径、抽取打分链未锁回归前不强合并（见 §8）。

### 5.6 校验器与摘要钩子

```ts
/** 一条领域不变量谓词；内核按注册顺序执行。 */
interface Rule<C extends ContextKeys> {
  readonly id: string;
  check(ctx: GenerationContext<C>, channel: DiagnosticChannel): void;
}

interface ValidatorRunner<C extends ContextKeys> {
  add(rule: Rule<C>): this;
  run(ctx: GenerationContext<C>): readonly Diagnostic[];
}

/** 摘要声明：哪些产物参与结构摘要 / 内容摘要，剥离哪些非结构字段。 */
interface DigestHook<C extends ContextKeys> {
  /** 进入结构摘要的产物 key 与字段剥离表。 */
  structuralParts(ctx: GenerationContext<C>): Record<string, unknown>;
  /** 进入内容摘要的产物 key。 */
  contentParts(ctx: GenerationContext<C>): Record<string, unknown>;
}
```

**现状等价点**：`validateLayout` 的逐段检查变为一组 `Rule`（越界/重叠/门宽/共边/连通/房内/墙段）；`structureDigest` 剥离 `contentKey/purposeId`、`contentDigestOf(props, anchors)` 的白名单变为 `DigestHook`。连通 BFS 作为内核中性图遍历原语提供，邻接关系由域谓词喂入。

### 5.7 诊断端口

```ts
interface DiagnosticChannel {
  error(code: string, message: string, path?: string, data?: Record<string, unknown>): void;
  warning(code: string, message: string, path?: string, data?: Record<string, unknown>): void;
  info(code: string, message: string, path?: string, data?: Record<string, unknown>): void;
  merge(diagnostics: readonly Diagnostic[]): void;
  readonly hasErrors: boolean;
  toArray(): readonly Diagnostic[];
}
```

码表（`LayoutDiagnosticCode` 与 `layout/` 前缀）留在适配层；内核只定义级别与通道形状。

### 5.8 内核服务装配

```ts
interface EngineServices<C extends ContextKeys> {
  readonly random: RandomPort;
  readonly retry: RetryPolicy<C>;
  readonly registry: RandomStreamRegistry;
  // 域策略按名字注入，内核不取语义：
  readonly policies: Readonly<Record<string, unknown>>;
}
```

---

## 6. 布局域适配映射表

现状编排构件 → 内核端口 → 适配层落点（建议）。算法与随机序列逐位不动，先做等价搬迁。

| 现状构件 | 内核端口 | 适配层落点 | 备注 |
| --- | --- | --- | --- |
| `generateLayout` 重试循环 | `RetryPolicy` + `Pipeline.run` | `engine/` 内核；域策略 `layout/retry-policy.ts` | 可重试码集、salt、best-of、fallback 注入 |
| `buildLayout` 生长编排 | `Stage`（生长阶段） | `generation/grow-stage.ts` | 主线/走廊/支线/撤离顺序为阶段内域步骤 |
| `buildClusterGraph` 簇群编排 | `Stage`（簇群阶段） | `generation/cluster-stage.ts` | 逐层循环、选边选房、开口/切墙/楼梯留域实现 |
| `assignContentPrograms` | `Stage`（程序分配） | `assignment/programs.ts` 不变 | 产物写黑板 `programs` 键 |
| `assignPurposes` | `Stage`（用途分配） | `assignment/purposeAssign.ts` 不变 | 邻接表由域阶段间产物提供 |
| `buildRegionIndex/selectContentRegions` | `Stage`（区域划分） | `generation/regions.ts` 不变 | 禁区盒写黑板供排布阶段消费 |
| `runAutoLayout` / `planAutoProps` | `CandidatePipeline` 自动排布链 | `generation/autoplace/` 现状分层 | 四步骨架接内核；策略记录复用现有 `scorers/primaryGenerators` |
| `pickTemplate/placeTemplateProps/placeScatterProps` | `CandidatePipeline` 模板/散件链 | `generation/template.ts`、`sampling.ts` | 对齐同一骨架，避让半径策略保留现状口径 |
| `placeAnchors` / `gateAnchors` | `Stage`（锚点编排） | `generation/anchors.ts`、`autolayout.ts` | 锚点先于/后于物件的历史顺序作为阶段序锁定 |
| `structureDigest/contentDigestOf` | `DigestHook` | `plan/digest.ts` 现逻辑 | 白名单与剥离字段声明化 |
| `validateLayout` 各段 | `Rule[]` + `ValidatorRunner` | `validation/validate/*` 现谓词下沉 | 连通 BFS 换内核中性遍历 |
| `layoutToSceneDecl` 实体族顺序 | 有序 mapper 注册表 | `scene/assemble-*` 现映射器 | 内核按序调用，落点表由内核持有 |
| `LayoutDiagnosticCode` 表 | 诊断码表注册 | `diagnostics.ts` 不变 | 仅向通道提供码值 |
| `createLayoutStreams` 流名表 | `RandomStreamRegistry` | `util/streams.ts` 表部分 | 取流机制复用 `SceneRandom` |
| 角色优先级/归属 | 域策略 `RolePolicy` | `clusters/roles.ts` 现纯函数 | 内核不解释 role |
| 选边/选组/选房 | 域策略 `PlacementSelectors` | `clusters/selection.ts` 现纯函数 | 候选集 + 度量 + 选择钩子 |

---

## 7. 数据契约的中性投影策略

### 7.1 双层契约，不强制泛化现有 Plan

- **域契约保留**：`LayoutConfig / LayoutPlan` 及其房间/门/墙/物件/锚点接口仍是对外公开 API（`index.ts` 桶导出不变），不改成泛型 `Entity` 面目全非的中性结构。
- **内核投影**：阶段通过黑板 key 表读写域类型；内核代码路径不直接引用这些类型，只在泛型约束下操作。需要跨域复用的中性概念（如"带占地矩形的可放置实体""带邻接关系的节点"）另立窄接口，由域类型结构性实现（duck typing / 适配器），不反向改造域契约。

### 7.2 标识与路径保持稳定

- 实体 id 生成顺序、随机路径段、诊断 `path` 字段属于摘要与回归敏感项：通用化搬迁时原样保留，不借重构重排编号。
- 摘要拆分原则不变：结构摘要只含几何与围合结构；内容归属（program/purpose）不入结构摘要。

### 7.3 配置覆盖归约

三层覆盖（默认 → 角色/原型 → 逐房）可由内核提供通用 `resolveOverlay<T>(layers: ReadonlyArray<Record<string, T | undefined>>, key): T` 归约器；**覆盖顺序与 `??` 兜底语义保持现状**，字段耦合（密度/配套倍率/覆盖上限）不重排（沿用 `DECLARATIVE-REMAINING.md` R2 结论）。

---

## 8. 分阶段路线（风险从低到高）

每阶段独立构建 + 摘要回归通过后再进入下一阶段；任一步改摘要或引入新失败即回退，先补确定性回归再动。

### G0 基线锁现状（前置，不可跳过）

- 确认 `tsc` 通过；摘要子集 `legacy-digest / determinism / phase-isolation` 逐位一致；全量 174 通过 / 1 基线既有失败（`modular.test.ts`「浅进深 4×2」）。
- 补编排级回归：固定种子集合下，记录各阶段黑板产物快照（rooms/doors/walls/props/anchors/摘要），作为等价抽取的逐位对照基线。

### G1 编排骨架显式化（纯搬迁，行为不变）

- 在适配层内先把 `graph.ts / clusters.ts / finishPlan` 的命令式流程重排为**有序阶段列表**（暂不抽内核），产物先经一个本地上下文对象传递；函数体、随机消耗顺序、id 顺序逐位不变。
- 验收：构建通过；摘要逐位一致；回归基线不变。

### G2 内核抽取：上下文 + 管线 + 重试

- 落地 `GenerationContext / Stage / Pipeline / RetryPolicy / DiagnosticChannel`；把 G1 的阶段记录接入内核；重试码集、salt、best-of、fallback 以域策略注入。
- 内核代码不出现布局领域名词；诊断码表、流名表留在适配层。
- 验收：摘要逐位一致；回归基线不变；内核层 `import` 反向依赖检查为零。

### G3 随机端口与候选管线统一

- `RandomPort / RandomStreamRegistry` 从 `streams.ts / registry.ts` 上提；候选四步骨架落地 `CandidatePipeline`，autoplace 先接入，template/sampling 按三链对齐回归逐步接入。
- 前置：抽取打分链、避让半径口径的确定性回归已锁定（沿用 R3.1/R3.2 暂缓条件）。
- 验收：摘要逐位一致；三链候选/落位结果与基线逐位对照。

### G4 校验与摘要钩子通用化

- 现有校验段迁为 `Rule[]`，连通 BFS 换内核中性图遍历；摘要白名单收为 `DigestHook`。
- 验收：诊断集合与基线逐位一致；摘要不变。

### G5 内核独立成包 / 跨域复用验证

- 内核从布局包内目录（建议 `engine/`）下沉为可独立引用的中性模块；布局成为第一个接入域。
- 用一个无关域的最小样例（如纯点位排布）走通内核，验证阶段/策略/上下文可替换；不要求产品侧立即迁移。
- 验收：内核无布局依赖；布局包接入后摘要与基线一致。

### 阶段门禁（每步必过）

1. `npm run build`（tsc）通过，无类型错误、无未清理的未用导入；
2. 摘要子集 **逐位一致**；
3. 全量回归维持基线（174 通过 / 1 基线既有失败）；
4. 内核层对适配层**零反向依赖**（分层检查可脚本化：`engine/` 不得 import 布局域模块）；
5. 任一步改摘要或引入新失败：回退该步，先补确定性回归。

---

## 9. 暂缓项与不可强推约束

| 项 | 现状 | 暂缓原因 | 前置条件 |
| --- | --- | --- | --- |
| 两套避让半径口径 | template 按碰撞盒半宽；sampling 固定 0.3 | 真两套净距，合并需逐用例核对门洞净空 | 补避让用例回归锁现状（R3.2） |
| 抽取候选打分链 | programs 纯权重；purposeAssign 权重×亲和×配套 | 候选构成与打分次序耦合，强统一会改摘要 | 两条链确定性回归分别锁定（R3.1） |
| 配置覆盖顺序 | 三层 `??` 兜底耦合密度/配套倍率/上限 | 重排优先级可能改摘要 | 覆盖优先级回归通过后再归一类型（R2） |
| 矩形双口径 | WH 网格口径与角点口径并存 | 跨模块改口径面大，易引坐标漂移 | 与几何谓词收敛同批评估（R4.5） |
| 域契约泛型化 | `LayoutPlan` 强类型对外 | 强制中性化会破坏公开 API 与摘要稳定 | G5 内核独立后，按需另立窄接口适配 |
| 阶段间状态深挖 | autoplace 主干耦合房间级占用/组状态 | 抽象度与 template/sampling 不同 | 三链对齐回归补齐后再抽公共主干（R3.3） |

**底线约束（复述，不可破坏）**

1. **bit-exact 摘要**：同输入逐位一致的坐标、朝向、占地、诊断；摘要子集必须全绿。
2. **等价抽取优先**：先原样搬进阶段/策略/钩子，摘要确认逐位一致，再谈调参与合并模型；禁止重构顺带改算法。
3. **纯函数 / 零 THREE / 零 DOM / 零全局随机**：内核与策略不持外部状态；随机只经注入的 `RandomPort`。
4. **公开 API 不变**：包根桶导出类型与函数签名兼容，外部测试只从包根引入。
5. **两套模型未锁回归前不强合并**：避让半宽 vs 固定 0.3、抽取打分链，逐用例核对后再归一。

---

## 10. 风险提示

- **随机消耗顺序是隐性契约**：阶段重排不仅是数据流重排，还会移动 `next()` 消耗位置。G1/G2 必须以黑板数据依赖为准排序，不按代码可读性重排；每步用快照回归守底。
- **阶段粒度过细会碎片化**：生长主线/走廊/支线同属一个随机流与一组房间状态，拆成过细阶段会增加上下文搬运成本；建议一个域阶段内保留有序子步骤，仅跨"产物边界"（房间→门墙、结构→内容、内容→锚点）设阶段。
- **内核过度泛化**：避免为抽象而抽象——内核只抽取已在 ≥2 处出现的编排模式（重试、候选四步、有序规则、有序 mapper）；单处布局逻辑留在适配层。
- **诊断语义归属**：校验端不得发配置期码、配置端不得发计划期码（E2 已修）；通用诊断通道不抹平这套归属，码表分类仍由域维护。

---

## 附录 A：内核 / 适配层目录建议（G2 后落地形态）

```
src/
├── engine/                      # 通用编排内核（零布局依赖）
│   ├── context.ts               # GenerationContext 黑板 + 快照
│   ├── pipeline.ts              # Stage 注册与拓扑调度
│   ├── retry.ts                 # RetryPolicy 接口与通用循环
│   ├── random-port.ts           # RandomPort / RandomStreamRegistry
│   ├── candidate.ts             # CandidatePipeline 四步骨架
│   ├── validator.ts             # ValidatorRunner + Rule
│   ├── digest-hook.ts           # DigestHook 摘要钩子
│   └── diagnostics-port.ts      # DiagnosticChannel 接口
├── layout/                      # 布局适配层（现 src 各域归并视图）
│   ├── stages/                  # 各布局阶段实现（生长/簇群/分配/区域/排布/锚点/桥接）
│   ├── policies/                # 角色、选边选房、避让半径、权重策略
│   ├── streams-registry.ts      # 流名/根表注册
│   └── diagnostic-codes.ts       # 诊断码表（现 diagnostics.ts）
├── geo/ doors/ assignment/ ground/ roof/ modular/ ...   # 现有领域模块不变
└── index.ts                     # 公开 API 桶导出不变
```

## 附录 B：与既有文档的勾稽

- 内核抽取不替代 `DECLARATIVE-REFACTOR.md` 的策略表化：亲和生成器/打分器仍是适配层策略，内核只提供候选四步骨架承载它们。
- `FRAMEWORK-INTEGRATION.md` 阶段 3 的"统一 pipeline 主干"对应本文 G3；本文把该主干从布局域内框架进一步上提为中性内核。
- `REFACTOR-AUDIT.md` C.1–C.11 已落地的分层与原语收敛，是 G1 阶段重排的现成边界；本文不重复其拆分清单。
- `DECLARATIVE-REMAINING.md` R1–R4 的核实结论与暂缓项，直接沿用为本文 §9 暂缓表。

---

## 11. 实施记录

### 11.1 G0 基线锁定（已完成）

- `npm run build`（tsc）通过，无类型错误。
- 全量回归 **174 通过 / 1 失败**：唯一失败为基线既有问题 `modular.test.ts`「浅进深（4×2）」分区用例，与本次重构无关。
- 摘要子集 `legacy-digest / determinism / phase-isolation` 随全量通过；结构/内容摘要逐位一致。

### 11.2 G2 内核骨架 + 重试接线（已落地，等价抽取）

**新增中性内核 `src/engine/`**（仅依赖 `scene-framework`，不反向引用布局适配层）：

| 文件 | 职责 | 对应 §5 抽象 |
| --- | --- | --- |
| `ports.ts` | `DiagnosticPort` / `RandomPort` 端口形状 | §5.4 / §5.7 |
| `bag-port.ts` | `DiagnosticPort` 对框架 `DiagnosticBag` 的薄适配器 | §5.7 |
| `context.ts` | `GenerationContext` 黑板：产物 key 存取、scratch 临时袋、诊断/随机句柄、快照 | §5.1 |
| `pipeline.ts` | `EngineStage` + `Pipeline`；拓扑排序与能力位筛选复用框架 `planStages` | §5.2 |
| `retry.ts` | `RetryPolicy` + `runWithRetry` 通用重试循环 | §5.3 |
| `candidate.ts` | `CandidatePipeline` 四步骨架 + `runCandidatePipeline` | §5.5 |
| `validator.ts` | `Rule` + `ValidatorRunner` 有序规则执行器 | §5.6 |
| `digest-hook.ts` | `DigestHook` 结构/内容摘要声明 | §5.6 |
| `index.ts` | 内核桶导出（未并入包根公开 API） | — |

**第一处等价接线：重试循环**

- `generation/graph.ts` `generateLayout` 原 `for attempt` 循环替换为 `runWithRetry<LayoutPlan>`；
- 策略由布局侧注入：`maxAttempts = MAX_ATTEMPTS`、`retryable = needsRetry`、`isBetter` 按房间数最多（与原 best-of 同口径）、`note = withRetryNote`；
- 重试码表、salt 派生、最佳选择、备注时机逐位保留；`buildLayout` 内部随机消耗与 id 生成未改动。

**验证**

- `npm run build`（tsc）通过，无类型错误、无未用导入；
- 全量回归 **174 通过 / 1 基线既有失败**（同上 modular 4×2）；
- 摘要逐位一致，相位隔离未破。

### 11.3 G1 收尾链阶段化（已落地，等价搬迁）

**拆分结果**（`src/generation/finishPlan.ts`，从 `graph.ts` 迁出）：

- `FinishContext` 本地收尾上下文：输入结构产物（config/grid/streams/parts/bag/rooms/doors/walls）只读在前，各阶段按序回填后续产物；
- 有序阶段链 `FINISH_STAGES`，顺序与拆分前逐行一致（即随机消耗顺序）：

  | 阶段 | 职责 |
  | --- | --- |
  | `assignProgram` | 内容程序分配（簇群路径已定时复用，不重抽） |
  | `assignPurpose` | 用途身份分配 |
  | `assignRegions` | 内容区域划分 + 禁区盒 |
  | `placeContent` | 物件排布（自动排布 / 模板件 + 散件） |
  | `placeAnchor` | 锚点（自动排布锚点复用，否则采样） |
  | `gateAnchor` | 大门锚点外移 |
  | `assemble` | 双摘要、标签、计划拼装与复检 |

- `graph.ts` 仅保留入口重试、生长编排（主线/走廊/支线/撤离/门墙）与空计划兜底；已迁出的导入一并清理，无闲置导入。
- **生长段未阶段化**：主线/走廊/支线同属一条随机流与一组房间状态（含 3 基点重试与方向状态机），按 §10 原则保留在域阶段函数内，仅跨产物边界（结构 → 内容 → 锚点）设阶段。

**验证**：`tsc` 通过；全量回归 **174 通过 / 1 基线既有失败**（modular 4×2）；结构/内容摘要逐位一致，相位隔离未破；包根公开 API 未变。

### 11.4 G2 剩余：收尾链接入内核黑板 + 管线（已落地）

- 收尾产物表 `LayoutFinishKeys` 声明在适配层；`FinishContext` 本地接口移除，阶段产物改由 `ContextImpl<LayoutFinishKeys>` 黑板存取；
- 6 个收尾阶段实现为 `EngineStage<LayoutFinishKeys>`，经 `Pipeline` 注册调度；`after` 依赖链线性（program→purpose→regions→placement→anchors→gates），拓扑序唯一，与原调用序、随机消耗顺序逐位一致；
- 诊断改走 `BagDiagnosticPort`（包现有 `DiagnosticBag`），`streams` 作为普通产物入黑板，未占用内核 `RandomPort` 句柄；
- `assemble` 仍为独立装配阶段，从黑板读产物拼装计划并复检。

**验证**：`tsc` 通过；全量回归 **174 通过 / 1 基线既有失败**（modular 4×2）；结构/内容摘要逐位一致；内核层仍零布局反向依赖。

### 11.5 G4：校验规则列表化（已落地）

- `validateLayout` 内 9 段不变量迁为有序 `Rule<ValidateKeys>`，经内核 `ValidatorRunner` 按注册序执行；规则顺序与原诊断产出顺序逐段对应：
  入口/撤离 → 房间越界 → 同层重叠 → 门合法 → 连通性 → 无门 warning → 物件房内 → 锚点房内 → 墙段合法；
- `PlanEmpty` 短路语义保留在 runner 之外（空计划只发 `PlanEmpty`，不再跑后续规则）；
- `validateSpaceStructure`（围合组 I1–I5/I8）保留独立 `DiagnosticBag` 签名，固定在规则列表之后运行，未强行改端口；
- 诊断码、消息、`path` 全部逐字保留；诊断集合与顺序由回归守护。

**验证**：`tsc` 通过；全量回归 **174 通过 / 1 基线既有失败**（modular 4×2）；诊断用例未漂移。

### 11.6 暂缓 / 待下一阶段（G3、摘要钩子、G5）

| 项 | 现状 | 前置门禁 |
| --- | --- | --- |
| 候选三链接入（G3） | `CandidatePipeline` 骨架已定型，template / sampling / autoplace 未接入 | 三链过滤/打分/避让口径对齐回归锁定后逐条迁移 |
| 摘要钩子接入 | `DigestHook` 骨架定型；`structureDigest/contentDigestOf` 仍是包根公开导出、被测试直接调用，剥离/非空口径封装在纯函数内 | 出现第二个复用摘要口径的生成域后，再把字段白名单从 digest 纯函数抽进 hook；当前不强接，避免动摇公开面 |
| 生长/簇群编排纳入管线 | `buildLayout` 生长段、`buildClusterGraph` 簇群段仍为域函数链 | 同随机流/同房间状态的步骤保留域内；跨产物边界再评估入管线 |
| 内核独立成包（G5） | 内核位于包内 `src/engine/` | G3 接线稳定后再评估下沉为独立模块 |

> 接线原则不变：先等价搬迁、摘要守底，再谈调参与合并模型；内核层不得 import 任何布局域模块。

### 11.7 G3 前置梳理：三条落位链现状（尚未接入候选骨架）

#### 11.7.1 三链口径对照

| 维度 | 模板链 `template.ts` | 散件链 `sampling.ts` | 自动排布 `autoplace.ts` |
| --- | --- | --- | --- |
| 触发条件 | 未开自动排布、房间命中模板 | 无模板房 / 补充装饰 | `autoLayout.enabled` 且有资产 |
| 候选生成 | 模板 spec 固定归一化坐标 | `samplePoint` 随机点（12 次重试） | 槽位选件（`pool.chooseAsset`）+ 座位枚举（`buildSeats`） |
| 候选过滤 | 尺寸/角色匹配；门洞净空 | 离墙净空、离门净空、`blockers` | 房内 / 门区 / 锚点保留区 / 已占障碍 / 通路守卫 |
| 打分排序 | 无（固定坐标 + jitter） | 无（随机首命中） | `rankSeats` 多维权重 + 亲和策略表 |
| 离门避让半宽 | 碰撞盒最大水平半宽；缺省 `0.3` | 固定 `0.3` | `spatial` 推导门缓冲与间隙 |
| 离墙净空 | `spec.clearance ?? 0.35` | `spec.clearance ?? 0.7` | `asset.clearance` / `spatial.itemGap`、`decorGap` |
| 占用状态回填 | 无互斥检查 | `blockers` 外部传入 | `placed / placedSolid / placedDecor / groups / uses / globalUses / covered` 全量回填 |
| 随机流 | 选模板 `templates`；落点抖动 `decor` | `decor` | 传入 `rng`（`decor` 相位） |

门洞判定统一走纯谓词 `blockedByDoor(door, x, z, halfWidth, clearance)`：阈值 = 门半宽 + `halfWidth` + `clearance`；`halfWidth` 由调用方策略给（`doorGuard.ts` 注释已明确两条链各自保留策略）。

#### 11.7.2 与 `CandidatePipeline` 四步骨架的契合度

- **autoplace**：四步雏形最完整——选件池 → 座位枚举 → 评分排序 → 落位回填；`pool / seats / score` 已分层。但主干耦合房间级占用与组状态（R3.3），接入时这些状态须经上下文注入，不能塞进候选/落位纯函数。
- **template**：无独立打分步，坐标由模板声明；接入时 `score` 步为恒等占位，属特例。
- **sampling**：无打分、无占用回填，随机首命中；与候选骨架差异最大。

#### 11.7.3 接入前必须锁定的回归基线（现状缺口）

| 口径 | 现有测试覆盖 | 缺口 |
| --- | --- | --- |
| 模板离墙净空 0.35 / 门洞半宽+0.35 | `template.test.ts` 已断言 | collider 缺省半宽 0.3 分支未单独覆盖 |
| 散件离墙 0.7 / 离门半宽 0.3 | 仅数量与种类断言 | **已补** `scatter-avoidance.test.ts`：房内 0.7 净空 + 门洞半宽+0.3+0.7 断言；`blockers` 避让仍待补 |
| autoplace 回退小件 | `autoplace.test.ts` 已覆盖 | `rankSeats` 排序结果、占用回填、组状态、覆盖率预算无逐位快照 |
| 抽取链打分 | `programs.test.ts` 覆盖纯权重 | purposeAssign 权重×亲和×配套无确定性快照 |

#### 11.7.4 接入路线（回归锁定后执行，当前不强推）

1. **先接 autoplace 链**：四步已成型，把 `chooseAsset / buildSeats / rankSeats / 落位回填` 包成一条 `CandidatePipeline`；房间级状态经上下文注入。
2. **template / sampling 作为无打分特例**：口径与避让半径对齐后再接，`score` 步恒等，不强行补打分语义。
3. **避让半径统一是独立前置**：两套半宽（碰撞盒半宽 vs 固定 0.3）是否归一，须逐用例核对门洞净空后单独决策，不随骨架接入顺手改。

#### 11.7.5 暂缓边界

- 避让半宽口径、抽取打分链未锁确定性回归前，不把三链并入同一候选骨架；
- autoplace 房间级状态模型未抽离前，不把其落位主干改造成无状态候选函数；
- 骨架接入不得移动随机消耗顺序与候选排序口径，摘要逐位守底。
