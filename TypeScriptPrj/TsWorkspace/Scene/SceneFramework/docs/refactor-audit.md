# SceneFramework 剩余重构优化点分析

> 范围：`SceneFramework/src` 全量（procedural / geometry / assembly / render / interaction / world / math / runtime / loc）
> 基线：`presets.ts` 已按 L0–L4 分层拆完（见 `docs/presets-refactor-plan.md`）。本文沿用同一套视角：**重复样板、职责混杂、内联算子、硬编码常数、口径漂移**五类问题，逐类定位证据、给出下沉方向与优先级。
>
> 评估口径：
> - **P0**：多处复制同一段逻辑，改一处会漏改另一处，且有明确可抽的纯函数基类；
> - **P1**：同一概念在不同文件各写一份小工具，或阈值/常数散落，存在口径漂移风险；
> - **P2**：结构尚可但有收敛空间，属锦上添花，不影响正确性。

## 〇、落地状态（本轮已完成）

| 项 | 状态 | 落点 |
|---|---|---|
| P0-1 错误基类 | ✅ 完成 | 新建 `errors.ts`：`FrameworkError / FrameworkErrorLike / isFrameworkError`；10 份错误类改继承，删除重复字段与构造器 |
| P0-2 边键 | ✅ 完成 | 新建 `geometry/topology.ts`：`edgeKey / edgeKeyNumeric / edgeLow / edgeHigh / EDGE_STRIDE`；`uv/quality/simplify/simplifyExecute` 四处替换 |
| P1-1 数值工具 | ✅ 完成 | `math/num.ts` 增 `GEOM_EPS / PHYS_EPS / uvEdgeFade`；删 `displace.ts` 本地 clamp/edgeFactor；`contour/quality/adaptive/physics` 容差改引用常量；`layers.ts` 衰减复用 `uvEdgeFade` |
| P1-2 向量助手 | ✅ 完成 | `math/vec3.ts` 增 `cross3/crossTuple/dot3/sub3/normalize3/triArea3d/faceNormal3d`；`quality/simplify/simplifyExecute/tangent` 手写面积/法线/叉积/减法替换为助手 |
| P1-3 注册表基类 | ✅ 完成 | 新建 `core/registry.ts`：`NameRegistry`（register/override/get/has/list/entries/delete/clear + 惰性快照）；`SamplerRegistry / InteractionRegistry / propRegistry` 依次迁入，公开签名保持兼容 |
| P1-4 配方 builder 切换 | ✅ 完成 | `sampleBuilder.ts` 扩 `ChannelEdits`（`roughAdd/metal/height/rawColor`）+ `applyTints/rustLayer`；6 个干净样板（wood/weathered_wood/concrete/fabric/skin/hair_strand/rust）切到 `composeSample`；多段叠加闭包（corrugated/galvanized/painted_steel/wood_boards/asphalt/dirt/gravel/concrete_slab 等）保留手写 |
| P1-5 阈值集中 | ✅ 完成 | `QUALITY_GATE` 补 `weldEpsilon/uvSeamEpsilon/quantFallback`；`num.ts` 增 `NORMALIZE_EPS(1e-12)/CROSS_ZERO_EPS(1e-20)`；`simplify/simplifyExecute/tangent/adaptive/uv` 的归一与叉积兜底字面量统一引用常量；`simplify.ts` 的 `1e-9` 取整余量、`renderScene.ts` 视锥兜底保留 |

**未纳入基类（确认属不同语义，保留手写）**：
- `runtime/worldManager.ts`：带引用计数/LRU 生命周期的世界管理器，非纯名称注册表；
- `procedural/recipeCache.ts`：带 `getOrSet` 语义的缓存，非登记表；
- `render/renderScene.ts`：相机视锥带专属兜底分支；
- `simplifyExecute.ts` 的 `triangleNormal`：写 out 参数 scratch 复用，与返回元组的 `faceNormal3d` 语义不同。

