# SceneLayout 代码审计与重构分类文档

> 审计范围：`D:\Project\Main\Frame\TypeScriptPrj\TsWorkspace\Scene\SceneLayout\src`（51 个 `.ts` 源文件，约 1.16 万行）。
> 审计目标：识别**重复逻辑、冗余/死代码、错误或存疑逻辑**，并按可模块化重构的方向分类，给出目标结构与实施优先级。
> 说明：行号基于当前工作区源码；`build/`、`node_modules/` 为产物与依赖，不纳入问题统计。
> 配套规划：`DECLARATIVE-REFACTOR.md`（命令式硬编码 → 声明式策略表 + 统一求解器的目标形态与分阶段路线）。

---

## 1. 总体结论

- 模块职责在 README 层面对齐良好（骨架 / 房门 / 墙体 / 装配 / 屋顶 / 地面 / 校验分层），但**底层原语没有收成单一事实源**：同一套数值工具、矩形几何、换轴判定、门邻接计算在 5～8 个文件里各写一份，口径存在漂移风险。
- 存在**已确认的配置校验缺陷**（屋顶 `hip` 被白名单漏掉）、**错误码混用**、**未使用的诊断码与形参**、**被丢弃后重复构造的结果**等问题。
- 四个巨型文件（`ground.ts` 1160 行、`autoplace.ts` 1076 行、`config.ts` 781 行、`graph.ts` 742 行）各自承担了 3～4 类职责，是后续拆分的主要对象。
- 框架 `scene-framework` 已经提供 `clamp / clampInt / roundTo` 等数值工具，本地多份同名实现属于重复造轮子。

### 问题分级约定

| 级别 | 含义 | 处置建议 |
| --- | --- | --- |
| **P0 缺陷** | 会导致错误结果或合法配置被拒 | 优先修复 |
| **P1 收敛** | 重复原语/类型，口径可能漂移 | 抽公共层替换 |
| **P2 抽取** | 跨模块重复流程/判定 | 建中间层统一 |
| **P3 拆分** | 单文件多职责、可维护性差 | 按职责拆文件 |

---

## 2. 模块职责与问题标签总览

| 文件 | 行数 | 主要职责 | 主要问题标签 |
| --- | ---: | --- | --- |
| `ground.ts` | 1160 | 平台求解、装配落位、地面审计、矩形工具 | P3 四职责混杂；P1 矩形/工具重复；P1 EPS |
| `autoplace.ts` | 1076 | 房间内散件/簇/排布置位、覆盖预算 | P3 单体过大；P1 clamp/EPS/包含；P2 门归属重复 |
| `config.ts` | 781 | 配置类型、规范化、校验 | P1 区间校验重复；P0 屋顶白名单漏 `hip`；P2 错误码口径 |
| `graph.ts` | 742 | 房间生长、连通、房门、节点/占地 | P2 生长/枚举循环重复；P1 换轴重复；冗余别名 |
| `assets.ts` | 636 | 资产规格、占地、碰撞盒、选件权重 | P1 换轴重复；P2 加权抽取；未使用形参 |
| `clusters.ts` | 561 | 成组布局、楼层、入口/撤离分配 | P2 门归属重复；P1 矩形换算重复；P0 存疑入口/撤离侧；冗余重建 |
| `modular/facadeDetail.ts` | 481 | 立面分带、开窗/挂件布点 | P1 clamp/intersects/重复矩形；P1 EPS |
| `validate.ts` | 459 | 布局计划连通/重叠/越界校验 | P1 区间/包含/换轴重复；P2 邻接边重复；错误码混用 |
| `index.ts` | 458 | 桶式再导出 | 格式化缺陷；导出面过大 |
| `plan.ts` | 454 | 布局计划核心类型 | 弃用别名层；矩形类型同构 |
| `audit.ts` | 386 | 占地/隔离/通行审计 | P1 clamp/类型重复；适配器绕弯 |
| `catalog.ts` | 370 | 目录分类、阈值、规格转换 | P1 类型本地重声明；`PropAffinity` 与 `assets.ts` 重复 |
| `scene.ts` | 326 | 计划 → 场景节点组装 | P3 实体映射重复；P1 组矩形换算重复 |
| `formation.ts` | 311 | 排/阵/簇座位生成 | P1 clamp/EPS/包含；P1 换轴（sin 口径） |
| `archetype.ts` | 287 | 房间原型槽位与覆盖上限 | 依赖密度层，结构清晰 |
| `enclosure.ts` | 257 | 围合判定、墙体切洞、封闭性 | P1 EPS/包含；P2 覆盖房间重复计算 |
| `modular/massing.ts` | 231 | 体块裁剪、占地占用 | P1 重叠判定/矩形重复 |
| `regions.ts` | 215 | 区域划分与房重叠 | P1 重叠/矩形重复 |
| `shell.ts` | 195 | 外壳围合矩形、墙顶标高 | P1 组矩形换算重复 |
| `roof/planner.ts` | 203 | 坡顶脊线/坡面纯数据规划 | P1 屋顶缺省坡度双份；与 `shell.ts` 缺省值需对齐 |
| `modular/partition.ts` | 181 | 网格二分切房 | P1 本地矩形/面积工具重复 |
| `purpose.ts` | 175 | 用途身份规格与权重 | P1 权重表与 `theme.ts` 重复 |
| `programs.ts` | 74 | 内容预算分配 | P2 与 `purposeAssign.ts` 流程平行重复 |
| `purposeAssign.ts` | 103 | 用途身份分配 | P2 候选过滤/独占/加权重复；类型再导出冗余 |
| 其余（doors/walls/rooms/anchors/template/sampling/density/theme/spatial/streams/freeRects/zone/aabb/layers/modular frame/panels/facade、roof geometry/audit、terrain bands、random registry/sceneRandom、budget/diagnostics） | — | 各专用计算与契约类型 | 详见第 3～5 节 |

---

## 3. 重复逻辑清单（P1 / P2）

### 3.1 数值原语：`clamp` / `round` / `EPS` 多处复制

| 原语 | 出现位置 | 问题 |
| --- | --- | --- |
| `clamp(value, min, max)` | `audit.ts:408`、`autoplace.ts:1143`、`formation.ts:127`、`template.ts:179`、`modular/facadeDetail.ts:184` | 5 份同构实现；框架 `scene-framework/math/num.ts` 已导出 `clamp`、`clampInt`，应直接复用 |
| `round`（×1000 取整） | `config.ts:832`、`validate.ts:489` | 2 份；框架已有 `roundTo(value, digits)`，口径需统一 |
| `EPS = 1e-6` | `walls.ts:23`、`validate.ts:13`、`enclosure.ts:20`、`autoplace.ts:100`、`formation.ts:125`、`ground.ts:229` | 6 份；`facadeDetail.ts:148` 又另用 `EPS = 0.01`，容差口径不统一 |
| `clamp01` | `formation.ts:176`（本地）；框架 `num.ts` 口径 | 本地再写一份，应复用 |

