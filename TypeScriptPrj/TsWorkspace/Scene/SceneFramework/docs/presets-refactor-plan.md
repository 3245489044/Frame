# presets.ts 通用框架化拆分方案

> 目标文件：`src/procedural/presets.ts`（1107 行，约 41KB）
> 相邻现状：`noise.ts`（噪声原语）、`profile.ts`（材质剖面模型）、`surface.ts`（采样与烘焙）、`layers.ts`（图层混合协议）
> 目标：把内联在各预设闭包里的通用计算逻辑抽出为可复用框架，配方只保留剖面参数与观感常数。

## 〇、落地状态（实施后）

已按本方案完成分层搬迁，旧 `presets.ts` 已删除，对外 API 在 `index.ts` 保持再导出兼容：

```
src/procedural/
├── params.ts           # L0 参数解析（readNum/readInt/readColor/readBool/Params/Rgb）
├── features.ts         # L1 结构算子（cellSpots/ribbing/scratchLines/weavePoint/
│                       #   growthRings/crackBand/plankSeam/blotchMask/anisotropicFbm）
├── sampleBuilder.ts    # L2 通道合成器（composeSample/makeSample，ChannelEdits）
├── surfaceProfile.ts   # L4 档位表与查询（SurfaceProfile/SURFACE_PROFILES/…/surfaceSizeFor）
└── presets/            # L3 配方分组
    ├── types.ts        # SurfaceFn/PresetFactory/Rgb/MaterialProfile 类型再导出
    ├── metals.ts       # brushed_metal / rust / scratch_paint / corrugated / galvanized / gunmetal / painted_steel
    ├── wood.ts         # wood / weathered_wood / wood_boards
    ├── masonry.ts      # concrete / concrete_slab / asphalt / dirt / gravel
    ├── fabrics.ts      # fabric / rubber / cloth_weave / tech_weave
    ├── character.ts    # skin / hair_strand
    └── index.ts        # 注册表聚合 + SURFACE_PRESETS / SURFACE_PRESET_NAMES / 便捷采样器
```

- 21 个预设全部迁入对应分组，键名与原文件一致；档位表 17 条与兜底档原样迁移。
- `profile.ts` 对 `presets.js` 的 `Rgb` 反向依赖改为指向 `params.js`，解除环向引用。
- **待办（第二批）**：L2 `composeSample` 已就位，但配方闭包尚未批量切换调用；后续可按文档第五节顺序，从混凝土/金属类起逐预设把末尾样板替换为 builder。
- **验证限制**：本机 TypeScript 安装被裁剪（`node_modules/typescript/lib` 下无 `.d.ts`，pnpm store 缺 tsx/esbuild），无法跑 `tsc --noEmit` 与运行期冒烟；已做静态核对：导入路径无旧 `presets.js` 残留、无未用导入、注册表键名齐全。请在依赖完整的环境补一次 `npm run build` 与采样对照。

## 一、现状盘点：一个文件里混了五层

通读 `presets.ts` 与相邻模块，当前文件实际叠了五种性质不同的东西：

| 层 | 内容 | 现状位置 | 是否框架通用 |
|---|---|---|---|
| L0 参数解析原语 | `num()` / `color()` 读 `Record<string, unknown>` 并做类型兜底 | L19–30 | ✅ 纯工具，应下沉 |
| L1 几何/图案算子 | `cellSpots()`（3×3 邻格随机斑）；27 个预设里反复手写的波纹、条纹、织纹、裂缝、板缝、钉眼、拉丝、年轮、锈块、网格筋条等 | L1002–1022 + 各闭包内 | ✅ 可复用算子，应抽出 |
| L2 通道合成器 | `sampleProfile` 打底后，每个闭包重复写的"shade 提亮/压暗 → mixN 叠色 → height 加权 → rough/metal/ao 混合"样板 | 各闭包内 | ✅ 可组合 builder |
| L3 材质配方 | 27 份 `MaterialProfile` 剖面 + 专属图案参数 + 专属采样闭包 | L33–995 | ❌ 数据/配方，保留在预设层 |
| L4 烘焙档位 | `SurfaceProfile` / `SURFACE_PROFILES` / `SURFACE_SIZE_SCALE` / `surfaceSizeFor` / `surfaceProfileOf` / 便捷采样器 | L1040–1106 | ⚠️ 框架表驱动，但目前和配方耦合在同一文件 |

