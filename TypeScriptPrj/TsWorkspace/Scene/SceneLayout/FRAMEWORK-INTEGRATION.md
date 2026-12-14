# 通用框架整合方案（分散命令式逻辑 → 统一规格 + 策略 + 求解流水线）

> 配套文档：`DECLARATIVE-REFACTOR.md`（目标形态、底线约束、P1–P4 已落地记录）、`DECLARATIVE-REMAINING.md`（剩余 R1–R4 核实结论与暂缓项）、`REFACTOR-AUDIT.md`（分层审计）。
> 本文回答一个问题：**现状分散在三条落位链、两套抽取/避让口径里的逻辑，怎么整合成一套可复用的通用框架。**
> 状态：架构规划稿；任何落地步骤均受 `DECLARATIVE-REFACTOR.md` §4 底线约束（bit-exact、等价抽取优先、纯函数、公开 API 不变、两套模型未锁回归前不强合并）。

## 1. 目的与范围

### 1.1 要解决的问题

当前布局包已完成 P1–P4 等价抽取与厚文件分层，但仍有三类残留：

1. **抽取器两套写法**：内容程序链用 `rng.float(0,total)`，用途/资产链用 `rng.next()*total`；加权抽取逻辑内嵌在各自流程，未共享抽取器。
2. **避让谓词两套口径**：模板规则件按碰撞盒半宽避让，散点链按固定占位半径避让；距离判定各写一份。
3. **落位流水线三套实现**：`template / sampling / autoplace` 三条链各自实现"候选 → 过滤 → 打分 → 落位"，骨架未抽公共层；配置三层覆盖与角色/退台/外壳装配仍部分留在流程分支。

### 1.2 整合目标

把上述残留收敛为一套单向依赖的通用框架：

- **规格层**只承载纯数据（配置、骨架、角色、退台、覆盖上限）；
- **策略层**承载可插拔规则（亲和生成器、打分器、抽取权重、避让半径规则）；
- **求解流水线**固定为"生成 → 约束过滤 → 打分排序 → 落位"，三条链复用同一主干；
- **装配层**消费规格与策略，完成楼层/组/外壳/楼梯/开口装配；
- **映射层**把计划桥成场景声明。

整合**不重写**已分层模块，只抽取公共骨架、统一双口径、把流程内分支上提为规格/策略。

## 2. 现状基线（核实于 2026-12-14）

### 2.1 已抽象成型，保留不动

| 能力 | 落点 | 现状 |
| --- | --- | --- |
| 魔数常量层 | `generation/autoplace/constants.ts` | 阈值/半径/抽样预算集中命名常量 |
| 亲和打分策略表 | `autoplace/score.ts` | `scorers: Record<PropAffinity, Scorer>`，`Scorer=(seat,box,ctx)=>number`，`-Infinity` 否决 |
| 亲和枚举策略表 | `autoplace/seats.ts` | `primaryGenerators` + 散点兜底 `genScatter` |
| 空间几何谓词 | `geo/rect.ts`、`geo/spatial.ts` | 重叠/包含/距离统一口径；净距/通道/守卫由 `deriveSpatialMetrics` 推导 |
| 装配纯函数 | `clusters/{selection,stairs,aggregate,roles}.ts` | 选边/选组/选房、楼梯、聚合、角色解析已下沉 |
| 资产抽取器 | `assignment/assets/weight.ts` | `weightedPick<T>` 已通用（`next()*total`，前缀和越过） |

### 2.2 残留命令式 / 双口径，待整合

| 项 | 现状位置 | 问题 |
| --- | --- | --- |
| 抽取器写法 A | `assignment/programs.ts:48` | `rng.float(0,total)` 内嵌流程；候选纯按 `weight`，含 `minSeparation` 间隔、`exclusive` 独占 |
| 抽取器写法 B | `assignment/purposeAssign.ts:66`、`archetype.ts:229`、`assets/weight.ts:19/235` | `rng.next()*total`；用途链按 `weight × 角色亲和 × 邻间配套倍率` 打分，`total<=0` 均分兜底 |
| 避让口径 A | `generation/template.ts:172–176` | 半径取碰撞盒最大水平半宽（无盒兜底 `0.3`）；距离 `door.width/2 + radius + clearance` |
| 避让口径 B | `generation/sampling.ts:45` | 固定占位 `0.3`，距离 `door.width/2 + clearance + 0.3`，不看碰撞盒 |
| 落位流水线 | `template.ts` / `sampling.ts` / `autoplace.ts` | 三条链各自实现候选/过滤/打分/落位，公共骨架未抽 |
| 配置覆盖 | `config/normalize.ts`、`assignment/archetype.ts`、`generation/autoplace.ts` | 三层覆盖（默认 / 角色原型 / 逐房调用方）分散三处，未共用统一规格类型 |
| 装配分支 | `clusters.ts` 角色/退台/外壳段 | 角色与开洞谓词已抽纯函数；退台规则、外壳两段式构造仍在装配循环 |

