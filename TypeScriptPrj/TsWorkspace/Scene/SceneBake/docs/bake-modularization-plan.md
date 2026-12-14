# SceneBake `src/bake` 计算逻辑公式化、模块化整理与分离方案

> 适用范围：`Frame/TypeScriptPrj/TsWorkspace/Scene/SceneBake/src/bake`
> 目标：把混在同一目录里的纯数值公式、曲线剖面、基面几何、表面算子、配方读取、装配产物拆成单向依赖的分层；公式上收为无状态纯函数，消除重复实现与反向引用。
> 原则：每一步保持既有产物字节哈希不变，不混做架构调整与行为修正。

---

## 1. 现状盘点

通读 `src/bake` 全部 44 个源文件后，代码已有初步分层（`math/`、`params/`），但**公式内核、形状生成、参数解析、装配输出四类仍混在同一目录**。按计算性质归为七族：

| 族 | 现有文件 | 计算性质 | 现状问题 |
|---|---|---|---|
| **A. 纯数值内核**（公式无状态） | `math/constants.ts`、`math/vectors.ts`、`math/splines.ts`、`math/polyline.ts`、`coefficient.ts`（兼容壳）、`tolerance.ts`、`warp.ts` 中的 `piecewiseLinear`、`mapFormulas.ts` 中的 `bumpAt/lateral` | 向量代数、样条、弧长、弦高选站、窗函数、分段线性 | 部分公式散落在形状/配方文件里；`coefficient.ts` 只是转发壳 |
| **B. 曲线/剖面公式层** | `curve.ts`、`profileFormula.ts`、`segments.ts`、`shapeKernel.ts`（WASM 壳） | 控制点 → 采样站表；参数归一化，不产几何 | `profileFormula.ts` 同时持有 schema 校验、单调插值算法、自适应选站、sweep/lathe 展开四个职责 |
| **C. 形状生成器**（基面几何） | `geometry.ts`（68 KB，sweep/lathe/ellipsoid/圆角盒柱）、`panel.ts`、`cap.ts`、`boot.ts`、`strand.ts`、`extrude.ts`、`coons.ts`、`patchLayout.ts`、`paramGrid.ts`、`mapFormulas.ts`、`shellHoles.ts` | 参数域映射 → 栅格/环带 → BufferGeometry | `geometry.ts` 单文件混了 6 类原语 + LUT 构建 + 法线修正；`paramGrid` 拓扑与 `mapFormulas` 映射耦合 |
| **D. 表面算子**（后处理链） | `relief.ts`、`warp.ts`、`surface.ts`、`post.ts`、`samplers.ts` | 顶点位移：浮雕/粗形变/成壳/分片/高度场置换 | 已是链状（`applyShapePost`），结构最健康；`warp.ts` 里求值公式与几何应用耦合 |
| **E. 参数读取/校验** | `kindParams.ts`（35 KB）、`params/validate.ts`、`paramAudit.ts` | 从 `Record<string, unknown>` 读参、钳制、报错 | 一个文件按 kind 塞了 20+ 个 reader，与 B 层展开公式交叉调用 |
| **F. 拓扑/UV 工具** | `topology.ts`、`uvAtlas.ts`、`uvMetric.ts`、`uvSeamPhase.ts`、`merge.ts`、`slots.ts`、`frames.ts` | 网格拓扑、UV 排布、槽位、Frenet 标架 | 与 C/D 层平级混放 |
| **G. 装配/预算/产物** | `assemble.ts`、`constraint.ts`、`props.ts`、`resolutionTiers.ts`、`simplifyTiers.ts`、`types.ts` | THREE 场景 → BakedAsset；位姿约束；LOD；哈希 | 含哈希、批次键、材质槽等产物逻辑，与计算公式无关 |

**核心结论**：

- 公式化的切口是 **A+B+C 三层之间的渗漏**——形状文件里写着可复用的纯数学，配方文件里写着插值与选站算法。
- 模块化的切口是 **E 层与 B 层的交叉引用**，以及 **C 层单文件过载**。

---

## 2. 目标分层（目录骨架）

