# 剩余声明化重构步骤（接续 `DECLARATIVE-REFACTOR.md`）

> 配套文档：`DECLARATIVE-REFACTOR.md`（目标形态、底线约束、P1–P4 路线与已落地记录）、`REFACTOR-AUDIT.md`（现状审计与各轮分层清单）、`FRAMEWORK-INTEGRATION.md`（两套模型与三条落位链的通用框架分层设计与整合路线）。
> 本文只列**尚未声明化、需后续迭代**的步骤：现状位置、目标形态、实施顺序、前置条件、验收门禁与风险。
> 状态：规划稿；每一步落地后回填结果与摘要回归结论。

## 1. 定位与回归基线

`DECLARATIVE-REFACTOR.md` §5 的 P1–P4 及配套厚文件分层已落地（详见 `REFACTOR-AUDIT.md` C.10）。本文承接其后，把仍停留在命令式分支、分散配置、两套未合并模型上的部分拆成可执行步骤。

**当前回归基线（改动前锚点）**

- `npm run build`（tsc）通过，无类型错误。
- 摘要子集 `legacy-digest / determinism / phase-isolation`：13 通过，**逐位一致**。
- 全量回归：**174 通过**；唯一失败为基线既有问题——`modular.test.ts`「浅进深 4×2」分区用例（`partitionGrid({ cells:{w:4,d:2}, rng:lcg(2) })`），与重构无关。

**底线约束（复述 `DECLARATIVE-REFACTOR.md` §4，不可破坏）**

1. **bit-exact 摘要**：同输入逐位一致的坐标、朝向、占地、诊断；摘要子集必须全绿。
2. **等价抽取优先**：先原样搬进规格/策略表/求解器，摘要确认逐位一致，再谈调参与合并模型；禁止“重构顺带改算法”。
3. **纯函数 / 零 THREE / 零 DOM / 零随机**：策略与求解器不持外部状态，随机只经注入的 `rng`。
4. **公开 API 不变**：包根桶导出的类型与函数签名兼容，外部测试只从包根引入。
5. **两套模型不得强行合并**：随机/净距口径不同，未锁回归前不动（见 §4）。

## 2. 已完成范围（勾稽，勿重复实施）

| 阶段 | 已落地内容 | 落点 |
| --- | --- | --- |
| P1 魔数收拢 | 跨 seats/score/zones/autolayout 的阈值、半径、抽样预算归位 | `generation/autoplace/constants.ts` |
| P2 亲和策略表化 | 打分 `scorers` 映射、枚举 `primaryGenerators` + 散点兜底 | `autoplace/score.ts`、`autoplace/seats.ts` |
| P3 空间约束规格化 | 删除本地重叠谓词，统一 `rectsOverlap`；净距/通道/守卫由 `deriveSpatialMetrics` 推导 | `geo/rect.ts`、`geo/spatial.ts` |
| P4 装配下沉（第一阶段） | clusters 选边/楼梯/聚合纯函数，编排入口保留生长与装配循环 | `generation/clusters/{selection,stairs,aggregate}.ts` |
| 配套厚文件分层 | facadeDetail / validate / assets / plan digest / scene assemble 按职责下沉 | 见 audit C.10 |

> 下表 R1–R4 均不在上述已落地范围内；实施前先按 §5 门禁跑基线，再逐项等价迁移。

## 3. 剩余步骤清单（按风险与价值排序）

### R1 装配规格声明化（P4 第二阶段 · 高价值）

**目标**：把流程内的 `if/else` 分支提成“装配规格 + 统一装配器”——角色判定、楼层退台/开洞、外壳构造不再写死在编排循环里。

#### R1.1 角色判定规则表化

- **现状位置**：`generation/clusters.ts:223–229`，`entry / exit / main / branch` 的 `if/else` 映射链；`level > 0` 的上层房间保留原 `role`。
- **现状问题**：角色优先级（entry → exit → main/branch）与归属规则写死在映射分支；新增角色要改条件链，tags 与 role 同步生成也绑在同一处。
- **目标形态**：`RoleAssignmentSpec`（角色优先级序列 + 归属规则）由统一 `resolveRoomRoles(rooms, ctx)` 解析；角色与归属规则进规格表，主干只做装配。
- **实施步骤**：
  1. 抽纯函数 `resolveRole(room, ctx)`，不引入随机、不读外部状态；
  2. 优先级链提成规格数组（entry → exit → 主组/支组），归属条件参数化；
  3. 核对 tags 生成与现状逐位一致；
  4. 跑摘要子集 + 全量回归守底。
- **前置/风险**：角色分支不消耗随机，抽取风险低；但 `role` 进入结构摘要（digest 仅剥离 `contentKey / purposeId`），**判定结果必须逐位一致**，不得借机调整角色归属。

#### R1.2 楼层退台 / 开洞规则规格化

