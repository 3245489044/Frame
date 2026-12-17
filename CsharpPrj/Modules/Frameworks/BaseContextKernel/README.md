# BaseContextKernel — 基础上下文数据内核（Modules / L1）

> 面向“运行事实 → 可重建投影 → 基础任务/历史 → 跨会话自动复用”的通用内核。
> 纯模型与纯逻辑：零 LLM、零 IO、零 ProjectReference；物理存储/执行体经端口由宿主（Agent）实现。

## 能力分区

| 目录 | 内容 | 解决的问题 |
|---|---|---|
| `Identity/` | `BaseScopeRef` / `BaseScopeKey` / `BaseScopeVisibility` | 项目/模块/物体/任务族作用域身份、继承链与可见性隔离 |
| `Lifecycle/` | `RunStatus` / `RunLifecycle` / `RunUsage` / `RunUsageEvent` / `RunUsageAccumulator` | 单一生命周期状态机；单次 vs 累计用量语义唯一化 |
| `Storage/` | `ContentDigest` / `BlobRef` / `IBlobStore` / `InMemoryBlobStore` | 原始 payload 内容寻址、去重、引用计数 |
| `Projection/` | `IProjection` / `ProjectionKernel` / `ProjectionContext` / 状态存储端口 | 单投影失败边界、失败落账可见、其余投影继续执行 |
| `BaseContext/` | `BaseTaskDefinition` / `BaseTaskSelector` / `BaseTaskEvolution` / `BaseHistoryEntry` / `BaseHistoryPolicy` / `BaseHistoryMerge` / `BaseContextPlanner` | 基础任务配方选择/演进；基础历史有效性/supersedes/去重；确定性上下文包与 drops |
| `Distill/` | `RunDistillInput` / `IBusinessContextExtractor` / `RunDistillPipeline` | 运行后通用蒸馏与业务提取分流，统一校验来源/作用域；`DataOwnershipCatalog` 数据所有权 |
| `Ownership/` | 数据所有权目录（实际位于 `Distill/DataOwnershipCatalog.cs` 邻接） | 数据集唯一写者、派生可重建、保留策略 |

## 铁律

1. **BCL-only**：零 ProjectReference；不引用 Share/Strategy/Operation/Agent/UI。
2. **零 IO**：不读文件、不写库、不调 LLM；`InMemoryBlobStore` / `InMemoryProjectionStateStore` 仅作语义基准。
3. **状态单源**：终态与迁移只由 `RunLifecycle` 判定；用量只由 `RunUsageAccumulator` 计算——单次字段按桶逐事件加总，只有该桶从未出现单次字段时才用最后累计字段。
4. **投影失败可见**：异常/失败结果必须进入 `ProjectionState` 与 `ProjectionRunReport.Failures`，绝不吞错；一个投影失败不阻断后续投影。
5. **内容寻址**：`ContentDigest` 对原始 payload 计算；包装层/状态/键前缀不得影响 hash。
6. **复用可审计**：`BaseContextPlanner` 输出 `Drops`（reason 非空）与确定性 `Digest`；默认拒绝非 Active/越作用域/过期/不可见条目。
7. **通用与业务分离**：内核不出现业务域词；业务模块通过 `IBusinessContextExtractor` 返回条目，统一由内核校验作用域与来源。

## 宿主接线（Agent）

- `Agent.Tool.Store` 实现 `IBlobStore` / `IProjectionStateStore`（SQLite），并在 `RunFinisher` 中驱动 `ProjectionKernel` 与 `RunDistillPipeline`。
- `RunJournal` / `RunJournalProjection` 的用量与终态映射改为委托 `RunUsageAccumulator` / `RunLifecycle`。
- 请求规划器用 `BaseTaskSelector` + `BaseHistoryPolicy` + `BaseContextPlanner` 按项目/物体自动装载基础上下文。