**核心问题**：L1 算子被内联进闭包、L2 样板被每个预设复制一遍，新增材质要手抄一整段通道代码；L4 档位表和 L3 配方挤在一个 41KB 文件里。`profile.ts` 已经抽出了 `MaterialProfile` 剖面模型，但 `presets.ts` 没有沿这条线走到底。

## 二、反复出现的可复用计算模式（拆依据）

把 27 个闭包按像素操作归类，去重后只有以下几类通用模式，全部可以独立成函数。

### 2.1 噪声域采样（每个预设都在拉三档尺度）

- `tileFbm(u*k, v*k, oct, seed)` 多档 fbm、`noise2` 单频、`fbm2` 非平铺。
- 各向异性拉长：`tileFbm(u*低, v*高, …)`（拉丝/发丝/织物）。
- 域扭曲：低频 fbm 推坐标（年轮 warp、木纹起伏）。

> `noise.ts` 已有原语，缺的是**带频率/各向异性/seed 绑定的域采样预设**，避免闭包内每次手写 `u*scale, v*scale`。

### 2.2 离散结构算子（目前只有 `cellSpots`，其余都在闭包里手写）

| 算子 | 出现于 | 现状 |
|---|---|---|
| 格点随机斑 `cellSpots` | gravel / concrete_slab / wood_boards | 已抽出 |
| 周期性肋条余弦 | corrugated（`cz = cos(u*pitch*TAU)`） | 内联 |
| 定向细划痕（阈值化 noise/正弦条纹） | scratch_paint / gunmetal | 内联，gunmetal 还在闭包内定义 `line()` |
| 经纬编织点 | fabric / cloth_weave / tech_weave | 内联，三份近似 |
| 年轮正弦环 | wood / weathered_wood | 内联 |
| 裂缝/缝带（abs 距离 + smooth01 阈值） | asphalt / concrete_slab / wood_boards | 内联，公式一致 |
| 板缝/拼板分割 | wood_boards / concrete_slab 边缘缝 | 内联 |
| 网格加强筋 | tech_weave | 内联 |
| 锈块/氧化团（smooth01 阈值 fbm） | rust / galvanized / corrugated | 内联，阈值形状一致 |

### 2.3 通道合成样板（重复度最高）

每个闭包末尾几乎都是同一套：

```
shade = clamp01(基础明暗 ± 噪声)
r/g/b = clamp01(mixN(底色色, 目标色, mask) * shade)
height = clamp01(加权噪声组合)
rough  = clamp01(mixN(底 rough, 目标 rough, mask))
metal  = clamp01(基础金属度 * (1 - 覆盖 mask))
ao     = clamp01(基础 ao - 凹陷 mask)
```

这正是 `layers.ts` 已经做过一半的事（`mixSample` 逐通道混合），但预设闭包没有走 `blendLayers`，而是自己又写了一遍。

### 2.4 参数解析样板

`num(params, key, fallback)` / `color(params, key, fallback)` 每个闭包开头各调一遍，属于纯工具，应移出预设文件。

## 三、目标分层结构（建议目录）

沿 `procedural/` 现有约定，把 `presets.ts` 拆成下面的模块；`noise.ts` 保留原语不动，`profile.ts` 继续做剖面模型。