```
src/bake/
├── math/                         # A 纯公式内核（零 three 依赖、零业务语义）
│   ├── constants.ts               #   阈值、换算系数（唯一来源）
│   ├── vectors.ts                 #   向量/叉积/法线/Newell
│   ├── splines.ts                 #   CR / Hermite / 切线限制 / knot 折线
│   ├── polyline.ts                 #   弧长累计、按弧长取点、等距重采样
│   ├── windows.ts                  #   【新】cos² 窗、高斯/compact 核、lateral 衰减
│   ├── interpolation.ts             #   【新】PCHIP 单调三次（从 profileFormula 迁入）
│   └── tolerance.ts               #   弦高选站、点-线距离、按站距补站
│
├── formula/                      # B 曲线/剖面公式（参数域 → 采样表，不碰 BufferGeometry）
│   ├── profile/
│   │   ├── schema.ts              #   【拆】ProfileFormula 类型 + readProfileFormula 校验
│   │   ├── sampler.ts              #   【拆】sampleFormula 均匀/容限两条采样路径
│   │   ├── sweep.ts                #   【拆】expandSweepProfile → spine/radii
│   │   └── lathe.ts                #   【拆】expandLatheProfile → profile
│   ├── curve/
│   │   ├── spec.ts                #   CurveSpec 类型 + readCurveSpec
│   │   ├── kinds/                  #   monotone / catmull / bspline / segments 各一文件
│   │   └── sample.ts              #   sampleCurve 分派
│   └── shapeKernel.ts             #   WASM 加载壳（保留，只依赖 A 层类型）
│
├── shape/                        # C 基面几何（消费 A+B，产出 BufferGeometry）
│   ├── sweep.ts                   #   从 geometry.ts 拆出：脊线扫掠
│   ├── lathe.ts                   #   从 geometry.ts 拆出：旋转剖面
│   ├── ellipsoid.ts               #   从 geometry.ts 拆出：椭球
│   ├── rounded.ts                 #   从 geometry.ts 拆出：圆角盒 / 端部圆角柱
│   ├── sections.ts                #   【新】超椭圆截面 + 谐波调制（SectionOutline/谐波求值）
│   ├── ringSpacing.ts             #   【新】angle/arc/chord 三种 LUT 构建
│   ├── panel.ts                   #   布板
│   ├── cap.ts                     #   颅盖 / 冠饰 / 穹顶剖面
│   ├── boot.ts                    #   靴子（专用造型，可留 shapes/special/）
│   ├── strand.ts                  #   发束
│   ├── extrude.ts                 #   挤出轮廓
│   ├── coons.ts                   #   Coons 面片
│   ├── paramGrid/                 #   拓扑/形状分离的参数域内核
│   │   ├── topology.ts            #   平域栅格、孔、环带（只操作 u/v）
│   │   └── mapTable.ts            #   【拆】mapFormulas 里的 SectionSampler/TableMap 映射
│   └── shellHoles.ts              #   壳上开窗
│
├── post/                         # D 表面算子（固定链，顺序不可插）
│   ├── relief.ts                  #   浮雕位移 + 框架 + 核求值
│   ├── warp.ts                    #   粗形变（piecewiseLinear 公式留在 A 层，此处只做应用）
│   ├── surface.ts                 #   ripple / 成壳 / 分片 / 高度场置换
│   ├── chain.ts                   #   从 post.ts 拆出：applyShapePost / runPostChain
│   └── samplers.ts                #   高度场采样器注册表桥接
│
├── params/                       # E 配方读取（只做 unknown → 类型化 Options，不做算法）
│   ├── validate.ts                #   有限数/钳制/错误码
│   ├── readers/                   #   按 kind 一文件：box/lathe/sweep/panel/cap/…
│   └── audit.ts                   #   参数诊断
│
├── topology/                     # F 网格/UV 工具（与生成器解耦）
│   ├── topology.ts
│   ├── uvAtlas.ts
│   ├── uvMetric.ts
│   ├── uvSeamPhase.ts
│   ├── slots.ts
│   ├── frames.ts
│   └── merge.ts
│
└── assemble/                    # G 产物装配（BakedAsset 形态、哈希、批次、LOD、约束）
    ├── assemble.ts
    ├── slots.ts
    ├── constraint.ts
    ├── props.ts
    ├── resolutionTiers.ts
    ├── simplifyTiers.ts
    └── types.ts
```

