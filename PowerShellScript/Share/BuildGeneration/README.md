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
| `BuildGeneration.psd1` / `.psm1` | 唯一导出面（19 个函数） |
| `Tests\Invoke-BuildGenerationSelfTest.ps1` | 自证：内核四态自测 + 导出面完备 + 摘要稳定性（touch 不换代） |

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
