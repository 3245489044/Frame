# 声明式重构方案（硬编码 → 策略表 + 统一求解器）

> 配套文档：`REFACTOR-AUDIT.md`（现状审计与已落地的 P0–P3 拆分记录）。
> 本文聚焦“把命令式、硬编码的排布逻辑重构为声明式规格”的目标形态、约束底线与分阶段路线。
> 状态：规划稿，尚未实施；每一步落地后在此回填结果与摘要回归结论。

## 1. 背景与结论

当前排布包的骨架生长、房间内散件/簇/排布置位、禁区判定、锚点分配，大多写成**命令式流程 + 内联分支 + 散落魔数**：

- 同一种“亲和摆法”在候选枚举、互斥过滤、打分排序三处各写一套分支；
- 净距、通道宽、锚点半径、覆盖上限、栅格分辨率等阈值直接埋在公式与循环里；
- 空间约束（门径、主脊、通路连通）是当场推导一段禁区，而不是先声明一组约束再由求解器统一满足。

**结论**：这些逻辑总体应演进为**声明式**——用“数据规格 + 可插拔策略表 + 统一求解流水线”替代为每种情况手写分支。但本包带 **bit-exact 种子摘要**回归锁，重构必须是**等价抽取**，不能顺手改算法；先原样搬迁、摘要逐位一致，再谈调参与合并模型。

## 2. 现状硬编码分类

### 2.1 规则写死在命令式流程里

亲和类型（`wall / corner / center / line / cluster`）本应是可插拔策略，现在在多个环节各写一套：

| 环节 | 现状位置 | 问题 |
| --- | --- | --- |
| 候选座位枚举 | `autoplace/seats.ts` `forWall / forCorners / forCenter / forLine / forCluster / forScatter` | 六套抽样循环各自处理边界与步长 |
| 互斥/禁区过滤 | `autoplace/score.ts` `scoreSeat` | 按亲和与实体/装饰分叉判定重叠 |
| 打分排序 | `autoplace/score.ts` 各 `case` + `alignedBonus / cornerDistance / nearestDistance` | 每种亲和一套评分公式，新增摆法要改枚举与评分两处 |

### 2.2 魔数散落各处

下列阈值/半径/步长/次数未集中为可调参数，调手感需全局翻找（数值为现状记录，重构时仅归位、不改动口径）：

| 类别 | 现值 | 出现位置 |
| --- | --- | --- |
| 反穿插余量 | 0.12 m | `autoplace.ts` 头注释（互斥余量口径） |
| 门轴朝向判定 / 门带重叠容差 | 0.05 | `zones.ts` 门内落点与缓冲判定、`score.ts`、`autoplace.ts` 包络复检 |
| 锚点保留半径 | 入口/撤离 3.2，其余 1.5 | `autolayout.ts` `keepOut` |
| 簇扩散半径 | 3.2（判定 1.8 / 1.6 倍） | `score.ts`、`seats.ts` |
| 守卫栅格分辨率 | 0.4 m（玩家半径 0.38） | `zones.ts` `createPassageGuard`（经 `spatial` 度量） |
| 簇内抽样次数 | 8 | `seats.ts` `forCluster` |
| 散点席位数 | 实体 10 / 装饰 40 | `seats.ts` `SCATTER_SEATS / DECOR_SCATTER_SEATS` |
| 大门锚点外偏 | 4 m | `autolayout.ts` `gateAnchors` |
| 邻近距离封顶 | 4 | `score.ts` `nearestDistance / cornerDistance` |
| 靠墙贴近阈值 | 0.6 | `score.ts` `alignedBonus` |
| 座位抖动幅度 | ±0.3 | `seats.ts` `forWall / forLine` |
| 楼梯井禁区外扩 | +0.5 | `autolayout.ts` `stairBoxes` |

### 2.3 几何/空间规则为过程式推导

门缓冲区、主脊 L 形通道、锚点连通性 BFS，都是“当场算出一段禁区盒”；缺一层“先声明空间约束，再由求解器统一满足”的抽象。

### 2.4 内容与骨架绑定

模板路径按房间角色固定摆几件；自动排布虽解耦了模型，但亲和、密度、覆盖上限仍是流程内分支。

### 2.5 配置分层缺失

“全局默认 → 类别/角色覆盖 → 逐房覆盖”的优先级链分散在 `normalize / archetype / autoplace` 各自处理，没有统一的声明式规格体系。

## 3. 声明式目标形态

核心：**数据 + 策略表 + 统一求解流水线**。

### 3.1 亲和类型退化为策略记录

每种亲和是一条可插拔策略，同时携带“生成候选”和“打分”两部分：