```
src/procedural/
├── noise.ts                  # 原语（已就位，不改）
├── profile.ts                # MaterialProfile + 剖面通道合成（已就位）
├── surface.ts                # SurfaceSample / bakeMapPixels（已就位）
├── layers.ts                 # 图层混合协议（已就位）
│
├── params.ts                 # 【新】L0 参数解析
│   └── num(), color(), bool(), int()，类型安全兜底
│
├── features.ts               # 【新】L1 几何/图案算子库（纯函数）
│   ├── cellSpots()           # 从 presets.ts 迁出
│   ├── ribbing()             # 周期余弦肋条（corrugated）
│   ├── scratchLines()        # 定向阈值划痕（scratch_paint/gunmetal）
│   ├── weavePoint()          # 经纬交织点（fabric/cloth/tech_weave）
│   ├── growthRings()         # 年轮环（wood/weathered_wood）
│   ├── crackBand()           # 裂缝/缝带距离阈值
│   ├── plankSeam()           # 拼板分割缝
│   ├── ribGrid()             # 网格加强筋
│   ├── blotchMask()          # 锈/氧化团块阈值
│   └── anisotropicFbm()      # 各向异性拉长 fbm
│
├── sampleBuilder.ts          # 【新】L2 通道合成器
│   ├── 以 sampleProfile 打底，按 mask 逐通道叠加颜色/粗糙度/金属度/AO/高度
│   ├── 输出 SurfaceSample，收敛每个闭包末尾那段重复样板
│
├── presets/                  # 【新】L3 材质配方（一材质一文件或分组文件）
│   ├── index.ts              # SURFACE_PRESETS 注册表 + 名称表
│   ├── metals.ts             # brushed_metal / rust / scratch_paint / corrugated /
│   │                         # galvanized / gunmetal / painted_steel
│   ├── wood.ts               # wood / weathered_wood / wood_boards
│   ├── masonry.ts            # concrete / concrete_slab / asphalt / dirt / gravel
│   ├── fabrics.ts            # fabric / cloth_weave / tech_weave / rubber
│   └── character.ts          # skin / hair_strand
│
└── surfaceProfile.ts         # 【新】L4 烘焙档位表与查询
    ├── SurfaceProfile 接口
    ├── SURFACE_PROFILES / DEFAULT_SURFACE_PROFILE / SURFACE_SIZE_SCALE
    └── surfaceProfileOf() / surfaceSizeFor()
```

## 四、各层职责与接口约定

### 4.1 `params.ts`（L0）

把 `num / color` 抽成无依赖工具，补充类型收敛；预设只负责声明"我要哪个参数、什么兜底"。

```ts
export function readNum(p: Params, key: string, fallback: number): number;
export function readColor(p: Params, key: string, fallback: Rgb): Rgb;
export function readInt(p: Params, key: string, fallback: number): number;
export type Params = Readonly<Record<string, unknown>>;
```

### 4.2 `features.ts`（L1）——算子签名原则

每个算子都是 `(u, v, opts) => number`，返回 0..1 mask 或高度贡献；**不碰通道颜色**，只出结构信号：

```ts
// 周期肋条：pitch 为每块贴图内肋数，返回 0..1 余弦起伏
ribbing(u: number, v: number, pitch: number): number;

// 定向划痕：沿 v 高频阈值化；freq 频率、threshold 阈值、soft 过渡宽
scratchLines(u: number, v: number, freq: number, threshold: number, soft: number): number;

// 年轮：warp 扭曲坐标 + rings 频率，返回环带 0..1
growthRings(u: number, v: number, rings: number, warp: number): number;

// 裂缝带：距 fbm 中值线的距离阈值
crackBand(u: number, v: number, scale: number, width: number): number;

// 锈/氧化团块：fbm 阈值化
blotchMask(u: number, v: number, scale: number, lo: number, hi: number, seed?: number): number;
```

**迁移纪律**：迁算子时先逐像素对齐现有输出（用现有预设做回归采样，新旧函数同位置比对差值），不要顺手调系数——算子归一，配方系数仍留在预设文件里。

### 4.3 `sampleBuilder.ts`（L2）——收敛重复样板

现有闭包里"打底 → 叠 mask → 改五个通道"的流程，沉淀成一个 builder，预设只声明每步往哪个通道、叠什么：

```ts
interface ChannelEdits {
  tint?: Rgb;            // 叠到底色的目标色
  colorMask?: number;    // 叠色权重
  roughTarget?: number;  // 粗糙度目标
  roughMask?: number;
  metalFactor?: number;  // 金属度乘子（随 mask 下降）
  aoLift?: number;       // AO 增减
  heightAdd?: number;    // 高度贡献
}
function composeSample(base: SurfaceSample, edits: ChannelEdits): SurfaceSample;
```

