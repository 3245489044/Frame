# 场景素材管线（Scene）—— Agent 操作手册

本目录是「程序化场景素材构建 + 迭代」的动作面。它把 `Frame\TypeScriptPrj\TsWorkspace\Scene\SceneBake` 的 9 个动作暴露成 PowerShell 命名参数，**唯一入口**是 `Frame\Invoke\Invoke-Frame.ps1`。

## 1. 三条硬事实（先读这一节）

1. **一个模型 = 一个文件。** 产物是单文件 `.glb`：几何、材质、贴图、碰撞盒、锚点、溯源信息全在文件内，没有外部 uri。校验项 `check/external-uri` 会直接判 fail。
2. **同一个配方 ⇒ 同一串字节。** GLB 与预览 PNG 都是确定性写出：无时间戳、无随机排序、键序稳定。改配方才变字节；只改路径不变。
3. **判据在文件里，不在内存里。** `preview` 与 `check` 都是把 `.glb` 读回再算，所以「构建期以为对」不算对。

## 2. 最短路径

```powershell
# 0) 改过 TS 源码 / 首次使用：装配工具链（Junction 接线 + tsc -b + 产物校验）
.\Invoke\Invoke-Frame.ps1 -Action scene-build -Force

# 1) 能力发现：有哪些 kind、参数、材质预设、预算默认值
.\Invoke\Invoke-Frame.ps1 -Action scene-kinds

# 2) 单件闭环：plan → bake → preview → check，聚合写唯一一份 report.json
.\Invoke\Invoke-Frame.ps1 -Action scene-item -Recipe .\recipes\crate.json -OutDir .\out\crate

# 3) 批量：清单驱动，逐件子进程隔离 + 未变的件不重跑
.\Invoke\Invoke-Frame.ps1 -Action scene-batch -Manifest .\recipes\batch.json -OutDir .\out -Jobs 8

# 4) 目录：把产物汇总成 Agent 可浏览的索引
.\Invoke\Invoke-Frame.ps1 -Action scene-catalog -Root .\out\work -OutDir .\out
```

> 调用治理（CallGovernor）是仓库既有门禁：每次调用都要带 `-Batch -Phase -Ticket -Purpose -ExpectedOutcome -Discriminates`，缺一即 exit 3。这不是本管线的要求，是 `Invoke-Frame.ps1` 的要求。

## 3. 动作表

| 动作 | 输入 | 产出 | 退出码语义 |
|---|---|---|---|
| `scene-build` | — | `build/cli.js` 可执行 + 三个包产物齐 | 0 就绪 / 非 0 装配失败 |
| `scene-plan` | `-Recipe -OutDir` | 计划切片（并入 `report.json`） | 0 / 1（声明或落点有错） |
| `scene-bake` | `-Recipe -OutDir [-Plan -ModelPath]` | `<name>.glb` + build 段（并入 `report.json`） | 0 / 1 |
| `scene-preview` | `-GlbPath -OutDir` | `preview.png` + `thumb.png` + preview 段（并入 `report.json`） | 0 / 1 |
| `scene-check` | `-Plan -GlbPath -OutDir [-Recipe -Baseline]` | check 段（并入 `report.json`，verdict = pass/warn/fail） | 0 通过 / 1 fail |
| `scene-item` | `-Recipe -OutDir [-WorkDir -ModelPath -Baseline]` | 整套 + 唯一一份 `report.json` | 0 / 1 |
| `scene-batch` | `-Manifest -OutDir [-Jobs]` | `models/*.glb` + `batchReport.json` | 0 / 1（任一件失败即 1） |
| `scene-catalog` | `-Root [-Catalog -OutDir]` | `catalog.json` | 0 / 1 |
| `scene-kinds` | `[-OutDir]` | 能力清单（stdout；给了 OutDir 另落 `kinds.json`） | 0 / 1 |

退出码 2 = 用法/装配/异常（例如没有 `--in`、工具链没装配起来、node 崩溃）。**2 不是「模型不合格」**，不要据此改配方。

## 4. 配方（SceneRecipe）

最小可用配方：

```json
{
  "schema": "scene-recipe/v1",
  "id": "crate_a",                       // 直接作为文件名，必须 ^[A-Za-z0-9_-]{1,64}$
  "scope": "prop",                        // prop = 单件道具；scene = 场景整包
  "profile": "props",                     // props | hero | collision
  "seed": 20261207,                       // 过程化随机的唯一来源
  "decl": { "id": "crate_a", "version": 1, "locs": {}, "nodes": [
      { "id": "crate", "loc": "row", "kind": "crate",
        "params": { "size": [0.6, 0.6, 0.6], "material": "m_wood" },
        "collider": { "size": [0.6, 0.6, 0.6] } }
  ], "anchors": [ { "id": "grip", "loc": "row", "kind": "attach" } ] },
  "locRules": {
      "row": { "type": "line", "from": [-1.2, 0.3, 0], "to": [1.2, 0.3, 0], "count": 5,
               "paramsByIndex": { "2": { "size": [0.6, 1.2, 0.6] } } }
  },
  "materials": [ { "id": "m_wood", "surface": { "preset": "wood", "size": 256 } } ],
  "budget": { "maxTriangles": 20000, "maxTextureSize": 256 }
}
```