**重构方向**：建 `src/util/num.ts`（或直接从框架 re-export），统一 `clamp / clampInt / clamp01 / roundTo / EPS`；删除本地副本。

### 3.2 四分之一朝向换轴判定：同一规则 5 处实现

判定规则：正交朝向（0 / ±π/2 / π）时局部 u 轴落在世界 z 轴上，需交换宽深。

| 位置 | 写法 |
| --- | --- |
| `modular/frame.ts:42` `isQuarterTurn` | `Math.abs(Math.cos(yaw)) < 0.5` |
| `aabb.ts:39` | `Math.abs(Math.cos(prop.yaw)) < 0.5` |
| `graph.ts:655` | `Math.abs(Math.cos(prop.yaw)) < 0.5` |
| `assets.ts:229` `extentOf` | `Math.abs(Math.cos(yaw)) < 0.5` |
| `formation.ts:158` | 等价的 `Math.abs(Math.sin(yaw)) > 0.5` |

**问题**：cos 版与 sin 版并存；`frame.ts` 注释已说明 cos 版对 `yaw = π` 更稳，但其他文件未跟进。
**重构方向**：以 `modular/frame.ts` 的 `isQuarterTurn / axisExtent / footprintAtYaw / halfAtYaw` 为唯一实现，`aabb.ts`、`graph.ts`、`assets.ts`、`formation.ts` 改为引用，删除本地换轴分支。

### 3.3 矩形几何：同构类型与包含/重叠/间隙判定分裂

#### 3.3.1 矩形类型（两套口径并存，约 11 处本地定义）

- **角点口径** `{ minX, minZ, maxX, maxZ }`：`audit.ts` `AuditBox/AuditRect`、`sampling.ts` `SampleBox`、`autoplace.ts` `Box/PlacedBox`、`regions.ts` 区域矩形。
- **原点+尺寸口径** `{ x, z, w, d }`：`rooms.ts` `Rect`、`plan.ts` `LayoutGridRect`、`freeRects.ts` `GridRect`、`facadeDetail.ts` `Rect`、`partition.ts` `Rect`、`massing.ts` `MassingRect`。
- `ground.ts:27` `GroundRect` 为 `{ min: {x,z}, max: {x,z} }` 第三套包装。

**问题**：语义相同的矩形在各模块各声明一次，字段名/口径不一致，跨模块传递时反复做形状转换；`aabb.ts` 的 `Aabb` 与 `SampleBox/AuditBox` 实际同构。
**重构方向**：定义统一 `Rect2D`（角点口径为基准，提供 `rectFromWH / rectToWH` 适配器），所有本地矩形类型改为别名或适配器，见第 6 节目标结构。

#### 3.3.2 包含 / 重叠 / 间隙谓词重复

| 判定 | 位置 | 重复对象 |
| --- | --- | --- |
| 点在矩形内 | `enclosure.ts:244` `insidePoint`、`validate.ts:461` `inside`、`formation.ts:162` `insideBounds`、`autoplace.ts:893` `insideRoom` | 同一套点包含判定，容差参数各不相同 |
| 矩形重叠 | `rooms.ts` `intersects`、`regions.ts:166` `overlapsGrid`、`facadeDetail.ts:171` `intersects`、`massing.ts:180` `rectanglesOverlap`、`validate.ts:56` 内联 | 5 份 AABB 重叠判定 |
| 一维区间间隙 | `groups.ts:168` `axisGap`（返回 `number`）、`validate.ts:447` `axisGap`（返回 `{ value, overlap }`） | 同函数两套返回形态 |
| 矩形并集/中心 | `shell.ts:53` `groupRectWorld`、`scene.ts:326` `groupCenterWorld`、`ground.ts:1019` `unionGroundRect`、`aabb.ts` 并集工具 | 组矩形包络与重心计算重复 |

**重构方向**：几何层提供 `rectsOverlap / rectContainsPoint / rectGap / rectUnion / rectCenter / rectIntersection`，各调用点替换。

### 3.4 门归属与邻接计算：同一索引建了 4 遍

| 位置 | 计算内容 |
| --- | --- |
| `graph.ts:270` 附近 `doorsByRoom` | 房间 id → 房门列表 |
| `clusters.ts:254` 附近 `doorsByRoom` | 同上，第二份实现 |
| `autoplace.ts:215` `roomDoors` | 每房过滤邻接门（内联 filter） |
| `doors.ts` `collectAdjacency` | 相邻房对、共享边轴、重叠区间 |
| `validate.ts:447` 附近 `sharedOverlap` | 重复计算共享边/区间，与 `doors.ts` 口径重叠 |

**问题**：门邻接关系在生成端、校验端、布置端各自推导；任一边界口径调整都会漏改其他副本。
**重构方向**：建 `src/doors/relations.ts`，统一 `doorsByRoom / neighborMapOf / sharedAdjacency`，`graph / clusters / autoplace / validate` 全部引用。

### 3.5 门洞避让：三套半径公式

| 位置 | 避让口径 |
| --- | --- |
| `template.ts:164` `blocksDoor` | `door.width/2 + radius + clearance`，`radius` 取碰撞盒半宽或缺省 0.3 |
| `sampling.ts:42` `samplePoint` | `door.width/2 + clearance + 0.3` |
| `autoplace.ts` 门区/主脊判定 | 按 `spatial` 度量与门宽推导缓冲纵深 |

**问题**：门洞净距在模板拦截、抽样、自动布置三处各算一次，缺省半径（0.3 / 碰撞盒半宽）口径不一致。
**重构方向**：抽 `doorClearance(door, radius, clearance)` 单一谓词与半径解析函数，三处共用。

### 3.6 加权随机抽取：独立实现 3 份

| 位置 | 形态 |
| --- | --- |
| `assets.ts:275` `weightedPick` | 总权重 + cursor 抽取，全 0 时均分兜底 |
| `programs.ts` 内候选加权 | 同上 cursor 流程 |
| `purposeAssign.ts` 内候选加权 | 同上 cursor 流程 |

**问题**：权重截断（`Math.max(0, w)`）、全零兜底、尾项回退等边界处理在三处各写一遍，容易出现不一致。
**重构方向**：`util/random.ts` 提供 `weightedPick<T>(items, weightOf, rng)`，programs/purposeAssign/assets 复用。

### 3.7 用途 / 主题权重表重复

- `purpose.ts:27` `PURPOSE_CAST_WEIGHT`：`primary 3 / companion 1.6 / accent 0.6 / forbidden 0`。
- `theme.ts` `THEME_WEIGHT`：`primary 3 / companion 1.6 / accent 0.6`，数值与上者重复。

**问题**：主题分级与用途分级共用同一套梯度数值，却分两处维护，调整梯度时需同步两份。
**重构方向**：权重梯度收敛到一处（建议 `purpose.ts` 或独立 `weights.ts`），`theme.ts` 引用。