### 2.3 两条抽取口径的等价性（已对照框架 `rng.ts:48`）

`float(min,max) = min + next()*(max-min)`，故 `float(0,total)` 与 `next()*total` **同一次 `next()`、同分布、同随机消耗，数学等价**。两套抽取器的真正差异不在随机口径，而在**候选构成与打分链**（见 §4.1）。这意味着抽取器统一属等价抽取，不必然改摘要；避让口径统一则是真两套净距，需先回归锁现状。

## 3. 目标框架分层

依赖方向单向，禁止反向引用；策略/求解器纯函数，零 THREE、零 DOM、随机只经注入的 `rng`。

```
┌─────────────────────────────────────────────────────────┐
│ 映射层  scene/assemble-*          LayoutPlan → SceneDecl  │
├─────────────────────────────────────────────────────────┤
│ 装配层  clusters/ · groups/ · doors/  楼层/组/外壳/楼梯/开口 │
├─────────────────────────────────────────────────────────┤
│ 求解流水线  autoplace/pipeline   生成 → 过滤 → 排序 → 落位  │
├─────────────────────────────────────────────────────────┤
│ 策略层  affinity/scorers · generators · 避让半径规则 · 权重  │
├─────────────────────────────────────────────────────────┤
│ 规格层  config/ · archetype/ · plan/   纯数据契约与缺省     │
└─────────────────────────────────────────────────────────┘
```

### 3.1 规格层（spec）

- 配置归一化结果、骨架原型、角色规则、退台/开洞层、覆盖上限、密度倍率，全部为只读数据契约。
- 缺省值集中一层（`config/constants.ts` + archetype 缺省），流程只读参数，不写死数值。
- 不持有随机、不做几何判定。

### 3.2 策略层（strategy）

- **亲和策略**：每条 `AffinityStrategy` 携带 `generateSeats(req)` 与 `score(seat,box,ctx)`，对应现状 `primaryGenerators` / `scorers`。
- **抽取权重策略**：候选 → 权重函数，由调用方注入（纯 weight、权重×亲和×配套倍率等）。
- **避让半径策略**：半径来源规则（碰撞盒半宽 / 固定占位），参数化到策略记录。
- 策略可插拔：新增摆法或新避让规则只加一条记录，不改主干流水线。

### 3.3 求解流水线（pipeline）

固定四步，三条落位链复用同一主干：

1. **生成**：亲和生成器产出候选座位点（只抽样，不互斥、不排序）；
2. **约束过滤**：房内包含、实体/装饰互斥、门区、保留圆、占用盒；
3. **打分排序**：亲和打分器加分，`-Infinity` 否决，降序排序；
4. **落位**：把通过过滤与排序的候选落成 `PlacedBox / LayoutProp`，回填组状态与占用。

现状 `autoplace.ts` 已是该骨架；`template.ts / sampling.ts` 逐步对齐到同一主干，把各自的候选生成、避让、落位改成策略接入。

### 3.4 装配层（assembly）

- 消费规格与策略，完成包络放置、逐层生长、门/墙/组/立面开口/楼梯装配。
- 角色解析、退台开洞判定走已下沉的纯函数（`clusters/roles.ts`、`clusters/selection.ts`）。
- 外壳规格一次构造，开口 id 回填走统一装配器（见 §6.3）。

### 3.5 映射层（bridge）

- `LayoutPlan → SceneDecl`，实体族映射已下沉 `assemble-{types,spaces,items,structure}.ts`；只做声明转换，不反推布局。

## 4. 两套模型统一设计

### 4.1 抽取器统一（等价抽取，优先落地）

**现状**：`assets/weight.ts` `weightedPick<T>(items, weightOf, rng)` 已是通用加权抽取器（`next()*total`，按下标找首个前缀和越过项，全 0 均分兜底）。programs 与 purposeAssign 仍内嵌各自抽取循环。

**统一方案**：

- 三条候选链过滤出候选池后，统一复用 `weightedPick`；**权重函数作为参数注入**，候选构成与打分链各自保留：

| 链 | 候选过滤 | 注入权重 `weightOf(item)` | 兜底 |
| --- | --- | --- | --- |
| programs | 角色匹配、`minSeparation` 间隔、`exclusive` 独占 | `program.weight` | 全 0 均分 |
| purposeAssign | 角色亲和、邻间配套、用途定向 | `weight × 角色亲和 × 配套倍率` | `total<=0` 均分 |
| assets/weight | 类别/角色/排除/材质 | 角色基准 × 同款衰减 × 主题分级 | 全 0 均分 |