```ts
interface AffinityStrategy {
  readonly name: PropAffinity;
  /** 在房间包络内生成候选座位点；只抽样，不做互斥/排序。 */
  generateSeats(req: SeatRequest): Seat[];
  /** 对候选座位打分；返回 -Infinity 表示否决。 */
  score(seat: Seat, ctx: ScoreContext): number;
}
```

- 新增一种摆法只加一条策略记录，枚举循环与评分公式不再各改一遍；
- 主干流水线固定为：**候选生成 → 约束过滤 → 打分排序 → 落位**。

### 3.2 约束集中成规格

净距、通道宽、锚点半径、覆盖上限、栅格分辨率、抽样次数等全部进 `LayoutConfig` / 策略表；流程只读参数，不写死数值。空间约束（离墙 ≥ x、门径 ≥ y、通路不可切断）声明化，由求解器统一满足。

### 3.3 结构装配声明化

组、层、撤离等结构用声明式分组描述（哪些 envelope 同层、入口/撤离选边规则），由统一装配器落地，不再在流程里重建外壳、反复比选边。

### 3.4 配置优先级链统一

收敛为一层明确的覆盖顺序：全局默认 → 类别/角色 → 逐房；归一化与校验共用同一份规格类型。

## 4. 底线约束（不可破坏）

1. **bit-exact 摘要**：同输入必须产出逐位一致的坐标、朝向、占地、诊断；`legacy-digest / determinism / phase-isolation` 必须全绿。
2. **等价抽取优先**：先把现有过程逻辑原样搬进策略表/求解器，跑摘要确认逐位一致，再在后续迭代调参或合并模型；禁止“重构顺带改算法”。
3. **纯函数 / 零 THREE / 零 DOM / 零随机**：策略与求解器不持有外部状态；随机只经注入的 `rng`。
4. **公开 API 不变**：包根桶导出的类型与函数签名保持兼容，外部测试只从包根引入。
5. **两套模型不得强行合并**：分配池抽取口径、门洞避让口径当前随机/净距模型不同，强行统一会改摘要（见 §6 暂缓项）。

## 5. 分阶段路线图

风险从低到高，每阶段独立构建 + 摘要回归通过后再进入下一阶段。

### P1 魔数收拢（纯搬运，行为不变）

- 把 §2.2 散落阈值/半径/步长/次数收拢进常量层或配置规格；
- 不改动任何几何判定、随机序列与打分权重；
- 验收：`tsc` 通过；摘要逐位一致；全量回归维持基线（174 通过 / 1 基线既有失败）。

### P2 亲和策略表化

- 将 `seats.ts` 六套枚举与 `score.ts` 打分分支收成 `AffinityStrategy` 策略表；
- 流水线主干固定为生成 → 过滤 → 排序 → 落位；
- 验收：摘要逐位一致；新增策略不触碰主干流程。

### P3 空间约束规格化

- 门缓冲 / 主脊 / 通路守卫抽成统一约束描述；求解器复用同一套禁区判定；
- 合并重复的矩形包含/重叠/距离谓词（对齐 `geo/rect.ts` 口径）。

### P4 结构装配声明化

- `clusters.ts` 的成组/楼层/撤离分组改为声明式装配；
- 外壳构造并入统一装配层，消除被丢弃后重建的重复路径。

## 6. 暂缓项与风险

| 项 | 现状 | 暂缓原因 | 前置条件 |
| --- | --- | --- | --- |
| 分配池两套抽取模型 | `programs.ts` 与 `purposeAssign.ts` 候选过滤/独占/间距/加权骨架未合并 | 随机口径不同（`rng.float(0,total)` vs `rng.next()*total`），用途侧多邻间亲和/配套倍率；强统会改摘要 | 先补一组确定性回归锁定两套现状结果 |
| 门洞避让两套模型 | `template.ts` 按碰撞盒半宽；`sampling.ts` 固定 0.3 净距 | 避让口径不同，合并需逐用例核对 | 补避让用例回归后再归一 |
| 矩形双口径并存 | WH 网格口径与角点口径仍未强制归一 | 跨模块改口径面大，易引坐标漂移 | 与 P3 谓词收敛同批评估 |
| 厚文件拆分 | `assets.ts`(676) / `plan.ts`(496) / `validation/validate.ts`(488) | 非 6.3 表内目标，耦合面待梳理 | 见 `REFACTOR-AUDIT.md` C.3 剩余 backlog |

## 7. 与既有拆分的关系

`REFACTOR-AUDIT.md` C.6–C.9 已完成 `ground / config / autoplace / graph` 的按职责分层；本文的声明式演进是在这些分层之上的**下一阶段**：先归位魔数，再策略表化，最后约束与装配声明化。已落地拆分的公开 API 与摘要口径保持不变。

