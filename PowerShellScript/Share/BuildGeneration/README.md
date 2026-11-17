# BuildGeneration —— 构建世代判据通用框架

> 层级：Frame（通用框架） | 状态：B2a 已落盘（零语义搬迁） | 守卫：`Check-ProvenanceSingle` · `Check-FrameDomainLeak`

## 1. 这个框架回答什么

一个谓词，三种角色绑定：

```
digest(记录侧) == digest(当前侧)
  SourceToProduct    源集摘要        ↔ 构建产物自述（provenance.json）
  ProductToConsumed  上游产物摘要/代  ↔ 消费方记录（*.consumed.json）
  ProductToFace      构建产物摘要    ↔ 运行期装载自述（loaded-face.json）
```

四态（⊥ 不压平为 Fresh）：`Fresh` / `Stale` / `Unrecorded` / `Degenerate`。

## 2. 边界（硬）

| 层 | 落点 | 允许内容 | 禁止内容 |
|---|---|---|---|
| L1 内核 | `Frame\PowerShellScript\Share\BuildGeneration\` | 摘要 / 记录读写 / 四态判定 / 声明解析 | 任何产品名、仓名、领域路径字面量 |
| L2 声明 | `Projects\BuildFramework\Graph\props\ProvenanceSets.props` 等 | 域 / 产物根 / 记录位 / 消费边来源 / ⊥ 策略 | 判定逻辑 |
| L3 适配 | 烘焙清单、`Provenance.targets`、启动门、验证门、宿主装载自述 | 取值 → 落盘 → 接线 | 摘要算法（第二份口径） |

## 3. 文件

| 文件 | 职责 |
|---|---|
| `BuildGeneration.psd1` / `.psm1` | 判据导出面（摘要 / 世代身份 / 记录 / 四态裁决） |
| `Generation\{Identity,Records,Judge}.psm1` | 摘要与身份 / 记录 schema / 三角色四态裁决 |
| `Graph\{GraphModel,ScopeAlgebra}.psm1` | 图声明解析 / ChangeScope 代数（CompileSet·VerifySet·Gap） |
| `Plan\PlanModel.psm1` | 状态词表 + 迁移表 / 结局表（`Resolve-BuildPlanOutcome`）/ 账本路径 / 基线提交 / 判据不可得结构体 |
| `Plan\PlanExecutor.psm1` | 作用域裁决编排 / 阶段图（纯函数，阶段名受控词表）/ 不动点 K_MAX |
| `Plan\PlanLedger.psm1` | 预算账 gates.json 与两阶段账（intent/receipt）唯一写入口 |
| `Exec\MsBuildRunner.psm1` | 阶段工程生成 / 恢复面指纹 / 单阶段 msbuild 调用（阶段数=调用数） |
| `Exec\NativeExit.psm1` | 原生调用退出码归一单源（`$LASTEXITCODE` 空值语义只在此声明） |
| `Exec\SingleFlight.psm1` | 占用分类与「忙」出口码单源 / 两阶段账编排 |
| `Transaction\Staging.psm1` | 暂存代 → live 面的原子切换 |
| `Tests\Invoke-BuildGenerationSelfTest.ps1` | 自证：内核四态自测 + 导出面完备 + 摘要稳定性（touch 不换代） |

> 编排件（业务侧）：`Projects\BuildFramework\Plan\PlanRun.psm1`（唯一 validate/freeze/run/close/status 编排）；
> `Invoke-BuildPlan.ps1` 只剩参数 + 分派（≤120 行，判据 = `Check-BuildFrameworkModules` C7 的 `PlanEntryMaxLines`）。

## 4. 不变量

- **INV-1 载体唯一**：内容哈希只在本框架实现（`Check-ProvenanceSingle` S1）。
- **INV-2 零领域词**：`Check-FrameDomainLeak` 判红；领域事实只在声明面。
- **INV-3 无时间戳**：摘要不读 mtime / 机器名 / 绝对路径（自测负对照：只改 mtime 不换代）。
- **INV-4 ⊥ 可见**：`Unrecorded`/`Degenerate` 只降级为"不可判定"，禁静默 pass。

## 5. 后续批次（本框架内继续提取，不改调用面）

> 详细施工单：`Docs\analysis\2026\11\17\2026-11-17-构建通用框架提取\02-后续批次施工单.md`

| 批次 | 内容 |
|---|---|
| B2b | 拆 `Generation\{Identity,Records,Judge}`（调用面不变） |
| B3 | `Graph\ScopeAlgebra`：ChangeScope 代数 + 闭包不动点（吸收 `Test-BuildGate` 窄集与 `Invoke-BuildPlan` 收敛） |
| B4/B5 | `Plan`/`Exec` 与通用门 `Check-GenerationFace`（Domain=Build） |
| B6/B7 | 事务（staging→commit）+ 单一入口 `Invoke-Frame -Action build` |
