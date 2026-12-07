# SceneBridge（scene-bake/bridge）

程序化场景的**装配桥**：把上游布局计划（房间图 / 墙 / 门 / 物件 / 锚点）翻译成
SceneBake 可直接烘焙的 `scene-recipe/v1` 配方，并完成语义词表 → 内置原语 kind / 材质 / 尺寸的映射。

## 分层定位

```
L1 语义 / L2 拓扑 / L4 排布        SceneLayout   房间图、门墙、分区物件、锚点、连通与可走性审计
        │  LayoutPlan（纯数据快照）
        ▼
L3/L5 装配桥（本模块 SceneBridge）  映射 kind/材质/尺寸 → 生成 SceneBake 配方 → 结构校验
        │  scene-recipe/v1 JSON
        ▼
L3/L5 几何烘焙                     SceneBake    配方 → ScenePlan → 单文件自包含 GLB + 预览 + 门禁
```

- **SceneLayout** 决定「有哪些房间、门开在哪、内容落在哪块空间」，零 THREE、零全局随机。
- **SceneBake** 决定「东西怎么反解成 ScenePlan、怎么烘成 GLB」。
- **SceneBridge** 是两者之间的纯映射层：不生成随机、不产几何、不碰 THREE，只做字段搬运、词表映射与结构校验。

## 数据流

```
LayoutPlan ──snapshotFromLayout()──▶ BridgeLayoutSnapshot
        │
        ├── buildBridgeRecipe(snapshot, mapping, { id }) ──▶ BridgeRecipe(scene-recipe/v1)
        │                                                          │
        └── validateBridgeRecipe(snapshot, mapping, recipe) ◀──────┘
                 └─ hasError() 为真则拒绝送烘
```

## 文件

| 文件 | 职责 |
|---|---|
| `types.ts` | 桥接输入/输出契约：快照、房间/墙/门/物件/锚点、映射表、诊断 |
| `mapping.ts` | 默认仓库/码头题材映射表：语义 kind → 原语 kind / 材质 / 缺省尺寸 |
| `generate.ts` | 快照 + 映射表 → 配方对象；房间出地板、墙出带碰撞墙板、门出无碰撞占位、物件按规则落原语、锚点只登记 |
| `fromLayout.ts` | 上游 `LayoutPlan` → 快照的投影适配器（结构化鸭子类型，不反向依赖 layout 包） |
| `validate.ts` | 结构校验：材质声明、退化墙/物件、节点计数对账；`hasError` 判定是否阻断 |

## 映射规则（可注入）

`BridgeMapping` 把上游语义 kind 映射到 SceneBake 内置原语：

| 上游语义 | 内置 kind | 材质 | 说明 |
|---|---|---|---|
| `crate` / `crates` | `crate` | wood | 木箱/补给箱 |
| `safe` | `crate` | brushed_metal | 金属保险箱 |
| `barrel` | `pillar` | dark metal | 油桶（圆柱） |
| `cover.mass` | `crate` | dark metal | 大体量掩体（集装箱/废车） |
| `cover.low` | `wall` | concrete | 低矮胸墙 |
| `prop.tall` | `pillar` | brushed_metal | 立柱/货架 |
| `prop.decor` | `crate` | wood | 装饰散件 |
| 未命中 | `fallback` | — | 记 `bridge/kind-unmapped` 警告，按兜底规则出件 |

产品新增模型 = 在 `kindRules` 加一条规则，不改生成器。

## 校验诊断码

| code | 严重度 | 判什么 |
|---|---|---|
| `bridge/kind-unmapped` | warning | 语义 kind 未命中规则，已走 fallback |
| `bridge/material-undeclared` | error | 配方引用了映射表未声明的材质 |
| `bridge/no-rooms` | error | 布局没有任何房间（预览会全空） |
| `bridge/wall-degenerate` | error | 墙段长度/厚度/高度非正 |
| `bridge/prop-size-invalid` | error | 物件碰撞盒尺寸非正 |
| `bridge/count-mismatch` | error | 生成节点数与快照房间/墙/门/物件数对不上 |

几何预算、互穿、覆盖率等门禁仍由 SceneBake `check` 负责，桥接层不重复判定。

## 确定性

- 坐标与数量全部来自快照，桥接层不引入随机；`seed` 透传并归一成整数。
- 同一快照 + 同一映射表，逐位复现（测试 `determinism` 用例锁定）。

## 与现有烘链衔接

生成的 `BridgeRecipe` 序列化为 JSON 后，走既有动作面闭环：

```powershell
.\Frame\Invoke\Invoke-Frame.ps1 -Action scene-item -Recipe <recipe.json> -OutDir <out> `
  -Batch <批次> -Phase edit -Ticket <票据> -Purpose <目的> `
  -ExpectedOutcome 'verdict=pass' -Discriminates <区分力>
```

## 明确不做

- 不做房间生长/连通判定：那是 SceneLayout 的职责。
- 不做几何建模、不注册新 PropBuilder：新造型属于 SceneBake 内容层。
- 不做物件互穿检测：模板/排布层与 SceneBake 门禁负责。
- 不反向依赖 `scene-layout`：投影适配器用结构化类型，上游改名只改 `fromLayout.ts` 一处。