---

## 3. 分离判据（每层允许依赖什么、禁止什么）

这是消除硬编码与渗漏的核心规则，建议写进 `bake/README.md`：

| 层 | 允许依赖 | 禁止出现 | 可测试性 |
|---|---|---|---|
| **A `math/`** | 仅 TS 标准库、`constants` | 不 import `three`、不 import 任何 bake 业务类型、不抛业务错误码 | 纯函数单测，输入数字输出数字/数组 |
| **B `formula/`** | A 层、`shapeKernel` 类型 | 不 import `three`、不构造 `BufferGeometry`、不读 `Record<string,unknown>`（schema 校验除外） | 采样表快照对比测试 |
| **C `shape/`** | A、B 层、`three` | 不直接读配方原始参数（必须由 E 层给 Options）；不实现后处理位移 | 几何产物字节哈希回归 |
| **D `post/`** | A、C 层产物、`three` | 不反解配方；不改拓扑（只改属性/壳）；算子之间禁止互相 import | 链顺序测试 + 几何哈希 |
| **E `params/`** | A 层类型、`validate` | 不实现插值/选站/采样算法；不调 C/D 层 | 非法参数报错表测试 |
| **F `topology/`** | A、C 产物 | 不感知 kind 语义 | — |
| **G `assemble/`** | 全部下层、哈希/预算 | 不内嵌几何公式；不直接改顶点 | 产物结构断言 |

**单向依赖方向**：`G → F/D/C → B → A`；E 层被 C/G 调用后回传类型化 Options。**箭头只能向下**。

当前 `kindParams.ts` 反向引用 `geometry.ts` 的 `MAX_SWEEP_SIDES`、`panel.ts` 的类型，属于 E→C 渗漏；拆分时要把常量/类型下沉到 A 或 C 的 `types.ts`。

### 3.1 现存渗漏点清单

1. `kindParams.ts` → `geometry.ts`：引用 `MAX_SWEEP_SIDES`、`LatheOptions`/`SweepOptions`/`SectionOutline` 等类型。常量应下沉 A 层或 C 层类型文件，类型应放到 C 层 `types.ts`。
2. `profileFormula.ts` ↔ `curve.ts`：前者从后者引 `readCurveSpec/sampleCurve`，后者从前者引 `sampleMonotone`，构成循环。插值函数应上收 A 层，spec 读取归 E/B 边界。
3. `panel.ts` → `geometry.ts`：反向引用 `buildArcAngleLut`。拆分后该 LUT 归 C 层 `ringSpacing.ts`，依赖方向摆正。
4. `mapFormulas.ts` → `profileFormula.ts` / `shapeKernel.ts`：单调插值与 spline 采样应经 A 层调用，不直连实现文件。

---

## 4. 需要公式化抽出的现存公式清单

下列是目前**埋在业务文件里、应上收到 A 层纯函数**的计算片段：

### 4.1 窗函数与核（`mapFormulas.ts`）

- `bumpAt(deg, phiCenter, phiHalf)`：角度环绕距离 + cos² 窗。
- `lateral(deg, sigma)`：正面 cos² 衰减。
- 上收至 `math/windows.ts`，签名统一为 `window1D(x, center, half)`，角度环绕归一化由调用方传入。
- 附带：`relief.ts` 的 gaussian / compact `(1-u²)³` 核属同类，应收进同一文件作为 `reliefKernel(shape, u)`。

### 4.2 单调三次插值（PCHIP）（`profileFormula.ts` 第 260–317 行 `sampleMonotone`）

- Fritsch–Carlson 切线斜率、限幅、Hermite 基求值——纯数学，迁入 `math/interpolation.ts`。
- `curve.ts` 复用同一份，消除当前 `profileFormula ↔ curve` 的循环引用。

### 4.3 分段线性求值（`warp.ts` 第 51 行 `piecewiseLinear`）

- 与 A 层 `splines` 同性质，迁入；`warp.ts` 只保留包围盒归一化与顶点应用。

### 4.4 截面超椭圆 + 谐波（`geometry.ts` 第 723–783 行、`mapFormulas.ts` 第 38–59 行）