**仍待办（P2 观察项）**：
- ✅ P2-1 取整辅助：`num.ts` 增 `roundTo/roundToStep`；`hash.ts` 与 `archetypeRuntime.r4` 改引用；`materialSignature` 的 6 位 `toFixed` 字符串口径保留。
- ✅ P2-2 集合工具：新建 `core/collection.ts` 的 `sortedKeys/uniqueSorted`；`presets/index.ts / materialSignature.ts / archetypeInfer.ts` 三处切换；保留顺序去重（atlas overflow）与 Map 快照（registry.list）不并入。
- ⏸ P2-3 Set 记账：评估后保留为观察项——`Set.has/add` 已是标准库原语，遍历记账带状态机语义（visiting/state 三色），抽 `seenSet` 只省包装、不消除实质重复，不造抽象层。
- **环境备注**：本机 TypeScript 裁剪（缺 `.d.ts`、tsx/esbuild），本轮只做静态核对，需在依赖完整环境补 `tsc --noEmit` 与采样对照。

## 一、证据速览（按文件出现的重复模式）

| 模式 | 出现位置（节选） | 性质 |
|---|---|---|
| `{code, detail}` 错误基类重复定义 13 份 | `atlas.ts / contour.ts / constraint.ts / lod.ts / simplify.ts / sampler.ts / component.ts / feature.ts / pattern.ts / uv.ts / template.ts` | P0 重复样板 |
| `edgeKey(a,b)` 边键函数重复 4 份 | `geometry/uv.ts / quality.ts / simplify.ts / simplifyExecute.ts` | P0 重复样板 |
| 本地 `clamp / EPS / edgeFactor` 重复 | `displace.ts / contour.ts / quality.ts / world.ts / physics/world.ts` | P1 口径漂移 |
| 向量法线/面积/叉积手写展开 | `quality.ts / simplify.ts / simplifyExecute.ts / tangent.ts / slots.ts / renderScene.ts / surface.ts` | P1 未复用 math/vec3 |
| 注册表类形态不一致（Map+缓存快照 / 工厂表 / 函数表） | `sampler.ts / interaction/registry.ts / assembly/propRegistry.ts` | P1 协议未归一 |
| 定点化/取整辅助散落 | `hash.ts / archetypeRuntime.r4 / materialSignature.NUM / simplifyExecute 量化键` | P2 语义可对齐 |
| 配方闭包仍内联通道样板（L2 builder 未切换） | `procedural/presets/*` | P1 承接上一轮遗留 |
| 几何面/边判定阈值各自写死 | `quality.ts / lod.ts / atlas.ts` | P1 常数未集中 |

---

## 二、P0：必须先抽的通用基类

### 2.1 带 `code/detail` 的领域错误基类（13 份重复）

**现状**：每个模块都按同一套写法声明自己的错误类：

```ts
export class XxxError extends Error {
  readonly code: string;
  readonly detail: unknown;
  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
  }
}
```

**证据**：
- `geometry/atlas.ts:54` `AtlasError`
- `geometry/contour.ts:27`（字段同构，类名待核）
- `assembly/constraint.ts:39` `ConstraintError`
- `geometry/lod.ts:40` `LodError`
- `geometry/simplify.ts:74` `SimplifyError`
- `geometry/sampler.ts:24` `SamplerError`
- `assembly/component.ts:81` `ComponentError`
- `assembly/feature.ts:40` `FeatureError`
- `assembly/pattern.ts:21` `PatternError`
- `geometry/uv.ts:22` `UvError`
- `assembly/template.ts:20` `TemplateError`
- 其余 `geometry/contour.ts / world / physics` 同族错误

**问题**：
1. 13 份复制同一构造器；以后要加 `cause`、stack 归一、错误归类 helper，得改 13 处。
2. 上层只能靠 `instanceof Error` + `'code' in e` 推断类型，缺少公共接口，诊断门禁无法按基类统一捕获。

**建议方向**：
- 新建 `src/errors.ts`（或 `core/FrameworkError.ts`）：
  ```ts
  export interface ErrorLike { code: string; detail?: unknown; }
  export class FrameworkError extends Error implements ErrorLike {
    readonly code: string;
    readonly detail?: unknown;
    constructor(code: string, message: string, detail?: unknown) {
      super(message); this.code = code; this.detail = detail; this.name = new.target.name;
    }
  }
  /** 类型守卫：判断是否为本框架领域错误。 */
  export function isFrameworkError(e: unknown): e is FrameworkError { ... }
  ```