### 3.8 房间/组世界坐标换算重复

- `graph.ts:243–256`：网格矩形 → 世界 `LayoutRoom`。
- `clusters.ts:148–171`：同上，第二份；`roomIdOf` 再逐字段比较矩形找 id。
- `shell.ts:53` `groupRectWorld`、`scene.ts:326` `groupCenterWorld`：组矩形包络/重心各算一遍。

**重构方向**：几何/换算层提供 `gridRectToRoom / groupRectWorld / groupCenterWorld`，生成端与组装端共用。

---

## 4. 冗余与死代码清单

| # | 位置 | 问题 | 级别 | 处置 |
| --- | --- | --- | --- | --- |
| R1 | `diagnostics.ts:58` `PropNoAsset` | 诊断码已定义，但全仓源码无任何 emit 点（`autoplace.ts` 只发 `PropNoSeat` / `PropCoverageBudget`） | P1 死代码 | 要么补 emit 路径，要么删除该码 |
| R2 | `random/sceneRandom.ts:150` `streamRoot` | 仅为 `registry.streamRootOf` 的单行转发，无附加逻辑 | P1 冗余层 | 删除转发，调用方直接用 registry |
| R3 | `plan.ts` `LayoutBuilding`、`buildings` 别名 | 已标注弃用的兼容别名 | P1 兼容层 | 确认无外部依赖后移除 |
| R4 | `clusters.ts:284` 与 `:331` | 先以空开口列表 `buildShell([])` 得到一个随后被丢弃的结果，之后又重建一次外壳 | P2 重复构造 | 合并为一次构造，开口 id 先收集再传入 |
| R5 | `graph.ts:350` `contentDoors = doors` | 纯别名赋值，无任何转换或用途 | P1 冗余 | 直接删除别名 |
| R6 | `audit.ts:247–253` | 为调用 `resolveBounds` 临时拼装一个 `WalkAuditOptions` 形状对象，适配器绕弯 | P2 绕路 | 给 `resolveBounds` 补一个轻量入参重载，避免拼对象 |
| R7 | `purposeAssign.ts:114–115` | 模块内再导出 `PurposeSpec / LayoutRole` 类型，多一层类型中转 | P1 冗余 | 类型导出收口到 `index.ts` |
| R8 | `assets.ts:246` `colliderOf` 形参 `_yaw` | 签名保留但函数体未使用 | P1 死参数 | 移除形参或注明保留原因 |
| R9 | `config.ts` 区间校验段 | `branch / corridors / programs / loot / spawn / decor / groups / openings / levels` 重复同一套“非负整数且 min≤max”检查模式 | P2 重复流程 | 抽 `validateRange(bag, range, code, path, min)` 助手 |
| R10 | `scene.ts` 各实体节点构造 | floor / door / wall / prop / anchor 五段重复“落位 → push → 展开 params” | P3 重复模板 | 抽按实体类型的映射器（见 6.F） |
| R11 | `build/index.d.ts.bak`、`build/index.js.bak` | 陈旧备份产物留在构建目录 | 清理项 | 删除，不纳入版本管理 |
| R12 | `index.ts:266` | `} from "./ground.js";export {` 缺少换行，格式化缺陷（语义有效） | 清理项 | 重新格式化桶文件 |

---

## 5. 错误与存疑逻辑清单

### 5.1 P0 已确认缺陷

#### E1 屋顶白名单漏掉 `hip`，合法四坡顶被配置校验拒绝
- 类型定义：`plan.ts` `RoofStyle = "flat" | "gable" | "shed" | "hip" | "none"`。
- 校验代码：`config.ts:718` 合法档为 `["flat", "gable", "shed", "none"]`，**未包含 `hip`**。
- 规划实现：`roof/planner.ts:183` 已支持 `hip`（主坡 + 两端三角形端坡）。
- **后果**：配置 `roof: "hip"` 会被 `ConfigGroupInvalid` 误判为非法档，而规划层本可处理。
- **修复**：白名单补齐 `"hip"`（或直接从 `RoofStyle` 派生枚举，避免两份清单漂移）。

#### E2 校验期与配置期错误码混用
- `validate.ts:180`：空墙段报 `PlanEmpty`；`:183`：墙厚/墙高非法报 `ConfigWallInvalid`。
- **问题**：`validate.ts` 是计划结果校验，`ConfigWallInvalid` 属配置期错误码；反过来配置校验里也混入了计划期语义。错误码分类不清会导致诊断定位错位。
- **修复**：按“配置校验 / 计划校验”两套错误码归类，校验端只发计划期码。

### 5.2 P0 需复核的存疑逻辑

#### E3 撤离组选极端时入口侧/撤离侧参数可能传反
- `clusters.ts:188–191`：
  - 入口组：`pickExtremeGroup(groundGroups, entrySide, grid, "near")`；
  - 撤离组：`pickExtremeGroup(groundGroups, entrySide, grid, "far", entryGroup.envelope.id)`。
- **疑点**：撤离组的极端判定第二参仍传 `entrySide`。若 `exitSide` 与 `entrySide` 不同（非对侧布局），“离入口侧最远”并不等价于“贴撤离侧最近”。
- **建议**：结合 `pickExtremeGroup` 的 `near/far` 语义复核；撤离组应按 `exitSide`（或入口侧的对侧）选取。此项需用种子用例回归确认，暂不作为定论。

### 5.3 P1 性能与口径问题

#### E4 墙段覆盖房间重复全量扫描（O(房间数 × 墙段数)）
- `walls.ts:138` `coveredRooms`：对每条墙段重新遍历全部房间判定包含。
- `enclosure.ts:254` `coveredRoomIds`：同样重扫全部房间。
- **问题**：`LineSpan` 本身已携带 `roomId`，覆盖集合可由 span 直接归集，无需二次几何判定。
- **修复**：从已合并 span 的 `roomId` 归集覆盖房间；删除房间重扫。

#### E5 组包膜与网格边界存在双份判定口径
- `config.ts:711`：包膜宽深 + 2×margin 与网格宽深比较；`groups.ts` 内部另有 envelope 边界判定。
- **问题**：两处边界口径若不一致，会出现“配置放行、生成越界”或反之。
- **修复**：边界比较收敛到一处，配置校验与生成共用同一判定函数。

#### E6 屋顶缺省坡度/坡高双份来源
- `roof/planner.ts:18` `DEFAULT_ROOF_RISE = 1.2`、`config.ts`/`shell.ts` 内 gable/shed 缺省坡高（1.2 / 0.9 量级）另列。
- **问题**：屋顶风格缺省表分散在规划层与外壳层，调整风格缺省值需同步多处。
- **修复**：屋顶缺省（出檐、坡高、坡度）集中到 `roof/defaults.ts`，`shell.ts` 与 `planner.ts` 引用。

---

## 6. 模块化重构分类与目标结构

### 6.1 建议的分层方向