- **现状位置**：`generation/clusters.ts:307–312`，`openingLevels` 判定允许哪些层开洞；退台体既不出开口对象，也不切墙（切了就是无框通高洞）。
- **现状问题**：退台层处理是编排循环内的分支；“哪些层开洞、退台体开口口径”分散在 facade 选择与切墙调用之间。
- **目标形态**：`FloorAssemblySpec { levels: number[] | undefined; openAllowance: ... }`，装配器据此决定是否出开口、是否切墙、退台层如何落点。
- **实施步骤**：
  1. 抽楼层开洞判定纯函数（输入 `openingLevels` + `level`，输出是否允许开洞）；
  2. 退台规则（不开洞 / 不切墙）入规格；
  3. 对齐 facade 选择、开口编号与 `cutWalls` 调用顺序；
  4. 摘要回归。
- **风险**：开口编号沿用“先室内洞、后对外洞”的旧口径（`clusters.ts:241–244` 注释），拆分时编号顺序与层间前缀必须保持不变。

#### R1.3 外壳构造并入统一装配层

- **现状位置**：`generation/clusters.ts:279–282` 每层 `buildShell`；`283–292` 构造 `provisional` 组；`337–340` 回填 `openingIds`。`buildShell` 本体在 `doors/enclosure.ts:235`。
- **待核对**：是否存在重复构造路径——同一外壳规格被丢弃后重建；`buildShell`（enclosure）与 `buildShellFrame`（`scene/shell.ts:68`，对外导出）是否各自重算了一份外壳几何。
- **目标形态**：外壳规格一次构造，开口 id 回填走统一装配器；消除“就地构造 + 两段式回填”。
- **前置条件（先做）**：
  1. 全仓 grep `buildShell` / `buildShellFrame` 调用点，确认是否存在第二条构造路径；
  2. 若有重复几何，先抽共享外壳构造器，再并入统一装配层；
  3. 核对外壳顶面/屋顶板片口径与 `shell.ts` `shellTop` 一致（节点写高与出壳几何同口径）。
- **风险**：外壳高度随单层/多层切换（`shellHeight = multi ? floorHeight : spec.shell.height`），合并时不得丢掉该分支。

### R2 配置优先级链统一（中风险 · 现状已梳理，强制合并暂缓）

**目标**：把“全局默认 → 类别/角色覆盖 → 逐房覆盖”收敛为一层明确的规格类型；归一化与选件分层共用同一套类型，缺省值集中一层。

**现状核实（2026-12-14）**：覆盖优先级已在 `??` 兜底链与 archetype 过滤中显式实现，三层职责清楚，**未发现同一字段三处重复实现的冗余**。

| 覆盖层 | 字段与来源 | 落点 |
| --- | --- | --- |
| 全局默认层 | 墙/门/分支/边距/组/zone 缺省；骨架缺省覆盖上限 `DEFAULT_MAX_COVERAGE=0.42`；骨架词表 `DEFAULT_ARCHETYPES`；密度倍率缺省 `1` | `config/constants.ts`、`assignment/archetype.ts:67/77`、`autoplace.ts:108-109` |
| 角色/原型覆盖层 | 骨架按 `roles/area/themes/purposes` 过滤；主题/用途亲和倍率 `1.5 / 0.5`；骨架级 `maxCoverage / keepCenter / slots` 件数与配套倍率 | `assignment/archetype.ts` |
| 逐房/调用方覆盖层 | `options.maxCoverage` 覆盖骨架；`densityScale / decorDensityScale`；`densityById` 逐房倍率；normalize 把 `input.autoLayout` 补默认后传入 | `generation/autoplace.ts:147/166`、`config/normalize.ts` |

**覆盖优先级（以覆盖上限为例，`autoplace.ts:147`）**：`options.maxCoverage ?? archetype.maxCoverage ?? DEFAULT_MAX_COVERAGE`；密度：`densityScale × (densityById 逐房倍率 ?? 1)`。

**结论与处置**：
- 现状三层已清晰，归一化（normalize）、骨架规格（archetype）、落位参数（autoplace）各司其职；**不强制合并为同一规格类型**——该合并属结构性重构，耦合密度/配套倍率/覆盖上限，风险高且无功能等价收益。
- 后续若要统一，前置：先补一组覆盖优先级确定性回归，锁定三级兜底结果；再定义 `ResolvedLayoutConfig`（defaults → archetype/role → room override）逐层解析，保持现有 `??` 优先级不变。
- **风险**：覆盖口径耦合密度、配套倍率与同款上限，调整顺序或合并字段可能改摘要；必须先等价迁移、由回归守底，任一字段口径变化单独核对。

### R3 两套模型归一（暂缓 · 前置：确定性回归锁定现状）