- 超椭圆指数 `u = sign(cos)·|cos|^(2/p)`、谐波 `cos(k(φ−phase))` 调制——两份重复（geometry 给 sweep，mapFormulas 给参数域映射），抽成 `shape/sections.ts` 的同一套求值函数，两边共用。
- `SectionHarmonic` 类型两份定义（`geometry.ts` / `mapFormulas.ts`），合并到一处。

### 4.5 环向 LUT（`geometry.ts` 第 282–419 行 `buildArcAngleLut` / `buildChordAngleLut`）

- 弧长均分、弦长均分的角度表构建，上收 `shape/ringSpacing.ts`；`panel.ts` 已经在反向引用 `buildArcAngleLut`，拆分后依赖方向摆正。

### 4.6 向量/法线小工具重复点

- `frames.ts` 第 20 行自写 `normalizeOr`；`coons.ts` 第 173 行自写 `gridNormal`；`mapFormulas.ts` 第 230 行内联 `cross/sub`——统一改调 `math/vectors.ts`。
- `DEG` 常量在 `cap.ts` 第 60 行、`panel.ts` 第 97 行各写一份，删除并改引 `math/constants.ts`。

### 4.7 选站/补站算法（`profileFormula.ts` 第 231–257 行 `refineBySpacing`、`tolerance.ts` `selectAdaptive`）

- 按站距补站与弦高选站是两个独立判据，目前前者在 B 层、后者在 A 层；统一上收到 `math/tolerance.ts`，B 层只做参数装配。

### 4.8 椭球解析法线、封闭体积翻面（`geometry.ts` 第 134–225 行 `faceNormalOf` / `ensureOutward`）

- Newell/体积判据属 A 层向量几何；外判翻面策略属 C 层策略，拆开。

---

## 5. 落地顺序（低风险 → 高风险，每步保持字节哈希回归）

分 6 个里程碑。**每个里程碑结束跑一次现有烘焙产物哈希对比**（`glbSha256` / 缓存键不变），不混做架构调整与行为修正。

### M1 纯数学上收（不改任何行为）

- 建 `math/windows.ts`、`math/interpolation.ts`；迁入第 4.1、4.2、4.3 项公式。
- 清理重复 `DEG`、`normalizeOr`、内联 cross/sub。
- **验收**：`math/` 目录 `grep` 不到 `three`；现有单测全绿。

### M2 拆 `profileFormula.ts` 的四职责

- 按 `formula/profile/` 拆 `schema / sampler / sweep / lathe`。
- 切断 `profileFormula ↔ curve.ts` 循环：插值走 A 层，spec 读取走 E/B 边界。
- **验收**：sweep/lathe 展开产物与现状逐字段同构。

### M3 拆 `geometry.ts`（68 KB 过载文件）

- 按 `shape/` 目录拆 sweep / lathe / ellipsoid / rounded / sections / ringSpacing。
- 公共类型下沉到 `shape/types.ts`；`kindParams.ts` 改为从类型文件引，不再从大实现文件引。
- **验收**：`bakeLathe/bakeSweep/bakeEllipsoid` 产物哈希不变。

### M4 拆 `kindParams.ts`（35 KB）

- 按 kind 拆 `readers/`；E 层只做 unknown→Options，算法调用 B 层。
- 把 `MAX_SWEEP_SIDES` 等档位常量移到对应 C 模块或 A 常量层。
- **验收**：非法参数错误码表不变；配方解析结果一致。

### M5 拓扑与映射分离（`paramGrid.ts` + `mapFormulas.ts`）

- `paramGrid/topology.ts` 只操作平域 u/v（栅格线、孔、环带）；`mapTable.ts` 持有 `ParamMap` 构建。
- 镜像规则（`v → 0.5−v`）、极点收拢规则集中在映射层。
- **验收**：参数域网格三角数/孔边界统计不变。

### M6 装配层归位

- `assemble/` 收拢哈希、批次键、材质槽、LOD、约束；`types.ts` 作为产物契约单独保留。
- 清理 `coefficient.ts` 兼容壳：把所有引用改指 `math/splines.ts`，再删除壳文件。

---

## 6. 必须守住的硬约束

以下结论来自现有代码的实测，拆分时不能"顺手优化"掉：