| 层次 | 抽取内容 | 现状对应 | 依赖 |
| --- | --- | --- | --- |
| **A. 几何基础层** `geo/` | 统一 `Rect2D`；重叠/包含/间隙/并集/中心/交集；换轴与局部框架 | `aabb.ts`、`rooms.ts`、`freeRects.ts`、`audit.ts`、`sampling.ts`、`autoplace.ts` Box、`regions.ts`、`ground.ts` 矩形工具、`modular/frame.ts` | 无（纯数学） |
| **B. 数值与随机层** `util/` | `clamp/clampInt/clamp01/roundTo/EPS`（优先复用框架）；`weightedPick`；`shuffle` | 各文件本地 clamp/round/EPS；`assets.ts` 加权抽取；`graph.ts` shuffle | 框架 |
| **C. 门与邻接层** `doors/` | 门归属索引、邻接房对、共享边/区间、门洞避让谓词 | `doors.ts`、`graph.ts`/`clusters.ts`/`autoplace.ts` 门归属、`validate.ts` 邻接、`template.ts`/`sampling.ts` 避让 | A、B |
| **D. 分配池层** `assignment/` | 候选过滤（角色/材质/主题/用途）、独占声明、最小间距、加权抽取骨架 | `programs.ts`、`purposeAssign.ts`、`assets.ts` 选件、`archetype.ts` 槽位 | A、B、C |
| **E. 校验层** `validation/` | 区间校验助手、连通分量 BFS、重叠/越界/封闭性判定、错误码归类 | `validate.ts`、`config.ts` 校验段、`audit.ts`、`enclosure.ts` 封闭性 | A、B |
| **F. 场景组装层** `scene/` | 计划 → 节点的实体映射器（地坪/门/墙/物件/锚点/组） | `scene.ts` 五段重复模板、`shell.ts` 组矩形换算 | A、C |
| **G. 领域生成层**（保持现状，按职责拆文件） | 骨架生长、成组布局、地面求解、装配落位、屋顶规划、立面细节 | `graph.ts`、`clusters.ts`、`ground.ts`、`budget.ts`、`roof/*`、`modular/*` | A～F |

### 6.2 目标目录结构（建议）

```
src/
├── geo/
│   ├── rect.ts            # Rect2D 统一类型 + 适配器（WH/角点/min-max）
│   ├── rectOps.ts         # overlap / containsPoint / gap / union / center / intersection
│   └── frame.ts           # 换轴判定、局部→世界框架（迁入现有 modular/frame.ts）
├── util/
│   ├── num.ts             # clamp / clampInt / clamp01 / roundTo / EPS（re-export 框架）
│   └── random.ts          # weightedPick / shuffle
├── doors/
│   ├── relations.ts       # doorsByRoom / neighborMapOf / sharedAdjacency
│   └── clearance.ts       # 门洞避让谓词与半径解析
├── assignment/
│   ├── pool.ts             # 候选过滤、独占、最小间距
│   ├── programs.ts         # 内容预算分配（迁入）
│   └── purpose.ts         # 用途身份分配（迁入，与 programs 共用池骨架）
├── validation/
│   ├── ranges.ts           # 区间/整数校验助手
│   ├── connectivity.ts    # 通用 BFS 连通分量
│   └── planAudit.ts       # 计划重叠/越界/封闭性校验
├── scene/
│   ├── assemble.ts         # 计划 → 场景节点主流程
│   └── mappers.ts         # 地坪/门/墙/物件/锚点实体映射器
├── ground/
│   ├── pads.ts            # 平台求解（现有 ground.ts 前半）
│   ├── seating.ts         # 装配体落位
│   ├── audit.ts           # 地面指标审计
│   └── rectUtils.ts       # 地面矩形工具（并入 geo/rectOps）
├── roof/
│   ├── defaults.ts         # 出檐/坡高/坡度缺省
│   ├── planner.ts         # 脊线/坡面规划
│   ├── geometry.ts        # 板片/椽/檐口几何
│   └── audit.ts
├── modular/                # 体块/分区/墙板/立面细节/局部框架（维持子目录）
├── terrain/
├── random/
├── plan.ts                 # 核心类型（保留，清理弃用别名）
├── config.ts               # 类型 + 规范化（校验迁入 validation/）
└── index.ts
```

### 6.3 巨型文件拆分建议（P3）

| 文件 | 现职责 | 建议拆分 |
| --- | --- | --- |
| `ground.ts` (1160) | 平台求解 / 装配落位 / 地面审计 / 矩形工具 | 拆 `ground/pads.ts`、`ground/seating.ts`、`ground/audit.ts`；矩形工具并入 `geo/` |
| `autoplace.ts` (1076) | 候选池 / 座位枚举 / 簇排 / 覆盖预算 / 主题用途加权 | 拆 `assignment/pool.ts`、`autoplace/seats.ts`、`autoplace/clusters.ts`、`autoplace/budget.ts`；加权并入 `util/random.ts` |
| `config.ts` (781) | 配置类型 / 规范化 / 校验 | 类型留 `config.ts`；规范化拆 `config/normalize.ts`；校验迁入 `validation/ranges.ts` |
| `graph.ts` (742) | 房间生长 / 连通 / 房门 / 节点占地 | 生长拆 `layout/grow.ts`；房门并入 `doors/relations.ts`；占地判定并入 `geo/` |
| `clusters.ts` (561) | 成组布局 / 楼层 / 入口撤离 / 外壳重建 | 拆 `layout/clusters.ts`、`layout/levels.ts`；外壳构造并入 `scene/assemble.ts` |
| `facadeDetail.ts` (481) | 分带 / 开窗 / 挂件布点 / 候选生成 | 拆 `modular/facadeBands.ts`、`modular/facadeSlots.ts` |

---

## 7. 重构实施优先级

### 阶段一：P0 缺陷修复（低风险、先做）
1. 补齐 `config.ts:718` 屋顶白名单的 `"hip"`（或改为由 `RoofStyle` 派生）。
2. 归类 `validate.ts` 错误码：移除计划校验里的 `ConfigWallInvalid` 等配置期码。
3. 复核 `clusters.ts:190` 撤离组入口/撤离侧参数，用种子用例回归。
4. 清理死代码：`PropNoAsset`、`streamRoot` 转发、`contentDoors` 别名、`_yaw` 死形参、`.bak` 产物、`index.ts:266` 格式化。

### 阶段二：P1 原语收敛（消除漂移面）
1. 建 `util/num.ts`，统一 `clamp/clampInt/clamp01/roundTo/EPS`，删除 5 份本地 clamp、2 份 round、6 份 EPS。
2. 以 `geo/frame.ts` 为唯一换轴实现，替换 `aabb/graph/assets/formation` 本地换轴分支。
3. 定义 `Rect2D`，逐步把各本地矩形类型改为别名/适配器；重叠/包含/间隙判定迁入 `geo/rectOps.ts`。