> 以下两项当前随机/净距模型不同，**未补齐确定性回归前不得合并**。先锁现状结果，再逐用例归一。

#### R3.1 分配池抽取器统一

- **现状写法**：
  - `assignment/programs.ts:48`：`rng.float(0, total)`；
  - `assignment/purposeAssign.ts:66`、`assignment/archetype.ts:229`、`assignment/assets/weight.ts:19 / 235`：`rng.next() * total`。
- **核实结论（2026-12-14，对照框架 `rng.ts:48`）**：`float(min,max) = min + next()*(max-min)`，故 `float(0,total)` 与 `next()*total` **同一次 `next()`、同分布、同随机消耗，数学等价**——并非两套随机分布。差异只在**候选打分链**：programs 纯按 `weight` 抽（含 `minSeparation` 间隔、`exclusive` 独占）；purposeAssign 按 `weight × 角色亲和 × 邻间配套倍率` 打分，另有 `total<=0` 均分兜底。
- **为什么仍是两套**：两条装配链历史上独立演进，加权抽取器一直内嵌在各自流程里，未抽共享抽取器；候选构成、独占/配套语义不同，抽取器不能直接互换。
- **暂缓原因**：抽取器虽可统一，但内嵌流程耦合候选过滤与打分顺序；在 bit-exact 锁下合并需逐用例核对候选集合与打分次序，避免改摘要。
- **前置**：先补一组确定性回归，分别锁定两条链现状抽取结果。
- **目标**：抽共享加权抽取器（`next()*total`，按下标顺序找首个前缀和越过项），候选打分链各自保留；逐用例核对摘要不变。

#### R3.2 门洞避让模型归一

- **现状口径**：
  - `generation/template.ts:172–176`：避让半径 `radius` 取碰撞盒最大水平半宽（无碰撞盒兜底 `0.3`），判定 `door.width/2 + radius + clearance`；
  - `generation/sampling.ts:45`：固定 `0.3`，判定 `door.width/2 + clearance + 0.3`，不随碰撞盒半宽变化。
- **阶段 2 落地（谓词同源，半径口径保留）**：抽出 `generation/doorGuard.ts` 单一 `blockedByDoor(door, x, z, halfWidth, clearance)` 与 `doorAxisDistance`；template 链仍传碰撞盒最大水平半宽（无盒兜底 `0.3`），sampling 链仍传固定 `0.3`，两条半径策略未对齐，净距数值逐位不变。摘要 13 逐位一致、全量 174 通过 / 1 基线既有失败。
- **仍暂缓**：半宽口径与固定占位口径是否应归一、无盒兜底取值是否对齐，属净距口径决策；补避让用例回归锁定现状前不强合并。

### R4 待核对与清理项（低风险 · 可独立闭环）

| 编号 | 项 | 核实结论（2026-12-14） | 处置 |
| --- | --- | --- | --- |
| R4.1 | `assignment/catalog.ts` 本地窄声明 | 本地声明 `LayoutRole / PropAffinity / PROP_CLASS`，源码注释明确为"切断运行时传递依赖"的有意隔离；`CatalogAssetSpec` 是与 `AssetSpec` 对齐的本地超集 | **保留不合并**；如后续归一，先核实隔离边界与消费方 |
| R4.2 | `PropNoAsset` 诊断码 | `diagnostics.ts:59` 定义；全仓无 emit、无引用；测试工程不引用。`LayoutDiagnosticCode` 为公开导出契约 | **保留预留**：删除公开码表属改公开 API，按兼容底线不擅删；待确认是预留还是遗留后再清理 |
| R4.3 | `plan.ts` 弃用别名 | `LayoutBuilding`（`plan.ts:258`）仅定义与 `index.ts:220` 再导出，源码内部无消费方；`buildings` 字段在 `graph.ts / clusters.ts` 兜底双写，仍在使用 | **类型别名保留待外部确认**；`buildings` 字段不可删；无消费方确认后再去别名 |
| R4.4 | 立面容差 EPS | 全局 `LAYOUT_EPS=1e-6`（`util/num.ts`）用于网格几何/整数判定；立面 `EPS=0.01`（`facadeDetail/types.ts`）用于贴边候选，用途边界清晰。原 `geometry.ts:48`、`candidates.ts:45/54` 的 0.01 字面量已收拢到本地 `EPS` 常量 | **已等价收拢**；两套容差不得混用，全局 1e-6 不得进立面贴边判定 |
| R4.5 | 矩形双口径 | WH 网格口径与角点口径仍并存；跨模块改口径面大，易引坐标漂移 | **暂缓评估**，与 P3 谓词收敛同批处理，单独回归 |

## 4. 暂缓项与不可强推约束

