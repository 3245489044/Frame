# SceneLayout（scene-layout）

程序化布局的纯核心：给定 seed 与空间/内容预算，产出**房间图 + 门 + 墙段 + 物件 + 锚点**，并自证可玩（连通、无重叠、门不被墙堵死）。

零 THREE、零 DOM、零全局随机。与 `scene-framework` 是上游/下游关系，不是平行实现：布局决定“空间从哪来”，`SceneFramework` 决定“东西怎么摆、怎么反解成 ScenePlan”。

## 为什么单独成包

`Level` 里现在混着三件事：场景声明、几何工厂、局次状态。随机布局如果直接写进 `Level`，会同时污染渲染、碰撞和玩法，而且无法在不启动渲染的情况下做批量种子验证。本包只做“图与空间”，渲染与碰撞由 SceneFramework 和产品适配层消费。

## 数据流

```
LayoutConfig
   │  normalizeLayoutConfig → validateLayoutConfig（有 error 直接拒绝）
   ▼
generateLayout()
   ├─ seed → layout / loot / spawn / decor 四条独立流
   ├─ 房间生长（多前沿：叶子房间优先，避免大网格退化成一条蛇）
   ├─ 走廊（确定宽/长，贴已有房间长边）
   ├─ 支线房间（可从主线或走廊继续生长）
   ├─ 撤离点 = 离入口最远的非走廊房间
   ├─ 门（生成树保证连通 + 少量回路门）
   ├─ 墙（共线边合并，再按门洞切段）
   ├─ 模板物件 + 散件 + 锚点
   └─ validateLayout() → LayoutPlan（含诊断与两个摘要）
        │
        ▼  layoutToSceneDecl()
     SceneDecl → planScene() → ScenePlan（objects / colliders / anchors）
        │
        ▼  auditWalkability()（可选，纯数据）
     WalkAuditResult（出生→撤离路径、锚点可达、围墙漏口）
```

## 空间规则

- 房间是整数格矩形，世界坐标一律由格 × `cell` 换算；**正交布局**，不支持任意角度旋转。
- 新房间必须与父房间共边生长（零间隙），因此相邻房间天然共享一段墙；允许横向错位，但必须保留 ≥ 1 格重叠，否则开不出门。
- 每个方向先试“对齐”（共享整面墙），再试随机错位，最后穷举该方向所有合法错位。这样不会因为随机连败把主线提前截断。
- 门宽由 `doors.minWidth/maxWidth` 夹在“共享墙长度 − 0.4m”以内；门落在共享区间的随机位置，留 0.25m 边距。
- 墙 = 所有房间四边投影到墙线（按 `axis + coord` 去重）→ 合并共线区间 → 减去门洞。因此墙段与门宽严格互补，不会出现视觉上被墙封死的门。
- 墙的碰撞体就是这些墙段（`layoutToSceneDecl` 里按 `axis` 对调长宽），门节点不带碰撞。
- `roomByRole` 可按角色（`entry/main/branch/exit/corridor`）覆盖房间尺寸；走廊是固定宽/长的长条房间，方向由贴墙的长边决定。
- `mainPath` 在生成侧表示“非走廊房间数量”，不再是一条直线链；生长先试上次房间，再随机挑叶子房间，最后全房间兜底。

## 四条随机流

`createLayoutStreams(seed)` 用 FNV-1a 派生 `layout / loot / spawn / decor` 四条 mulberry32：

| 流 | 决定什么 |
| --- | --- |
| layout | 房间尺寸、方向、错位、门的选择与位置、模板挑选 |
| loot | 搜刮点数量、种类、位置、朝向 |
| spawn | 刷怪点数量、种类、位置、朝向 |
| decor | 模板物件抖动、散件种类与位置 |

改内容预算（loot/spawn/decor）不会移动房间与门——这是 `LayoutPlan.digest`（结构）与 `contentDigest`（内容）分开的原因，也是“同一种子可复现”的可验证形式。

## 重试与确定性

生长可能因“上一间正好被围死”而截断。此时 `generateLayout` 用 `${seed}#retry-N` 的派生流重试，最多 4 次，取满足 `mainPath.min` 的第一次，并追加一条 `layout/retried` 信息诊断。重试只依赖 seed 与配置，同种子仍然逐位可复现。

## API 速览

```ts
import { generateLayout, validateLayout, layoutToSceneDecl, LayoutDiagnosticCode } from "scene-layout";
import { planScene } from "scene-framework";

const plan = generateLayout({
  seed: "raid-001",
  grid: { cell: 2, width: 34, depth: 28, margin: 1 },
  room: { min: [4, 4], max: [8, 8] },
  mainPath: { min: 5, max: 8 },
  branch: { count: { min: 1, max: 3 }, rooms: { min: 1, max: 2 } },
  templates: [
    { id: "storage", size: [5, 5], roles: ["main", "exit"], props: [{ kind: "crate", at: [0.3, 0.3] }] },
  ],
  loot: { perRoom: { min: 1, max: 2 }, kinds: ["crate", "safe"] },
  spawn: { perRoom: { min: 0, max: 1 }, kinds: ["hound"] },
});

if (plan.diagnostics.some((item) => item.severity === "error")) throw new Error("布局不可用");
const scene = planScene(layoutToSceneDecl(plan, { id: "raid.layout" }));
```