### 阶段三：P2 中间层抽取
1. 建 `doors/relations.ts` 与 `doors/clearance.ts`，统一门归属、邻接、门洞避让。
2. 建 `assignment/pool.ts`，合并 `programs.ts` 与 `purposeAssign.ts` 的候选过滤/独占/间距/加权骨架。
3. 抽 `validation/ranges.ts` 区间校验助手，收敛 `config.ts` 重复校验段；通用 BFS 连通分量归 `validation/connectivity.ts`。
4. 合并 `clusters.ts` 被丢弃的外壳重建；消除 `audit.ts` 适配器绕弯。

### 阶段四：P3 大文件拆分
1. 按 6.3 表拆分 `ground / autoplace / config / graph / clusters / facadeDetail`。
2. 组装端抽实体映射器（`scene/mappers.ts`），消除 `scene.ts` 五段重复模板。
3. 屋顶缺省值集中到 `roof/defaults.ts`，对齐 `shell.ts` 与 `planner.ts`。

### 实施约束（与项目既有纪律一致）
- 所有抽取保持**纯函数、零 THREE、零 DOM、零随机**口径；同输入必须逐位一致。
- 每步替换后跑现有种子/用例回归，保证缺省配置下行为与基线一致。
- 先收敛公共层、再拆大文件；避免在重复副本上继续打补丁。

---

## 附录 A：关键重复项速查表

| 类别 | 数量（处） | 主要文件 |
| --- | ---: | --- |
| `clamp` 本地实现 | 5 | audit / autoplace / formation / template / facadeDetail |
| `round` 本地实现 | 2 | config / validate |
| `EPS` 本地常量 | 6 | walls / validate / enclosure / autoplace / formation / ground |
| 换轴判定 | 5 | frame / aabb / graph / assets / formation |
| 矩形类型本地定义 | ~11 | rooms / plan / freeRects / facadeDetail / partition / massing / audit / sampling / autoplace / regions / ground |
| 包含/重叠谓词 | 9+ | enclosure / validate / formation / autoplace / regions / facadeDetail / massing / rooms |
| 门归属索引 | 4 | graph / clusters / autoplace / doors |
| 加权抽取 | 3 | assets / programs / purposeAssign |
| 权重表重复 | 2 | purpose / theme |

## 附录 B：待复核条目清单

1. `clusters.ts:190` 撤离组极端判定使用 `entrySide` 是否应为 `exitSide`（E3）。
2. `config.ts:711` 与 `groups.ts` 包膜边界判定口径是否完全一致（E5）。
3. `PropNoAsset` 诊断码是缺失 emit 路径，还是历史遗留应删除（R1）。
4. `plan.ts` 弃用别名（`LayoutBuilding` / `buildings`）是否仍有外部消费方（R3）。
5. `facadeDetail.ts` 局部 `EPS = 0.01` 与全局 `1e-6` 的适用边界，是否需要分场景保留（3.1）。

---

## 附录 C：实施记录（2026-12-14）

### C.1 已落地改动

**阶段一（P0 缺陷 / 死代码）**
- `plan.ts`：新增 `ROOF_STYLES` 共享清单；`config.ts` 屋顶校验改为引用该清单，补齐此前漏掉的 `"hip"`（E1）。
- `diagnostics.ts`：新增计划期错误码 `WallInvalid`；`validate.ts` 空墙段 / 墙厚高非法改用该码，不再混用 `ConfigWallInvalid`（E2）。
- `clusters.ts`：撤离组极端判定由“离入口侧最远”改为“贴撤离侧最近”，传 `exitSide`（E3，对侧布局下选择结果不变）。
- 删除冗余：`sceneRandom.ts` 单行转发 `streamRoot` 及其桶导出；`graph.ts` 纯别名 `contentDoors`；`build/*.bak` 陈旧产物；`index.ts:266` 缺换行格式化。
- 保留未动：诊断码 `PropNoAsset`、`plan.ts` 弃用别名 `LayoutBuilding/buildings`、`colliderOf` 未用形参 `_yaw`——均属对外契约或兼容层，需确认外部消费方后再删。

**阶段二（P1 原语收敛）**
- 新增 `src/util/num.ts`：`clamp/clampInt/clamp01` 复用框架；`roundTo` 本地按同公式补一份（当前安装框架 build 未导出 `roundTo`）；`LAYOUT_EPS = 1e-6` 为共享容差。
- 本地 `clamp`（audit/autoplace/formation/template/facadeDetail）、`round`（config/validate）、`EPS`（walls/validate/enclosure/autoplace/formation/ground）全部改为引用共享层；`formation.ts` 内联 `clamp01` 一并移除。
- 新增 `src/geo/rect.ts`：`Rect2D` + `axisGap1D/axisGapWithOverlap/rectsOverlap/rectContains/rectContainsPoint/rectExpanded/rectUnion/rectIntersection/rectCenter`。
- `aabb.ts` 谓词改为委托 `geo/rect.ts`，`Aabb` 为 `Rect2D` 别名；`groups.ts`、`validate.ts` 一维间隙改为引用共享助手。
- 换轴判定统一到 `modular/frame.ts` 的 `isQuarterTurn`：`aabb/graph/assets/formation` 本地 `cos/sin` 分支全部替换。

**阶段三（P2 中间层抽取）**
- `doors.ts` 新增 `doorsByRoom`：`graph.ts`、`clusters.ts` 两处自建“房间→门 id”索引删除。
- `clusters.ts` 外壳只构造一次：屋顶/坡高/女儿墙与开洞无关，最终组只回填 `openingIds`，消除第二次 `buildShell` 重算。
- `config.ts` 抽出模块级 `countRangeOk(range, minFloor)`，收敛 programs/corridors/loot/spawn/decor/groups/openings/levels 共 8 处重复的整数区间校验。

### C.2 验证基线
- `npm run build`（tsc）通过，无类型错误。
- 外部用例：174 通过；**1 个失败为基线既有问题**（`modular.test.ts` 分区“浅进深 4×2”用例），与本次改动无关，改动前后均失败。

### C.3 暂缓 / 待下阶段处理
- **分配池层（D）**：`programs.ts` 与 `purposeAssign.ts` 的候选过滤/独占/间距/加权骨架暂未合并——两者随机抽取口径不同（`rng.float(0,total)` vs `rng.next()*total`），且用途侧多了邻间亲和/配套倍率；强行统一会改变种子摘要。待补一组确定性回归后再抽 `assignment/pool.ts`。
- **门洞避让谓词**：`template.ts`（按物件碰撞盒半宽）与 `sampling.ts`（固定 0.3 净距）是两套避让模型，暂未合并。
- **P3 大文件拆分**：`ground / config / autoplace / graph` 已按 6.3 表分层（见 C.6–C.9）；`clusters.ts` 已按职责下沉为 `clusters/{selection,stairs,aggregate}.ts`（见 C.10）；`modular/facadeDetail.ts` 已按职责下沉为 `facadeDetail/{types,geometry,candidates,sample}.ts`（见 C.10）；`validation/validate.ts` 已按职责下沉为 `validate/{predicates,structure}.ts`（见 C.10）；`assignment/assets.ts` 已按职责下沉为 `assets/{types,normalize,geometry,weight,pool}.ts`（见 C.10）；`plan.ts` 的 digest 纯计算已下沉 `plan/digest.ts`，桶保留类型契约（见 C.10）；`scene/assemble.ts` 实体映射器已按实体族下沉 `assemble-{types,spaces,items,structure}.ts`（见 C.10）。`roof/defaults.ts` 已集中缺省值。
- 矩形类型（WH 网格口径：`rooms/freeRects/partition/massing`）与角点口径仍并存，未做强制归一。