- **两套随机抽取模型**（R3.1）：`rng.float(0,total)` 与 `rng.next()*total` 不并列统一前，不替换任一调用点。
- **两套门洞避让模型**（R3.2）：碰撞盒半宽口径与固定 0.3 净距口径，未锁回归前不合并谓词。
- **配置覆盖链**（R2）：覆盖顺序耦合密度/配套倍率，禁止在未列字段对照表时重排优先级。
- **角色/退台/外壳**（R1）：属流程语义迁移，不是纯搬运；若摘要出现差异即回退，先补回归再继续。
- 任何一步都不得顺手改打分权重、随机序列、ID 生成顺序或几何判定。

## 5. 执行顺序与门禁

**建议顺序**

1. **R4 待核对清理**：低风险、独立闭环，先清掉无消费方的死代码与歧义容差；
2. **R1 装配规格声明化**：等价抽取角色判定 / 退台开洞 / 外壳构造，摘要守底；
3. **R2 配置链统一**：先出字段对照与优先级表，再逐层归一化；
4. **R3 模型归一**：必须在确定性回归补齐之后，逐项核对摘要变化。

**每步门禁**

- `npm run build`（tsc）通过，无类型错误、无未清理的未用导入；
- 摘要子集 `legacy-digest / determinism / phase-isolation` **逐位一致**；
- 全量回归维持基线（174 通过 / 1 基线既有失败）；
- 任一步改了摘要或引入新失败：**回退**该步，先补确定性回归再动。

## 6. 实施回填区

> 每完成一个 R 步骤，在此回填：落点文件、等价抽取范围、build/摘要/全量回归结论、遗留风险。

- R1.1 角色判定规则表化：**已等价抽取**。角色优先级（entry → exit → main/branch）与上层保留规则下沉 `clusters/roles.ts` `resolveRoomRoles(rooms, ctx)`；编排入口只传角色上下文。判定结果逐位等价，build 通过、摘要 13 逐位一致、全量 174 通过 / 1 基线既有失败。
- R1.2 楼层退台 / 开洞规则规格化：**已等价抽取**。开洞允许判定下沉 `clusters/selection.ts` `openingAllowed(levels, level)`；退台层不开洞/不切墙口径不变。摘要逐位一致、全量 174 通过。
- R1.3 外壳构造并入统一装配层：**已核实，维持现状**。`buildShell`（enclosure.ts:235）只构造壳数据契约，仅 clusters.ts:277 一处调用；`buildShellFrame`（shell.ts:68）只消费壳数据出面板几何。不存在"丢弃后重建"的重复构造路径，不强行并入；后续若出现第二条壳数据构造路径再抽共享构造器。
- R2 配置优先级链统一：**现状已梳理，强制合并暂缓**。核实三层覆盖（全局默认 / 角色原型 / 逐房调用方）职责清楚，无同一字段三处重复；未做结构性类型合并（耦合密度/配套倍率，风险高、无等价收益）。后续统一前需先补覆盖优先级确定性回归。本轮无代码改动。
- R3.1 分配池抽取器统一：**阶段 1 已落地**。对照框架 `rng.ts:48`，`float(0,total)` 与 `next()*total` 数学等价（同一次 next、同分布），并非两套随机分布；差异在候选打分链。四处内嵌加权循环已统一复用 `assets/weight.ts` `weightedPick`：`programs.ts`（纯 weight 独占间隔）、`purposeAssign.ts`（权重×亲和×配套倍率）、`archetype.ts`（骨架权重×主题/用途亲和）、`autoplace/theme.ts`（主题权重×角色亲和）；候选构成、独占/间隔/配套/去重语义留在调用方。摘要 13 逐位一致、全量 174 通过 / 1 基线既有失败。
- R3.2 门洞避让模型归一：**阶段 2 部分落地**。抽出 `doorGuard.ts` 同源谓词 `blockedByDoor`，半径策略参数化（template 碰撞盒半宽 / sampling 固定 0.3），净距数值不变；两套半径口径是否归一仍暂缓，待补避让回归锁定现状。摘要 13 逐位一致。
- R3.3 流水线公共谓词收敛：**阶段 3 部分落地**。避让谓词同源 `doorGuard.ts`；sampling 占用盒点-盒判定复用 `geo/rect.ts` `rectContainsPoint`；autoplace 域房内/保留圆/重叠判定已复用 `geometry.ts`+`rect.ts`。统一 pipeline 主干暂缓：autoplace 主干深度耦合房间级状态，template/sampling 抽象度不同，待补三链对齐回归后再抽。摘要 13 逐位一致、全量 174 通过 / 1 基线既有失败。
- R4 待核对与清理项：**已核实闭环**。R4.1 有意隔离保留；R4.2/R4.3 公开契约预留，待外部确认消费方；R4.4 立面 0.01 字面量已收拢到 `EPS` 常量（build 通过、摘要 13 逐位一致、全量 174 通过 / 1 基线既有失败）；R4.5 矩形双口径暂缓评估。