1. **后处理顺序固定**：relief → warp → surface（成壳/分片）。relief 先于 warp，否则浮雕被半径缩放一起缩掉；surface 必须最后，因为要读位移后法线。算子只能在固定链之后追加，不能插队（`post.ts` 已锁定，拆分时保留这条契约）。
2. **特征必须是沿 y 的连续曲线**，`cos²` 窗在 ±half 处值与一阶导同时归零——窗公式上收时保持这个性质，不换成 smoothstep。
3. **单调插值保形不过冲**：半径剖面不允许负半径；spline（C2）只用于需要局部极值的部位，两条路径站位置一致，只换曲率分布。
4. **容限与站距是两个独立规格**：`maxSagitta` 管几何精度，`maxSpacing` 管采样分辨率，不合并判据；冲突时显式报错，不静默降级。
5. **配方只携带 JSON 可往返数据**（字符串预设名 + 参数表），高度函数不内联进配方；采样器由注册表桥接。
6. **WASM 样条数学只存一份**（C# `Plate.Shape`），TypeScript 不重写 C2 样条；`shapeKernel` 只做加载/调用壳。

---

## 7. 验证方式

### 7.1 公式层单测

- 对 A/B 层纯函数补快照单测（给定控制点 → 采样表逐值比对），不依赖 three 渲染。

### 7.2 几何回归

- 拆分前后对同一批配方跑烘焙，对比 `glbSha256`、三角数、顶点数、材质槽数。
- 迁移标准（沿用 `post.ts` 注释口径）：逐行同序、同短路条件，哈希逐位不变。

### 7.3 依赖门禁

- 加一条静态检查（或 CI 脚本），扫描：
  - `math/` 不得 import `three`；
  - `formula/` 不得出现 `BufferGeometry`；
  - `params/` 不得调用 `shape/` 生成器。

---

## 8. 附：现状文件 → 目标层归属对照

| 现状文件 | 目标归属 | 处理动作 |
|---|---|---|
| `math/constants.ts` | A `math/` | 保留，收编散落阈值 |
| `math/vectors.ts` | A `math/` | 保留，收编 `normalizeOr/gridNormal/内联叉积` |
| `math/splines.ts` | A `math/` | 保留 |
| `math/polyline.ts` | A `math/` | 保留 |
| `coefficient.ts` | A `math/` | M6 删除兼容壳，引用改指 `splines.ts` |
| `tolerance.ts` | A `math/` | 迁入 `refineBySpacing`，统一选站/补站判据 |
| `profileFormula.ts` | B `formula/profile/` | 拆 schema/sampler/sweep/lathe；插值迁出 |
| `curve.ts` | B `formula/curve/` | 拆 spec/kinds/sample |
| `segments.ts` | B `formula/curve/kinds/` | 段写法实现 |
| `shapeKernel.ts` | B `formula/` | 保留 WASM 壳，只依赖 A 层类型 |
| `geometry.ts` | C `shape/` | 拆 sweep/lathe/ellipsoid/rounded/sections/ringSpacing |
| `panel.ts` | C `shape/` | 保留，LUT 改引 `ringSpacing.ts` |
| `cap.ts` | C `shape/` | 保留，删本地 `DEG` |
| `boot.ts` | C `shape/special/` | 专用造型保留 |
| `strand.ts` | C `shape/` | 保留 |
| `extrude.ts` | C `shape/` | 保留 |
| `coons.ts` | C `shape/` | 保留，法线改引 `vectors.ts` |
| `patchLayout.ts` | C `shape/` | 保留 |
| `paramGrid.ts` | C `shape/paramGrid/` | 拆 topology / mapTable |
| `mapFormulas.ts` | C `shape/paramGrid/` | 映射部分入 `mapTable.ts`；窗函数迁出 A 层 |
| `shellHoles.ts` | C `shape/` | 保留 |
| `relief.ts` | D `post/` | 核求值迁出 A 层，框架/应用保留 |
| `warp.ts` | D `post/` | `piecewiseLinear` 迁出 A 层，应用保留 |
| `surface.ts` | D `post/` | 保留 |
| `post.ts` | D `post/chain.ts` | 固定链与追加算子拆分 |
| `samplers.ts` | D `post/` | 保留 |
| `kindParams.ts` | E `params/readers/` | 按 kind 拆分；不承载算法 |
| `params/validate.ts` | E `params/` | 保留 |
| `paramAudit.ts` | E `params/audit.ts` | 保留 |
| `topology.ts` | F `topology/` | 保留 |
| `uvAtlas.ts` | F `topology/` | 保留 |
| `uvMetric.ts` | F `topology/` | 保留 |
| `uvSeamPhase.ts` | F `topology/` | 保留 |
| `merge.ts` | F `topology/` | 保留 |
| `slots.ts` | F `topology/`（与 G 装配槽位区分） | 保留 |
| `frames.ts` | F `topology/` | 保留，法线工具改引 A 层 |
| `assemble.ts` | G `assemble/` | 保留 |
| `constraint.ts` | G `assemble/` | 保留 |
| `props.ts` | G `assemble/` | 保留 |
| `resolutionTiers.ts` | G `assemble/` | 保留 |
| `simplifyTiers.ts` | G `assemble/` | 保留 |
| `types.ts` | G `assemble/` | 产物契约类型保留 |