### C.4 第二轮实施（P3 已落地部分）

- **屋顶缺省集中**：新增 `roof/defaults.ts`，`ROOF_RISE_BY_STYLE / ROOF_PARAPET_BY_STYLE / DEFAULT_ROOF_RISE` 为唯一口径；`enclosure.ts` `buildShell` 与 `roof/planner.ts` 改为引用，删除两处硬编码坡度/女儿墙表。
- **autoplace 子模块抽取**：
  - `autoplace/caps.ts`：单房同款上限 `useCapOf`、全图同款上限 `globalCapOf`（纯函数，无几何无随机）。
  - `autoplace/theme.ts`：`themeOf`、`pickThemeSpec`（主题标签与主题权重抽取）。
  - `autoplace.ts` 主体只保留候选编排、座位枚举、分区与落位。
- **scene 组矩形复用**：`scene.ts` `groupCenterWorld` 不再重写包络遍历，改为复用 `shell.ts` `groupRectWorld` 后取中心，消除第二份并集几何。
- **type 中转清理**：删除 `purposeAssign.ts` 对 `PurposeSpec / LayoutRole` 的无用再导出与对应未用导入。

**第二轮验证**：`tsc` 构建通过；`legacy-digest / determinism / phase-isolation` 摘要逐位一致；全量 174 通过，仅 1 个基线既有分区用例失败。

**仍待下阶段（P3 剩余）**
- `ground.ts` 拆 `pads / seating / audit / rectUtils`；`autoplace.ts` 剩余座位/朝向/分区函数成组迁出；`config.ts` 规范化与校验拆 `config/normalize.ts`、`config/validate.ts`；`graph.ts / clusters.ts` 生长与楼层逻辑分组；`scene/assemble.ts` 地坪/门/墙/物件/锚点实体映射器已下沉（见 C.10）。
- `catalog.ts` 本地窄声明（`LayoutRole / PropAffinity / PROP_CLASS`）为有意的依赖隔离，未合并；如后续要归一需先确认分层意图。

### C.5 第三轮实施（模块目录分类归置）

按 6.2 目标结构，把原先平铺在 `src/` 根目录的 36 个源文件按职责归入分类目录；公共契约（`index.ts` 桶导出、类型签名、种子摘要）保持不变。根目录仅保留核心契约文件 `plan.ts / config.ts / types.ts / diagnostics.ts / index.ts`。

**最终目录与归置映射**

| 目录 | 职责 | 迁入文件 |
| --- | --- | --- |
| `geo/` | 平面几何原语与格网几何 | `aabb.ts → geo/aabb.ts`、`rooms.ts → geo/rooms.ts`、`freeRects.ts → geo/freeRects.ts`、`spatial.ts → geo/spatial.ts`（`rect.ts` 此前已在） |
| `doors/` | 门邻接、墙段、外壳板片 | `doors.ts → doors/relations.ts`、`walls.ts → doors/walls.ts`、`enclosure.ts → doors/enclosure.ts` |
| `assignment/` | 资产目录、原型、密度、成组、主题、用途、内容预算 | `assets / catalog / archetype / density / formation / theme / purpose / programs / purposeAssign / budget` |
| `validation/` | 计划校验与可走性审计 | `validate.ts → validation/validate.ts`、`audit.ts → validation/audit.ts` |
| `scene/` | 计划 → 场景节点装配与外壳框架 | `scene.ts → scene/assemble.ts`、`shell.ts → scene/shell.ts` |
| `generation/` | 骨架生成主流程与模板/锚点/采样/自动布置 | `graph / clusters / groups / regions / template / anchors / sampling / autoplace`，其中 `autoplace/{caps,theme}.ts` 随主体迁入 `generation/autoplace/` |
| `ground/` | 地坪、分区、表面分层 | `ground.ts → ground/ground.ts`、`zone.ts → ground/zone.ts`、`layers.ts → ground/layers.ts` |
| `util/` | 数值原语与随机流装配 | `streams.ts → util/streams.ts`（`num.ts` 此前已在） |
| 既有子目录 | 维持原位 | `roof/`、`modular/`、`terrain/`、`random/` |

**实施要点**
- 迁移以路径重写脚本完成：按旧绝对路径解析目标，再按新文件位置重算相对导入后缀；脚本外人工修正了 `autoplace/caps.ts`、`autoplace/theme.ts` 两处子模块的相对层级（迁入 `generation/autoplace/` 后深一层）。
- 外部测试工程只从包根 `@scene-layout/index.js` 引入，无深路径依赖，桶导出名称未改。

**第三轮验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次归置无关。

### C.6 第四轮实施（ground 分层拆分）

把原 `ground.ts`（1246 行）按职责拆为五个文件，依赖方向单向：`types.ts`（无运行时依赖）← `rectUtils.ts`（纯几何）← `seating.ts / audit.ts / ground.ts`（装配落位、验收、解析）。

| 文件 | 职责 | 行数 |
| --- | --- | ---: |
| `ground/types.ts` | 全部地面契约接口/类型与无状态常量（平台/坡道/高度场/装配体/诊断/验收指标等） | 439 |
| `ground/rectUtils.ts` | 矩形并集/包含/面积、区间取标高、占地地形画像，以及相交/包含/距离/坡道/收边/区间扫描/场采样等纯助手 | 264 |
| `ground/seating.ts` | `seatAssemblies`：装配体一次定基面、散件贴地 | 109 |
| `ground/audit.ts` | `auditGround / terrainAudit / padStats`：四条断言 + 四项指标 | 339 |
| `ground/ground.ts` | `orderGroundPads / resolveGround`：计划 → 可采样地面；并经桶再暴露全部契约类型与公开能力 | 210 |

- 类型依赖单向：`rectUtils.ts` 只从 `types.ts` 引类型，不回写 `ground.ts`，避免类型环；`seating/audit/ground` 均从 `types.ts`、`rectUtils.ts` 引入。
- `ground.ts` 末尾 `export type * from "./types.js"` 与对 `seating/audit/rectUtils` 的再暴露保持包根桶导出名与签名不变。
- 拆分过程清理了各文件未使用的类型导入与随段落错带的注释残留。

**第四轮验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次拆分无关。

**ground 后续可选**
- `types.ts` 439 行仍偏厚，可按平台契约 / 装配体契约 / 验收契约再分 `types/` 子文件；当前先保持单文件契约层，避免过早细化。