- `generateLayout(config)`：唯一生成入口，永不抛异常；失败以诊断表达（配置 error 时返回空计划）。
- `validateLayout(plan)`：可对已有/篡改的计划单独复检（重叠、越界、门宽、门洞位置、连通、锚点在房内）。
- `layoutToSceneDecl(plan, options)`：`floorKind / wallKind / doorKind / anchorKinds` 可换词表，不绑定产品素材名。
- `structureDigest` / `contentDigestOf` / `canonical`：稳定序列化与摘要，供缓存键和回归对比。
- `auditWalkability(boxes, options)`：把 `plan.colliders` 压成 AABB，按玩家半径做 0.5m 栅格 BFS；输入 `start / exit / points / interior`，输出 `pathDistance`、`blockedPoints`、`unreachablePoints`、`escapedInterior` 与 `issues`，纯 Node 可断言。

诊断码统一以 `layout/` 开头，见 `src/diagnostics.ts`。

## 格网模件（`modular/`）

房间生成（`generateLayout`）解决“空间怎么长”，模件解决“已经有一块格网之后，边、板、开间怎么排”。产品侧（Saltline 的建筑、厂房、围墙）原来各写一份取轴、旋转、铺排算术，这里的四个文件把它们收成纯函数：

| 文件 | 职责 | 关键口径 |
| --- | --- | --- |
| `frame.ts` | 局部坐标系：`frameOfRect` / `localToWorld` / `axisExtent` / `footprintAtYaw` / `localAxisDirection` / `fitsLocal` | 换轴判据统一用 `\|cos\| < 0.5`（90° 的 `sin` 是 1 但 `cos` 是 ~6e-17，用 `\|sin\| > 0.5` 判 π 转角会翻车）；`fitsLocal` 按中心 + 半尺寸 + `pad`（默认 0.05）判完整落位 |
| `facade.ts` | 立面开间编排：`planFacadeBays` | 门跨不消耗随机数；窗跨上限 `floor(非门跨 × 0.6)`；默认窗概率 0.3 |
| `panels.ts` | 板片铺排：`rowPanels` / `columnPanels` / `gridPanels` | `align: "center" \| "node"`（面材用跨心、柱用节点线）；`gridPanels` 的 `overhang`（默认 0.2）、`slope`（行心随坡抬升、`pitch = -slope`）、`maxTiles` 超预算压单排、`order: "u" \| "v"` 决定枚举顺序 |
| `partition.ts` | 格内分间：`partitionGrid` | 前排走廊 + BSP；每对邻间恰好一扇门；格坐标编号 `c0 / r{n}`；`rooms` 按切分顺序返回、`id` 按格坐标排序 |

调用方要注意两件事，都是“同 seed 同结果”的前提：

1. **切分顺序就是随机流消费顺序。** `partitionGrid` 的 `rooms` 保持切分顺序（走廊在前），`id` 才是按格坐标排的。切完直接按返回顺序抽内容；先排序再抽，同一种子会换内容。
2. **`flipChance` 是“翻到短边”的概率，判定为 `roll < 1 - flipChance`。** 写成 `roll < flipChance` 语义反了，同一 roll 值会落到另一条轴，整片场景换布局。只有两条轴都在候选池里时才消耗这次随机数，首选轴太窄直接走另一条、不抽签。

```ts
import { frameOfRect, fitsLocal, planFacadeBays, gridPanels, partitionGrid } from "scene-layout";
```

模件只吃尺寸与一条 `rng`，不认模型名、不出 THREE 对象；贴模型、算世界坐标、做碰撞仍归调用方。单测在中央测试仓的 `modular.test.ts`（19 例）：换轴、旋转、落位判定、门/窗上限、行/列/铺满/坡度/片数/枚举顺序、分间覆盖与单门。

## 明确不做的事

- 不做导航网格与 A*：布局只保证“门在、房间连”，不保证 AI 会绕墙。导航属于下一层（R3）。
- 不做任意角度旋转：碰撞全是 AABB，斜放会失真。
- 不做物件互穿检测：模板作者负责物件间距；本包只保证物件在房内、不堵门。
- 不做多层：当前只有单层房间图；走廊已有，但走廊不是独立图层。
- 不做逐格寻路：`auditWalkability` 只回答“能不能到”，不产出路径点串；AI 导航仍属 R3。
- 不改产品场景：接入 Saltline 是下一步（`Level` 接受外部 `ScenePlan` + `RaidSession`），本包不反向依赖任何产品。

## 构建与测试

```
# 依赖接线（幂等）+ 增量构建 + 产物校验
Frame\PowerShellScript\Scene\Build-SceneToolchain.ps1

# 单独构建
tsc -b Frame\TypeScriptPrj\TsWorkspace\Scene\SceneLayout
```

测试在中央测试仓：`Environment\CentralTest\Frame\TypeScriptTest\SceneLayout.Tests`（21 个文件 127 例），覆盖种子可玩性、门/墙互补、双摘要隔离、配置拒绝、计划篡改复检、模板落位、大网格（60×40、40 种子）、栅格可走性（整墙/开洞/漏口/半径）与 SceneDecl 桥；`modular.test.ts` 另有 19 例覆盖格网模件。跑法：

```
cd Environment\CentralTest\Frame\TypeScriptTest\SceneLayout.Tests
node_modules\.bin\vitest run --config vitest.config.ts
```

依赖不登记 pnpm workspace，沿用 SceneBake 的 Junction 口径（见 `Scene\README.md`）。