> 尚未声明化的剩余步骤（装配规格、配置链、两套模型归一、待核对清理项）已展开为独立执行清单：`DECLARATIVE-REMAINING.md`，含现状位置、目标形态、前置条件、门禁与回填区。
> 两套模型与三条落位链如何整合为一套通用框架的分层设计、统一方案与阶段路线，见 `FRAMEWORK-INTEGRATION.md`。

## 8. 实施记录

### 8.1 P1 魔数收拢（已落地）

新增集中常量层 `generation/autoplace/constants.ts`，把跨 `seats / score / zones / autolayout` 共享的几何阈值、半径与抽样预算归位；纯标量搬运，未改任何几何判定、随机序列与打分权重。

| 常量 | 口径 | 收拢前散落位置 |
| --- | --- | --- |
| `DOOR_ZONE_EPS` | 门轴朝向判定 / 门带重叠容差（米） | `zones.ts` 4 处、`score.ts`、`autoplace.ts` 包络复检 |
| `ANCHOR_RADIUS_ENTRY_EXIT / ANCHOR_RADIUS_OTHER` | 锚点保留半径（米） | `autolayout.ts` keepOut 映射 |
| `STAIR_WELL_RADIUS_PAD` | 楼梯井禁区圆半对角外扩（米） | `autolayout.ts` stairBoxes |
| `GATE_ANCHOR_DEFAULT_DEPTH` | 大门锚点缺省外偏进深（米） | `autolayout.ts` gateAnchors 兜底 |
| `CLUSTER_SPREAD_DEFAULT` | 簇扩散半径缺省（米） | `seats.ts`、`score.ts` 2 处 |
| `WALL_NEAR_THRESHOLD` | 靠墙贴近判定阈值（米） | `score.ts` alignedBonus 2 处 |
| `NEAR_DISTANCE_CAP` | 邻近距离封顶（米） | `score.ts` corner/nearest 3 处 |
| `SCATTER_SEATS_SOLID / SCATTER_SEATS_DECOR` | 散点抽样预算（次） | `seats.ts` forScatter |
| `CLUSTER_SAMPLE_ATTEMPTS` | 簇内抽样次数 | `seats.ts` forCluster |
| `SEAT_JITTER` | 座位抖动幅度（米） | `seats.ts` 沿墙/成排 4 处 |

**保留未动（留 P2）**：评分权重系数（`0.35 / 1.2 / 0.05 / 0.4 / 1.8 / 0.15 / 0.5 / 0.18 / 1.1 / 0.65 / 1.6 / 0.28 / 0.25`）与亲和策略强耦合，随 P2 策略表一并迁移；`caps.ts` 同款配额表属 caps 域配置，不在本次收拢范围。

**P1 验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**（子集 13 通过）。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次收拢无关。

### 8.2 P2 亲和策略表化（已落地）

把 `seats.ts` 的亲和枚举链与 `score.ts` 的打分 `switch` 提成策略映射表；主干流水线固定为 **生成 → 过滤 → 排序 → 落位**，新增亲和只需在两张表各加一条记录。

**打分策略表（`score.ts`）**

- 通用前置过滤（房内包含、实体/装饰互斥、门区、保留圆）与宿主配套成组留在主干；亲和专属加分走 `scorers: Record<PropAffinity, Scorer>`。
- 每条 `Scorer(seat, box, ctx)` 返回亲和加分，`-Infinity` 否决座位；`scatter` 即原缺省聚集分支。
- 评分权重系数随策略记录迁入各 scorer 闭包，不再散落在 `switch` 分支。

**枚举策略表（`seats.ts`）**

- `primaryGenerators: Partial<Record<PropAffinity, SeatGenerator>>` 承载 `wall / corner / center / line / cluster` 专属枚举；`scatter` 亲和无专属枚举，恒走散点兜底 `genScatter`。
- 重复的净空区间计算抽成共享 `bounds(room, extents, clearance)`；center 归一化抽样点序列收为 `CENTER_FRACTIONS` 常量。
- 生成器经 `GenContext { req, push }` 取共享上下文，抽样调用顺序与搬迁前逐位一致。

**P2 验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**（子集 13 通过）。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次表化无关。

### 8.3 P3 空间约束规格化（已落地）

把重复的几何谓词与散落的空间净距收拢到共享口径；门缓冲、主脊、通路守卫复用同一套空间度量。

**重复谓词收敛**

- autoplace 本地 `boxesOverlap(a,b,gap)` 与 `geo/rect.ts` 的 `rectsOverlap(a,b,gap)` 数学等价（双向区间重叠），已删除本地实现，调用方统一改为 `rectsOverlap`。
- `insideRoom`（房间净空包含 + EPS 容差）与 `circleHitsBox`（点-矩形最近距离）是 autoplace 专属语义，保留在 `autoplace/geometry.ts`。

**空间约束参数集中**