### C.7 第五轮实施（config 规范化 / 校验分层）

把原 `config.ts` 按职责拆为「类型契约 + 默认值常量 + 规范化 + 校验」四层；根 `config.ts` 只保留输入/归一化契约类型，并经桶再暴露常量、规范化与校验函数，包根公开 API 签名与导出名不变。

| 文件 | 职责 | 行数 |
| --- | --- | ---: |
| `config.ts` | 布局配置契约：`LayoutConfig / ContentProgramSpec` 及其归一化对应类型、区间/尺寸/墙体/屋面/组/层/分区/门洞/战利品等接口；末尾桶再暴露默认值、规范化与校验 | 391 |
| `config/constants.ts` | 六个 `DEFAULT_BRANCH / DOORS / GROUP / MARGIN / WALL / ZONE` 缺省值；只定义取值，不做合法性判断 | 40 |
| `config/normalize.ts` | `normalizeLayoutConfig` + 私有 `normalizeContentProgram`：合并缺省值、过资产/原型/用途管线、推导空间指标与主题 | 125 |
| `config/validate.ts` | `validateLayoutConfig` + 私有 `isPositiveInt / countRangeOk`：区间/数量/屋面/用途/资产/原型合法性校验，任一 error 阻断生成 | 330 |

- 依赖单向：`constants.ts` 仅引契约类型；`normalize.ts` 依赖资产/原型/用途/空间/主题管线与 `constants`；`validate.ts` 依赖资产/原型/用途校验与 `constants`；二者只从 `../config.js` 引类型，运行时不回环（类型环编译期擦除）。
- 所有内部消费方仍只从包根 `./config.js` 取符号，无深路径依赖；`index.ts` 桶导出未改动。
- 拆分时补齐了根 `config.ts` 类型块所需的跨模块类型导入（`AssetSpec / NormalizedAssetSpec / RoomArchetype / NormalizedPurpose / PurposeSpec / SpatialPolicy / GateSide / ContentRegionRuleSpec / CountRange / Vec2Tuple / Vec3Tuple / ThemeCatalog`），并清理了 `normalize/validate` 中未使用的导入。

**第五轮验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**（子集 13 通过）。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次拆分无关。

### C.8 第六轮实施（autoplace 分层拆分）

把原 `autoplace.ts`（1101 行）按职责拆为「共享类型 / 几何谓词 / 候选池选件 / 座位枚举 / 评分排序 / 禁区分区与通路守卫 / 碰撞盒适配」七层；root `autoplace.ts` 只保留公开契约与编排器，并经桶再暴露内部共享类型，包根公开 API 签名与导出名不变。

| 文件 | 职责 | 行数 |
| --- | --- | ---: |
| `generation/autoplace.ts` | `AutoLayoutOptions / AutoLayoutResult` + `planAutoProps` 编排器：骨架槽位遍历、选件重试、座位排序、包络扰动、碰撞盒落位、成组状态维护 | 408 |
| `autoplace/types.ts` | `AutoKeepOut / Box / PlacedBox / Seat / GroupState` 共享契约（纯类型，无运行时依赖） | 45 |
| `autoplace/geometry.ts` | `insideRoom / boxesOverlap / circleHitsBox` 房间内包含、占地重叠、保留圆命中谓词 | 32 |
| `autoplace/pool.ts` | `fitAssetsForRoom / capExcluded / chooseAsset`：房级尺寸预筛、配额排除、资产 + 变体抽取 | 94 |
| `autoplace/seats.ts` | `SeatRequest / buildSeats` + `yawOptionsOfAsset / orientationAlignment / preferredYaws`：按亲和类型枚举候选座位并筛朝向 | 214 |
| `autoplace/score.ts` | `ScoreContext / rankSeats / scoreSeat / alignedBonus / cornerDistance / nearestDistance`：座位评分、互斥/禁区约束、降序排序 | 135 |
| `autoplace/zones.ts` | `doorPortal / buildSpineZones / buildDoorZones / PassageGuard / createPassageGuard`：门洞缓冲、主脊通道、锚点连通性 BFS 守卫 | 233 |
| `autoplace/collider.ts` | `toPlanCollider`：资产碰撞元组 → 计划 Vec3 碰撞盒形状 | 17 |

- 依赖单向：`types` 无运行时依赖；`geometry` 依赖 `types`；`pool` 依赖 `types` 与 `caps`；`seats/score/zones` 依赖 `geometry` + `types`；`collider` 独立；root 汇总各层，不反向被子模块引用。
- 外部消费方（`index.ts`、`generation/graph.ts`）仍只从包根 `./autoplace.js` 取符号，无深路径依赖；桶导出 `AutoKeepOut / AutoLayoutOptions / AutoLayoutResult / planAutoProps` 未改动。
- 拆分时按各文件实际引用补齐/移除类型与值导入（`globalCapOf/useCapOf` 归 `caps.js`，不来自 `assets.js`），未保留未使用导入。

**第六轮验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**（子集 13 通过）。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次拆分无关。

### C.9 第七轮实施（graph 分层拆分）

把原 `graph.ts`（785 行）按职责拆为「网格生长 / 自动排布与锚点 / 编排入口」三层；root `graph.ts` 只保留流程编排、内容/锚点装配与计划兜底，包根公开 API 仅暴露 `generateLayout`，签名不变。

| 文件 | 职责 | 行数 |
| --- | --- | ---: |
| `generation/graph.ts` | `generateLayout / buildLayout / finishPlan / needsRetry / withRetryNote / emptyPlan`：配置规范化与重试、主线/走廊/支线/撤离调度、门墙装配、内容程序/用途/区域/模板/锚点/digest/校验兜底 | 470 |
| `generation/grow.ts` | `RoomSeed / roomSizeFor / growFromAny / growCorridor / allIndexes / shuffle`：任意房间生长、走廊贴墙生长、索引与洗牌纯网格几何 | 134 |
| `generation/autolayout.ts` | `AutoPlacement / densityById / runAutoLayout / propFootprints / gateAnchors`：开口并入通路、锚点先行、楼梯井禁区、物件占地采样、大门锚点外移 | 212 |

- 依赖单向：`grow.ts` 只依赖 `geo/rooms.js` 与配置/计划类型；`autolayout.ts` 依赖 `anchors.js`、`autoplace.js`、`frame.js` 与采样类型；`graph.ts` 汇总两层，不被子模块反向引用。
- 外部消费方（`index.ts`）仍只从包根 `./generation/graph.js` 取 `generateLayout`，无深路径依赖。
- 拆分时按各文件实际引用补齐/修正导入（`NormalizedPurpose` 归 `assignment/purpose.js`，不在 `config.js`），未保留未使用导入。

**第七轮验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**（子集 13 通过）。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次拆分无关。

### C.10 第八轮实施（clusters 分层 + 声明式 P1–P4）