> 注意：`layers.ts` 的 `blendLayers` 已经是"多层 SurfaceSample 加权混合"。builder 是单层内的通道微调，两者不冲突；能直接用图层表达的（如 corrugated 的锈层/尘层/扣件层）优先改走 `blendLayers`，把闭包内一大段手写混合替换成图层声明。

### 4.4 `presets/`（L3）——只留剖面 + 算子接线

拆分后每个配方闭包应只剩：

1. 读参数（`readNum/readColor`）
2. 填 `MaterialProfile`
3. 调用 `sampleProfile` 打底
4. 调 `features.*` 拿结构信号
5. 用 builder / 图层合成最终 `SurfaceSample`

材质专属的硬编码色值、seed、幅度常数留在配方文件里，不下沉到算子——算子只提供形状，不提供材质观感。

### 4.5 `surfaceProfile.ts`（L4）——档位表独立

把 `SurfaceProfile`、两张表、两个查询函数整体迁出 `presets.ts`；`presets/` 只导出 `PresetFactory`，档位表通过预设名关联。这样渲染层查档位不必加载整份配方注册表。

## 五、建议的实施顺序（低风险、可逐步回归）

1. **先搬 L0**：抽 `params.ts`，改所有闭包调用点；纯机械替换，行为不变。
2. **再搬 L1 无争议算子**：先迁 `cellSpots`，再逐个迁 ribbing / rings / crack / weave；每迁一个算子，用对应预设跑一组采样对照新旧输出。
3. **抽 L2 builder**：从重复度最高的混凝土/金属类闭包开始，把末尾样板换成 builder；wood/fabric 类第二批。
4. **拆 L3 配方目录**：按 metals/wood/masonry/fabrics/character 分组搬迁，`SURFACE_PRESETS` 注册表聚合。
5. **最后切 L4**：档位表迁 `surfaceProfile.ts`，更新 `index.ts` 的再导出路径，对外 API 保持兼容（类型与导出名不变）。

## 六、边界与纪律（避免框架化跑偏）

- **算子只出结构信号，不写死材质色/金属度/粗糙度**：观感常数属于配方，下沉到算子会导致后续调一个材质牵一片。
- **保持纯函数、无 Canvas/THREE/DOM 依赖**：与 `layers.ts` 现有纪律一致，烘焙与运行期重建共用同一份定义。
- **逐值可复现**：迁移不得顺手改 seed、频率、阈值；回归对照通过后再动系数。
- **不把 `MaterialProfile` 之外的剖面参数塞进算子**：`profile.ts` 已经管光学/尺度幅度，算子层不重复造剖面模型。
- **对外兼容**：`index.ts` 目前导出的 `PresetFactory / Rgb / SurfaceFn / SURFACE_PRESETS / SURFACE_PROFILES / SurfaceProfile` 等名字在拆分后保留再导出，避免调用方改路径。

## 七、可进一步收敛的观察点

- `rust / galvanized / corrugated / painted_steel` 四份里"锈色三段 mixN（R/G/B 各自在两档锈色间插值）"是同一段式，可以在 builder 里加一个 `rustLayer` 片段，而不是在每个闭包写三行。
- `fabric / cloth_weave / tech_weave` 三份织纹的 warp/weft 取值高度相似，抽 `weavePoint` 后可只留织密、slub、筋条三个差异参数。
- `concrete / concrete_slab / asphalt` 的"骨料 + 斑块 + 裂缝"三段式可以组合成一个 `aggregateBase` 配方骨架，裂缝/斑块开关化。

## 八、当前对外导出清单（拆分后需保留再导出）

`src/index.ts` 目前从 `procedural/presets.ts` 导出：

- 类型：`PresetFactory`、`Rgb`、`SurfaceFn`、`SurfaceProfile`
- 值：`DEFAULT_SURFACE_PROFILE`、`SURFACE_PRESET_NAMES`、`SURFACE_PRESETS`、`SURFACE_PROFILES`、`SURFACE_SIZE_SCALE`
- 函数：`surfaceProfileOf`、`surfaceSizeFor`（位于 `presets.ts` 尾部）

拆分完成后，上述名字通过新模块聚合后在 `index.ts` 继续再导出，调用方路径与签名不变。