- 抽取器只负责"按权重选一个"；独占、间隔、配套、去重等候选语义留在调用方策略。
- **等价性**：`float(0,total) ≡ next()*total`，抽取器合并不改变随机序列；落地后由摘要回归守底。
- **落点**：programs.ts / purposeAssign.ts 移除内嵌循环，改调 `weightedPick`；权重函数就近定义。

### 4.2 避让谓词统一（真两套净距，先回归锁现状）

**现状**：

| 链 | 半径来源 | 距离判定 | 位置 |
| --- | --- | --- | --- |
| template 规则件 | 碰撞盒最大水平半宽 `max(size.x,size.z)/2`，无盒兜底 `0.3` | `door.width/2 + radius + clearance` | `template.ts:172–176` |
| sampling 散点 | 固定占位 `0.3` | `door.width/2 + clearance + 0.3` | `sampling.ts:45` |

**统一方案**：

- 抽单一门洞净距谓词，半径来源参数化：

  ```ts
  /** 门洞净距判定：halfWidth 由避让半径策略给出（碰撞盒半宽 / 固定占位）。 */
  function blocksDoor(door: LayoutDoor, x: number, z: number, halfWidth: number, clearance: number): boolean;
  ```

- **避让半径策略**（策略层）：一条规则声明半径来源——
  - `colliderHalf`：取碰撞盒最大水平半宽，无盒兜底 `0.3`；
  - `fixed`：固定占位 `0.3`。
- 两条链保留各自半径策略，谓词同源；净距口径（半宽 vs 固定 0.3）在回归锁定前不得强行对齐。
- **风险**：半宽随物件占地缩放，固定值是近似；归一需逐用例核对门洞净空，避免散件被误封或贴门。

### 4.3 落位流水线统一

- 把 autoplace 已成型的"生成 → 过滤 → 排序 → 落位"抽成 `pipeline` 主干；template / sampling 提供各自的生成器与避让策略，接入同一主干。
- 公共过滤谓词（房内包含、互斥重叠、门区、保留圆、占用盒）复用 `autoplace/geometry.ts` 与 `geo/rect.ts` 口径，不再各写一份。
- 三条链差异收敛为策略注入（亲和类型、避让半径、密度/配套权重），主干不再分叉。

## 5. 配置规格统一

### 5.1 现状核实

三层覆盖已显式实现，职责清楚，**未发现同一字段三处重复**：

| 覆盖层 | 字段与来源 | 落点 |
| --- | --- | --- |
| 全局默认 | 墙/门/分支/边距/组/zone 缺省；骨架缺省覆盖上限 `DEFAULT_MAX_COVERAGE=0.42`；骨架词表 `DEFAULT_ARCHETYPES`；密度倍率缺省 `1` | `config/constants.ts`、`archetype.ts:67/77`、`autoplace.ts:108-109` |
| 角色/原型覆盖 | 骨架按 `roles/area/themes/purposes` 过滤；主题/用途亲和倍率；骨架级 `maxCoverage / keepCenter / slots` | `archetype.ts` |
| 逐房/调用方覆盖 | `options.maxCoverage` 覆盖骨架；`densityScale / decorDensityScale`；`densityById` 逐房倍率 | `autoplace.ts:147/166`、`config/normalize.ts` |

覆盖优先级（覆盖上限为例）：`options.maxCoverage ?? archetype.maxCoverage ?? DEFAULT_MAX_COVERAGE`；密度：`densityScale × (densityById 逐房倍率 ?? 1)`。

### 5.2 统一方向

- 定义统一规格类型 `ResolvedLayoutConfig`，三层解析顺序固定：`defaults → archetype/role → room override`。
- 归一化（normalize）与选件分层共用同一套规格类型；缺省值集中一层可追溯。
- **前置**：先补一组覆盖优先级确定性回归，锁定三级兜底结果；再逐层归一化，保持现有 `??` 优先级不变。
- **风险**：覆盖口径耦合密度、配套倍率、覆盖上限，调整顺序或合并字段可能改摘要；任一字段口径变化单独核对。

## 6. 装配规格统一

### 6.1 角色判定（已部分下沉）

- 现状：`clusters/roles.ts` `resolveRoomRoles(rooms, ctx)` 已把 entry → exit → main/branch 优先级与上层保留规则抽为纯函数。
- 方向：角色规则继续向规格记录收敛（角色优先级序列 + 归属条件），新增角色不改条件链。

### 6.2 退台 / 开洞规则（已部分下沉）