要点：

- `decl.locs` 可以留空——过程化落点由 `locRules` 提供，不必先登记。但**不给规则又不登记落点** ⇒ `loc/unresolved`。
- `locRules` 四型：`line`（沿线段）/ `series`（按 step 递增）/ `scatter`（矩形内散布，随机只来自 seed）/ `custom`（引用代码侧注册的 ruleId，JSON 不携带实现）。
- `params` 与 `paramsByIndex` 在落点维度合并后覆盖节点参数——这是「同一批里让第 3 个长得不一样」的唯一手段。
- 内置 kind 五种：`crate` / `wall` / `floor` / `pillar` / `pipe`；表面预设四种：`concrete` / `brushed_metal` / `wood` / `fabric`。要加新 kind，见 §7。
- `kind: "unlit"` 材质在 v1 会**显式抛错**（`recipe/material-unsupported`），不静默降级。

## 5. 门禁（scene-check 的判据）

| code | 严重度 | 判什么 |
|---|---|---|
| `check/external-uri` | error | 产品是否自包含（任一 buffer/image 带 uri 即失败） |
| `check/node-count-mismatch` | error | GLB 对象节点数 = 计划对象数（防「丢了几个件没人发现」） |
| `check/budget-triangles` | error | **绘制**三角数（Σ 每对象 × 网格）超预算 |
| `check/budget-meshes` / `-file-size` / `-texture-size` | error | 网格数 / 文件体积 / 贴图边长超预算 |
| `check/collider-degenerate` | error | 碰撞盒退化（尺寸 ≤ 0） |
| `check/collider-overlap` | warning（>5% 体积） | 碰撞盒互穿 |
| `check/anchor-blocked` | warning | **相邻同 id** 锚点之间被碰撞体遮挡（端点所属碰撞盒不参与判定） |
| `check/preview-empty` / `-preview-coverage` | error | 视图全空 / 覆盖率越过 `minCoverage`…`maxCoverage` |
| `check/preview-silhouette-drift` / `-coverage-drift` / `-layout-drift` | warning→error | 与基线的轮廓 IoU / 覆盖率差 / aHash 距离 |
| `check/golden-view-mismatch` / `-size-mismatch` | error | 基线视图数或尺寸变了（须显式换基线） |

判据载体 = `report.json` 的 `check.issues[]`。**看 code 分流，不看措辞。**

## 6. 缓存与批量

- `scene-batch` 的缓存键 = `sha256(配方文件字节) + 管线版本`。命中条件：`work/<name>/report.json` 的 `digest` 相同且 `ok != false` 且模型还在。命中即标 `unchanged`，不重跑、不重渲染。
- 每一件跑在**独立子进程**里（`node cli.js bake-item`），一件崩了只影响这一件，其余照跑。
- 并行度 = `-Jobs`，缺省 `min(4, CPU, 16)`。
- 想强制重跑某件：删 `work/<name>/report.json`（或改配方字节）。

## 7. 扩展点（改哪里，别改哪里）

| 想做的事 | 改这里 | 不要改 |
|---|---|---|
| 新增 prop kind | `SceneBake/src/bake/props.ts` 的 `add(...)` | 不要在配方里塞几何描述 |
| 新增表面预设 | `SceneBake/src/recipe/materials.ts` 的 `SURFACE_PRESETS` | 不要在 GLB 写入器里特判材质 |
| 新增 loc 规则语义 | `SceneBake/src/recipe/locRules.ts` + `scene-framework` 的 provider | 不要在 JSON 里放表达式/eval |
| 新增动作 | `SceneBake/src/actions/*.ts` + `cli.ts` 的 `ACTIONS`/`dispatch` + 本目录 `Invoke-Scene.ps1` 的 `switch` + `entries.psd1` 一行 | 不要在 `Invoke-Frame.ps1` 里写业务 |
| 调预算默认值 | `SceneBake/src/recipe/budget.ts` 的 `DEFAULT_BUDGET` | 不要在 check 里再内置一份 |

改完 TS 必须 `scene-build -Force`（或任意动作加 `-Rebuild`），否则跑的是旧 `cli.js`。

## 8. 失败怎么读

- `status=failure` + `errors[].code`：按 code 查 §5 或 `SceneBake/src/**` 里的定义。
- 常见：`recipe/name-invalid`（id 不合法）、`loc/unresolved`（落点无规则）、`props/param-invalid`（参数越界或类型错）、`bake/instance-mismatch`（PropBuilder 没做到一对象一实例）、`pipeline/plan-stale`（plan 与配方不是同一版）、`png/chunk-overflow`（预览解码失败，通常是文件被截断）。
- 退出码 2 且 stdout 是 JSON：那是 CLI 用法错误（`cli/usage`），不是模型问题。