按 `DECLARATIVE-REFACTOR.md` 路线图，在保持公开 API 与种子摘要逐位一致的前提下完成 P1–P4 等价抽取。

| 文件 | 职责 |
| --- | --- |
| `generation/autoplace/constants.ts` | P1：收拢跨 seats/score/zones/autolayout 的几何阈值、半径与抽样预算为命名常量 |
| `generation/autoplace/score.ts` | P2：亲和打分提成 `scorers` 策略映射；通用互斥/禁区过滤留在主干 |
| `generation/autoplace/seats.ts` | P2：亲和专属枚举提成 `primaryGenerators` + 通用散点兜底 `genScatter`；净空区间与中心点序列收口 |
| `generation/clusters/selection.ts` | P4：选边 / 选组 / 选房纯谓词；R1.2 追加 `openingAllowed` 开洞允许判定 |
| `generation/clusters/stairs.ts` | P4：层间楼梯配对与楼梯井几何 |
| `generation/clusters/aggregate.ts` | P4：按 envelope 聚合成楼栋一等实体 |
| `generation/clusters/roles.ts` | R1.1：角色归属纯解析器 `resolveRoomRoles`（entry/exit/main/branch 优先级 + 上层保留） |
| `generation/clusters.ts` | P4/R1 编排入口：保留楼层生长、房间装配、角色上下文传入与每层装配循环 |
| `modular/facadeDetail/types.ts` | 立面类型契约与共享常量（EPS / 缺省净空） |
| `modular/facadeDetail/geometry.ts` | 相交 / 排布间距 / 占地矩形 / 底高 / 镜像纯几何谓词 |
| `modular/facadeDetail/candidates.ts` | 锚类型候选生成器 |
| `modular/facadeDetail/sample.ts` | 加权不放回抽样（含对称镜像） |
| `modular/facadeDetail.ts` | 编排入口：四段出件循环、互斥过滤、预算摘件与结果汇总 |
| `validation/validate/predicates.ts` | 校验纯几何/网格谓词：组占地关系、整数格判定、点在房内、共享墙区间 |
| `validation/validate/structure.ts` | 围合结构不变量 I1–I5/I8：归属/间距/墙角色/开口/组内连通/整数格 |
| `validation/validate.ts` | 校验主入口：房间/入口撤离/越界/重叠/门/连通/无门/物件/锚点/墙段 |
| `assignment/assets/types.ts` | 资产类型契约与共享常量（PROP_CLASS/净空/最小占地/空用法表） |
| `assignment/assets/normalize.ts` | 规范化与校验：AssetSpec → NormalizedAssetSpec、id/kind/classes/stack 核对 |
| `assignment/assets/geometry.ts` | 朝向/变体/占地/面积/碰撞盒/角色权重纯几何派生 |
| `assignment/assets/weight.ts` | 加权抽取、同款衰减 × 主题分级倍率、Fenwick 权重索引 |
| `assignment/assets/pool.ts` | 房间级候选池缓存（槽位建档/排除置零/同款衰减刷新） |
| `assignment/assets.ts` | 桶入口：类型与函数再导出，对外路径不变 |
| `plan/digest.ts` | 结构/内容摘要纯计算：structureDigest / contentDigestOf / canonical 再导出 |
| `plan.ts` | 类型契约桶：保留全部布局接口与 ROOF_STYLES，digest 符号再导出 |
| `scene/assemble-types.ts` | 桥类型契约：LayoutSceneOptions、DEFAULT_ANCHOR_KINDS、落点注册器工厂 createRegistrar |
| `scene/assemble-spaces.ts` | 空间骨架节点映射：地板 / 表面分区 / 墙段 / 门洞 |
| `scene/assemble-items.ts` | 物件与锚点映射：props 带碰撞节点、anchors 语义节点 |
| `scene/assemble-structure.ts` | 建筑结构节点映射：楼组并集 / 大门槽位 / 层间楼梯（含 groupCenterWorld） |
| `scene/assemble.ts` | 编排入口：持有 matrix/locs 落点表，按原顺序调度各实体族映射并汇总 SceneDecl |

- P3：autoplace 本地 `boxesOverlap` 与 `geo/rect.ts` `rectsOverlap` 数学等价，已删除本地实现，重叠判定统一到 `rectsOverlap`；空间净距/通道/守卫参数全部由 `geo/spatial.ts` `deriveSpatialMetrics` 集中推导。
- 随机序列、id 生成、楼梯几何与打分权重均未改动；两套避让口径（template 碰撞盒半宽 vs sampling 固定净距）按暂缓项未强合并。

**第八轮验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**（子集 13 通过）。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次抽取无关。

### C.11 通用框架整合：抽取器复用 / 避让谓词同源 / 公共谓词收敛（第九轮）

- **阶段 1 抽取器复用**：四处内嵌加权循环统一复用 `assignment/assets/weight.ts` `weightedPick`，权重函数注入、候选构成与独占/间隔/配套/去重语义留在调用方：
  - `assignment/programs.ts`：纯 `program.weight`（含 `minSeparation` 间隔、`exclusive` 独占）；
  - `assignment/purposeAssign.ts`：`weight × 角色亲和 × 邻间配套倍率`，`total<=0` 均分兜底；
  - `assignment/archetype.ts`：骨架 `weight × 主题/用途亲和`；
  - `generation/autoplace/theme.ts`：主题 `weight × 角色亲和`。
  - 核实框架 Rng：`float(min,max)=min+next()*(max-min)`，`float(0,total)` 与 `next()*total` 同一次 `next()`、同分布、数学等价，非两套随机分布。
- **阶段 2 避让谓词同源**：新建 `generation/doorGuard.ts`，抽出单一 `blockedByDoor(door, x, z, halfWidth, clearance)` 与 `doorAxisDistance`；template 链仍传碰撞盒最大水平半宽（无盒兜底 `0.3`），sampling 链仍传固定 `0.3`，两条半径策略未对齐，净距数值逐位不变。
- **阶段 3 公共谓词收敛**：sampling 占用盒点-盒判定复用 `geo/rect.ts` `rectContainsPoint`；autoplace 域房内/保留圆/重叠判定已复用 `geometry.ts`+`rect.ts`。统一 pipeline 主干暂缓——autoplace 主干深度耦合房间级状态，template/sampling 抽象度不同，待补三链对齐回归后再抽。
- **暂缓未动**：避让半宽口径与固定占位口径是否归一；配置覆盖优先级（耦合密度/配套倍率/覆盖上限）结构性合并；`PropNoAsset`/`LayoutBuilding` 公开契约预留待外部确认；矩形 WH/角点双口径跨模块归一。

**第九轮验证**
- `npm run build`（tsc）通过，无类型错误。
- `legacy-digest / determinism / phase-isolation` 摘要**逐位一致**（子集 13 通过）。
- 全量回归 **174 通过**；1 个失败仍为基线既有分区用例（`modular.test.ts`“浅进深 4×2”），与本次抽取无关。