- 各模块错误类改为 `export class AtlasError extends FrameworkError {}`，只留类名与 code 前缀，构造器继承。
- 诊断/门禁层用 `isFrameworkError` 统一归类，不再逐类 `instanceof`。

**边界**：`detail` 保持 `unknown` 可 JSON 往返；不要在基类里塞 THREE/DOM 信息。迁移时先抽基类，再逐文件改继承，行为不变。

### 2.2 边键 `edgeKey`（4 份重复）

**现状**：顶点编号升序拼接成边键，格式有字符串与数值两种：

- `geometry/uv.ts:33`：`a < b ? `${a}|${b}` : `${b}|${a}``（string）
- `geometry/quality.ts:108`：同上（string）
- `geometry/simplify.ts:255`：同上（string）
- `geometry/simplifyExecute.ts:234`：数值版本（`a*M+b` 形式）

**问题**：同一概念四份实现，字符串/数值两套格式并存，跨模块比对边时容易错配；改拼接规则要多处同步。

**建议方向**：
- 抽到 `src/geometry/topology.ts`（或并入 `math/num.ts` 旁的 `geometry/keys.ts`）：
  - `edgeKey(a, b): string`（统一字符串，供 Set/Map 键）；
  - `edgeKeyNumeric(a, b): number`（供简化器内联数值哈希，保留数值快路径）；
  - 两份都从同一处取"升序"语义。
- `markSeamEdges / analyzeGeometry / simplify` 改为引用该模块；`simplifyExecute` 数值版保留快路径，但注释标明与字符串版同口径。

---

## 三、P1：应下沉的重复工具与口径归一

### 3.1 本地 `clamp / EPS / 边界衰减` 重复定义

**现状**：`math/num.ts` 已有 `clamp / clamp01 / clampInt / lerp / smoothstep`，但部分文件又各自写了一份：

| 文件 | 重复内容 |
|---|---|
| `geometry/displace.ts:35,37` | 本地 `EPS=1e-9`、`function clamp(value,lo,hi)` |
| `geometry/contour.ts:32` | 本地 `EPS=1e-9` |
| `geometry/quality.ts:42` | 本地 `EPS=1e-9` |
| `physics/world.ts:26` | 本地 `EPS=1e-4` |
| `geometry/displace.ts:42` | 本地 `edgeFactor(u,v,fade)` 单边线性衰减 |

**问题**：
- `clamp` 与 `num.ts` 重复；阈值常数 `1e-9` 散在三个文件，万一要调精度找不到单一出处。
- `edgeFactor`（UV 边界一圈衰减到 0）与 `layers.ts:49` 的 `edgeFade` 衰减是同类几何边界处理，目前各写一遍。

**建议方向**：
- 统一从 `math/num.ts` 导入 `clamp`；删除本地 `clamp`。
- 把几何容差集中到 `math/num.ts`（或新建 `geometry/epsilon.ts`）：`GEOM_EPS = 1e-9`、`PHYS_EPS = 1e-4` 命名常量，各文件引用而非各自字面量。
- `edgeFactor` 下沉为 `geometry/uv.ts` 或 `math/` 的通用 `uvEdgeFade(u,v,fade)`，`displace.ts` 与 `layers.ts` 共用同一衰减公式。

### 3.2 手写向量/法线/面积，未复用 `math/vec3`

**现状**：`math/vec3.ts` 已提供 `vadd/vsub/vcross/vdot/vlength/vnormalize`，但几何与渲染层大量直接展开坐标分量：

- `geometry/quality.ts:63-105`：`triArea3d / faceNormal` 手写叉积与 `Math.hypot` 归一；
- `geometry/simplify.ts:166,176,177,246`：长度/叉积/面积手写；
- `geometry/simplifyExecute.ts:154,177,246,526,563,567,752`：同一批展开重复；
- `geometry/tangent.ts:44,114`、`geometry/slots.ts:91`、`render/renderScene.ts:66,84,107`、`procedural/surface.ts:81`：手写 `Math.hypot` 归一化。

**问题**：
1. 归一化除零判断各自写（`if (length < EPS)`），阈值与兜底向量不一致。
2. 面积/叉积公式重复多份，未来改稳健性（如用双精度、退化处理）要逐处改。