---

## 9. 实施落地对照（M1–M6 完成后）

### 9.1 实际目录归属

| 层 | 目录 | 实际文件 |
|---|---|---|
| A 纯数值 | `math/` | `constants`、`vectors`、`splines`、`polyline`、`windows`、`interpolation`、`piecewise`、`tolerance` |
| B 曲线/剖面 | `formula/` | `curve`、`segments`、`shapeKernel`、`profile/{schema,sampler,sweep,lathe,index}` |
| C 形状生成 | `shape/` | `types`、`orientation`、`ringSpacing`、`resample`、`lathe`、`sweep`、`ellipsoid`、`rounded`、`sections`、`boot`、`cap`、`coons`、`extrude`、`panel`、`patchLayout`、`shellHoles`、`strand`、`paramGrid/{types,maps,field,topology,index,mapFormulas,paramGrid}` |
| D 表面算子 | `post/` | `post`、`relief`、`warp`、`surface`、`samplers` |
| E 参数读取 | `params/` | `validate`、`paramAudit`、`readers/{shared,geometry,section,surface,sweep,lathe,index}` |
| F 拓扑/UV | `topology/` | `topology`、`frames`、`merge`、`uvAtlas`、`uvMetric`、`uvSeamPhase` |
| G 装配 | `assemble/` | `assemble`、`constraint`、`props`、`resolutionTiers`、`simplifyTiers`、`slots`、`types` |
| 接线层 | `bake/adapter.ts` | 工厂登记与后处理链接线，跨层装配，保留在 `bake/` 根 |

### 9.2 已删除的兼容壳

- `coefficient.ts`：样条内核直引 `math/splines.js`，壳删除。
- `kindParams.ts`：reader 直引 `params/readers/index.js`，壳删除。
- `polyline.ts`：折线内核直引 `math/polyline.js`，壳删除。
- 旧 `geometry.ts`、`profileFormula.ts`：M3/M2 已拆入 `shape/`、`formula/profile/` 并删除。

### 9.3 与原规划的差异 / 遗留

1. **`SectionHarmonic` 类型未合并**：`shape/types.ts`（sweep 路径，标量/数组/结曲线）与 `mapFormulas.ts`（参数域映射，`KnotSeries` 结曲线）幅度系数形态不同；超椭圆径向与谐波波数求值已上收 `shape/sections.ts`，类型合并需先统一两条路径的幅度规格，未在本次改动内。
2. **两份 `gridNormal` 未上收**：`coons.ts` 走 Newell 边界环累加，`shellHoles.ts` 走差分叉积，语义不同；强行合并会改法线方向，按"不混做行为修正"保留。
3. **`mapFormulas.ts` 内联 cross/sub**：作用于 `ParamPoint`（三元组数组）纯数值，与 `math/vectors.ts` 的 `THREE.Vector3` 形态不同，未替换。
4. **测试缺口**：`warp.test.ts` 引用源码中本就不存在的 `applyPleats`（既有测试缺口，非本次回归）。
5. **环境性 0-test 套件**：依赖包 `view-camera-kit` 缺失导致 11 个套件导入失败，与本次拆分无关，补齐依赖后恢复。