- 现状：`clusters/selection.ts` `openingAllowed(levels, level)` 已抽开洞允许判定；退台层不开洞/不切墙口径保留。
- 方向：`FloorAssemblySpec` 声明哪些层开洞、退台体如何处理；装配器据此决定出开口/切墙/退台落点。

### 6.3 外壳构造（已核实，暂不并入）

- 核实结论：`buildShell`（`doors/enclosure.ts:235`）只构造壳数据契约，仅 `clusters.ts:277` 一处调用；`buildShellFrame`（`scene/shell.ts:68`）只消费壳数据出面板几何。**不存在"丢弃后重建"的重复构造路径**，暂不强行并入统一装配层。
- 后续若出现第二条壳数据构造路径，再抽共享外壳构造器，壳规格一次构造、开口 id 回填走装配器。

## 7. 整合路线（门禁 + 步骤）

风险从低到高，每阶段独立构建 + 回归通过后再进入下一阶段。

| 阶段 | 内容 | 前置 / 门禁 |
| --- | --- | --- |
| 阶段 0 回归锁现状 | 补抽取、避让、覆盖优先级、角色装配的确定性回归，锁定现状结果 | 未锁现状前不进入语义合并 |
| 阶段 1 抽取器复用 | **已落地**：programs / purposeAssign / archetype / theme 复用 `weightedPick`，权重函数注入；内嵌循环移除 | 等价抽取；摘要 13 逐位一致；全量 174 通过 / 1 基线既有失败 |
| 阶段 2 避让谓词同源 | **已落地**：抽出 `generation/doorGuard.ts` 单一 `blockedByDoor`，半径策略（半宽 / 固定 0.3）参数化；两条链保留各自口径，净距数值不变 | 摘要 13 逐位一致；全量 174 通过 / 1 基线既有失败。两套半径口径归一仍暂缓 |
| 阶段 3 流水线骨架抽出 | **谓词收敛已落地**：避让谓词同源 `doorGuard.ts`；占用盒点-盒判定复用 `rectContainsPoint`；autoplace 域房内/保留圆/重叠判定已复用 `geometry.ts`+`rect.ts`。**统一 pipeline 主干暂缓**：autoplace 主干深度耦合房间级状态，template/sampling 抽象度不同，强行抽主干属语义合并，待补三链对齐回归后再做 | 摘要 13 逐位一致；全量 174 通过 / 1 基线既有失败 |
| 阶段 4 配置规格统一 | 定义 `ResolvedLayoutConfig`，三层解析归一化，共用规格类型 | 覆盖优先级回归通过；`??` 顺序不变 |
| 阶段 5 装配规格收口 | 角色/退台/外壳规则向规格记录收敛，统一装配器落地 | 装配摘要逐位一致；外壳无重复构造路径前不并层 |

**每步门禁**：

1. `npm run build`（tsc）通过，无类型错误、无未清理的未用导入；
2. 摘要子集 `legacy-digest / determinism / phase-isolation` **逐位一致**；
3. 全量回归维持基线（174 通过 / 1 基线既有失败：`modular.test.ts`「浅进深 4×2」）；
4. 任一步改了摘要或引入新失败：**回退**该步，先补确定性回归再动。

## 8. 风险与不可强推约束

- **bit-exact 摘要**：同输入逐位一致的坐标、朝向、占地、诊断；摘要子集必须全绿。
- **等价抽取优先**：先原样搬进策略/流水线/规格表，摘要确认逐位一致，再谈调参与合并模型；禁止重构顺带改算法。
- **纯函数 / 零 THREE / 零 DOM / 零随机**：策略与求解器不持外部状态，随机只经注入 `rng`。
- **公开 API 不变**：包根桶导出的类型与函数签名兼容，外部测试只从包根引入。
- **两套模型未锁回归前不强合并**：避让半宽 vs 固定 0.3、抽取候选打分链，逐用例核对后再归一。
- **配置覆盖顺序不得重排**：耦合密度/配套倍率/覆盖上限，合并字段前必须先锁回归。

## 9. 与现有文档的关系

- `DECLARATIVE-REFACTOR.md`：目标形态、P1–P4 路线、已落地记录（本文 §2.1 已成型部分）。
- `DECLARATIVE-REMAINING.md`：R1–R4 剩余步骤核实结论、暂缓项与回填区（本文 §4–§6 对应其 R1–R3）。
- `REFACTOR-AUDIT.md`：各域分层清单与实施记录（本文分层落点对照其 C.10）。

> 本文为架构规划；具体每个阶段落地后，回填实施记录到 `DECLARATIVE-REMAINING.md` §6 回填区与 `REFACTOR-AUDIT.md` 对应轮次。