- 净距 / 通道 / 守卫参数全部由 `geo/spatial.ts` 的 `deriveSpatialMetrics` 从四个基础量（代理半径、舒适余量、最窄门宽、搜索预算）推导；门缓冲、主脊宽度、守卫栅格/膨胀半径/内收消费同一套 `SpatialMetrics`，不再散落魔数。
- 两套避让口径（template 按碰撞盒半宽 vs sampling 固定净距）按 §6 暂缓项不强合并，本轮未触碰。

**P3 验证**
- `npm run build`（tsc）通过，无类型错误；全仓已无 `boxesOverlap` 残留。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**（子集 13 通过）。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次规格化无关。

### 8.4 P4 结构装配声明化（已落地，第一阶段）

把 `clusters.ts`（593 行）按职责下沉为纯函数模块，编排入口只保留楼层生长、房间装配与每层装配循环；命令式顺序、随机序列、id 生成与楼梯几何逐位不变。

**下沉模块（`generation/clusters/`）**

| 模块 | 职责 | 下沉函数 |
| --- | --- | --- |
| `selection.ts` | 选边 / 选组 / 选房纯谓词 | `pickSide`、`sideDistance`、`nearestRoom`、`pickExtremeGroup`、`farthestRoom`、`roomIdOf` |
| `stairs.ts` | 层间楼梯配对与楼梯井几何 | `bestOverlapPair`、`makeStair` |
| `aggregate.ts` | 按 envelope 聚合成楼栋一等实体 | `buildClusters` |

**保留在编排入口（`clusters.ts`）**：包络放置、多层逐层生长、房间字段装配、角色（entry/exit/main/branch）映射、每层门→墙→组→立面开口→切墙装配、楼梯与楼层清单装配。

**P4 验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**（子集 13 通过）。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次装配拆分无关。

**配套厚文件分层（与 P4 同批等价抽取）**

`modular/facadeDetail.ts`（523 行）按职责下沉为 `facadeDetail/` 子模块：`types.ts`（类型契约与常量）、`geometry.ts`（相交/间距/占地/底高/镜像）、`candidates.ts`（锚类型候选生成器）、`sample.ts`（加权不放回抽样）；入口保留四段出件循环、互斥过滤、预算摘件与结果汇总。随机序列、抽样顺序、几何与 ID 逐位不变，摘要一致、全量 174 通过。

`validation/validate.ts`（488 行）按职责下沉为 `validate/` 子模块：`predicates.ts`（组占地关系、整数格判定、点在房内、共享墙区间纯几何谓词）、`structure.ts`（围合结构不变量 I1–I5/I8）；入口保留房间/入口撤离/越界/重叠/门/连通/无门/物件/锚点/墙段校验。顺带删除 `axisGap` 对 `axisGapWithOverlap` 的薄封装；校验诊断口径、随机序列与摘要逐位不变，摘要一致、全量 174 通过。

`assignment/assets.ts`（676 行）按职责下沉为 `assets/` 子模块：`types.ts`（类型契约与常量）、`normalize.ts`（规范化与校验）、`geometry.ts`（朝向/变体/占地/面积/碰撞盒/角色权重）、`weight.ts`（加权抽取 × 同款衰减 × 主题分级、Fenwick 索引）、`pool.ts`（房间级候选池缓存）；桶入口只做再导出。权重公式、抽样口径、随机消耗、ID 与摘要逐位不变，摘要一致、全量 174 通过。

`plan.ts` 的 digest 纯计算下沉 `plan/digest.ts`：`structureDigest / contentDigestOf / canonical` 与 `StructureDigestParts` 类型独立成模块；`plan.ts` 桶保留全部布局接口与 `ROOF_STYLES`，摘要符号再导出。摘要口径、随机消耗与逐位结果不变，摘要一致、全量 174 通过。

`scene/assemble.ts`（计划 → SceneDecl 桥）按实体族下沉：`assemble-types.ts`（桥类型契约、缺省锚点词表、落点注册器工厂）、`assemble-spaces.ts`（地板/表面分区/墙/门）、`assemble-items.ts`（物件/锚点）、`assemble-structure.ts`（楼组/大门槽位/楼梯）；桶入口只持有 matrix/locs 落点表并按原顺序调度各实体族映射。节点 ID、顺序、params、碰撞体与偏移口径逐位不变，scene 用例 5 通过、摘要一致、全量 174 通过。

**尚未演进（留后续迭代，先补确定性回归再动）**

- 角色判定、楼层退台规则目前仍是流程内分支，后续可提成“装配规格 + 统一装配器”；
- 外壳构造（`buildShell`）当前在每层装配内就地构造，是否并入统一装配层，需先核对有无重复构造路径；
- 上述两项不属等价抽取范畴，按 §4 底线约束不在本轮强改。