**建议方向**：
- 在 `math/vec3.ts` 补两个面向扁平数组的 helper（避免每个算法先拆成对象再算）：
  - `cross3(ax,ay,az, bx,by,bz): [x,y,z]`
  - `normalize3(x,y,z, fallback?): [x,y,z]`（内含除零兜底与统一 EPS）
  - `triArea3d(a: ArrayLike<number>, ia, ib, ic)` 与 `faceNormal` 收进 `geometry/topology.ts`，供 quality/simplify/tangent 共用。
- 保留 `Math.hypot` 直接调用的快路径，但归一化兜底与 EPS 必须从同一处取。

**注意**：这是机械替换，迁移前后逐用例比对长度/法线方向；不要顺手改几何阈值。

### 3.3 注册表协议未归一（三类形态并存）

**现状**："类型名 → 工厂/条目"的登记表有三种写法：

| 文件 | 形态 | 能力 |
|---|---|---|
| `geometry/sampler.ts:35` `SamplerRegistry` | `Map<type, factory>` + `register/override/get/has/list/resolve/require` | 含重复注册报错、require 抛错 |
| `interaction/registry.ts:9` `InteractionRegistry<P>` | `Map<id, entry>` + 脏标记缓存快照数组 | 身份不变跳过索引，`list()` 惰性重建 |
| `assembly/propRegistry.ts:18` | 裸 `Record<group, PropGroup>` + 一组独立函数 | 无类封装、无重复登记校验、无列表缓存 |

**问题**：
- 新增一类"按名查工厂"的子系统时，要照着其中一份重写 Map/校验/列表逻辑；`propRegistry` 没有重复登记保护，覆盖静默发生。
- 缓存快照（dirty 标记）只在 interaction 一份，其他表每次 `Object.keys` 重建数组。

**建议方向**：
- 抽一个通用 `core/registry.ts`：
  ```ts
  class NameRegistry<T> {
    private map = new Map<string, T>();
    private cached: readonly string[] | null = null;
    register(name, item, { onDuplicate?: "throw" | "override" }): void;
    override(name, item): void;
    get / has / list(): readonly string[];   // dirty 惰性快照
    entries(): readonly [string, T][];
  }
  ```
- `SamplerRegistry` 与 `InteractionRegistry` 改为组合该基类，保留各自对外方法签名；`propRegistry` 从裸 Record 迁入类，补重复登记校验。
- 三项迁移保持公开 API 不变，先迁 sampler（最规范），再迁 interaction，最后 propRegistry。

### 3.4 配方闭包的通道样板（L2 builder 第二批遗留）

**现状**：上一轮已抽出 `procedural/sampleBuilder.ts` 的 `composeSample / ChannelEdits`，但 21 个配方闭包仍各自手写末尾的"叠色 → height → rough → metal → ao"样板（见 `presets/*` 各文件返回对象前的重复结构）。

**问题**：
- 同一套"打底样本 + mask 逐通道编辑"在每个闭包复制；调通道权重口径时要逐文件改。
- `rust / galvanized / corrugated / painted_steel` 的锈色三段 `mixN(R,G,B)` 是同一段式，尚未沉淀成片段。

**建议方向**（承接 `presets-refactor-plan.md` 第五节）：
1. 先从混凝土/金属类闭包切到 `composeSample`，wood/fabric 第二批；
2. 在 builder 加 `rustLayer(edits)` 片段，收敛四份金属锈色三段插值；
3. 每切一个预设，用同 UV 采样对照新旧通道值，确认 0..1 范围内无偏差后再切下一个。

### 3.5 几何门禁阈值散落，未集中到 `QUALITY_GATE`

**现状**：`geometry/quality.ts:49` 已有单点门禁表 `QUALITY_GATE`（退化面积/硬边角度/UV 拉伸比），但其他模块仍各自写阈值：

- `geometry/lod.ts:65`：density 合法区间 `0..1` 写在 `assertTier`；
- `geometry/atlas.ts:78`：宽高正数校验字面量；
- `geometry/simplifyExecute.ts:356,378,770`：位置/UV/法线量化步长各自写死；
- `assembly/component.ts:268`：枚举值范围 `0..2` 内联。

**问题**：跨模块阈值（如"什么算退化边""量化精度"）没有统一出处，质量口径容易漂移。

**建议方向**：
- 把可共享的几何阈值归到 `geometry/quality.ts` 的 `QUALITY_GATE` 或新建 `geometry/limits.ts`：量化步长、密度区间、面数下限等；
- 模块专属阈值（组件枚举、图集校验）留在本模块，只抽跨模块共用项。

---

## 四、P2：可对齐但不紧急的收敛点

### 4.1 定点化/取整辅助散落

**现状**：四处各自实现"取整到固定小数位"：

- `hash.ts:21`：`Math.round(v * 1e4) / 1e4`
- `archetypeRuntime.ts:147`：`r4(v)` 同口径
- `render/materialSignature.ts:42`：`NUM(v, fallback)` 取整到 6 位
- `simplifyExecute.ts`：位置/UV/法线量化键用不同步长

**建议**：在 `math/num.ts` 加 `roundTo(v, digits)` / `roundToStep(v, step)`；前两处 1e-4 口径可统一引用，6 位签名精度与几何量化步长因用途不同，保留各自常数但集中命名。注意 `hash.ts` 注释已说明它与 SceneBake 的字节级序列化不能合并——只抽取整函数，不合并序列化。

### 4.2 名称排序/去重集合的小工具重复

**现状**：`Object.keys(map).sort()`（`presets/index.ts:26`、`sampler.list()`）、`[...new Set(arr)]`（`atlas.ts:150,248`、`archetypeInfer.ts:182,280`）多处出现。

**建议**：量不大，可在 `core/collection.ts` 提供 `sortedKeys(map)`、`uniqueSorted(arr)`；仅在注册表基类落地后顺带收敛，不必单独先做。

### 4.3 校验/诊断的 Set 记账模式

**现状**：`validation.ts`、`lod.ts:93`、`declared.ts:90`、`quality.ts:127` 都用 `Set<string>` 做"已见/已报"去重，写法相近。

**建议**：随注册表基类一起考虑一个轻量 `seenSet` 助手；当前不影响正确性，列观察项即可。

---

## 五、建议实施顺序（低风险、可逐步回归）

1. **P0-1 错误基类**：抽 `FrameworkError`，13 份错误类改继承；纯类型迁移，行为不变，最先做。
2. **P0-2 边键**：抽 `geometry/topology.ts` 的 `edgeKey`，4 处替换。
3. **P1-1 数值工具**：删本地 `clamp`，集中几何 EPS；抽 `uvEdgeFade`。
4. **P1-2 向量助手**：补 `math/vec3` 的扁平数组叉积/归一化，先迁 quality/simplify，再切线/渲染层。
5. **P1-3 注册表基类**：先 sampler，再 interaction，最后 propRegistry。
6. **P1-4 配方 builder 切换**：按上一轮遗留的第二批，逐预设切 `composeSample` + 锈层片段。
7. **P1-5 阈值集中**：跨模块几何阈值归门禁表。
8. **P2 收尾**：取整/集合/记账小工具按需收敛。

## 六、迁移纪律（与 presets 拆分一致）

- **纯函数优先**：抽出的基类/助手不依赖 THREE/DOM/Canvas，可在 Node 单测断言。
- **公开 API 兼容**：基类与注册表迁移保持原有方法签名与导出名，调用方不改路径。
- **逐值可复现**：替换手写向量/边键/阈值时，先跑同用例对照，不顺手调系数；回归通过后再动常数。
- **口径不混**：序列化（hash.ts）与几何量化、材质签名精度用途不同，只抽共用数学函数，不合并口径。
- **环境备注**：本机 TypeScript 安装裁剪（`lib` 缺 `.d.ts`、pnpm store 缺 tsx/esbuild），无法跑 `tsc` 与运行期冒烟；每次迁移后需在依赖完整的环境补一次构建与采样对照。

## 七、待核清单（进入实施前需二次确认）

- [ ] `geometry/contour.ts:27` 错误类完整定义与字段是否与其余 12 份同构；
- [ ] `simplifyExecute.ts:234` 数值边键是否可与字符串边键共用同一升序语义；
- [ ] `propRegistry.ts` 迁入类后，`registerRecipeGroup/registerRecipeGroups` 的返回值契约是否保持不变；
- [ ] `InteractionRegistry` 的对象身份判断（`get(id) === entry`）在基类抽象后是否仍可保留。
