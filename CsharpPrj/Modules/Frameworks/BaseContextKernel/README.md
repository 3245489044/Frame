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
| `Evidence/` | `RuntimeEventEnvelope` / `RuntimeEvidence` / `IEvidenceNormalizer` / `EvidenceNormalizationPipeline` / `GenericEvidenceNormalizer` / `EvidenceJsonProbe` | 事件→规范化证据（ToolResult/File/Verification/Finding/OpenQuestion/Artifact），失败与警告可见 |
| `Scope/` | `ScopeResolution` / `IScopeResolver` / `ScopeResolutionPipeline` | 显式字段 > 注册解析器（Priority）> 低置信度兜底；记录来源/置信度/依据 |
| `Asset/` | `ContextAssetKinds` / `ContextAssetVisibilityPolicy` / `ContextAssetDraft` / `IAssetProjector` / `EvidenceAssetProjector` | 证据→类型化资产；Task/Object 私有与 Module/Project 继承可见性隔离 |
| `Assembly/` | `ContextAssemblyRequest` / `ContextAssemblyResult` / `ContextAssembler` | BasePack + 资产统一装配、字符预算、digest/path 去重与显式 drops |
| `Materialization/` | `RunTerminalContext` / `RunTerminalStageResult` / `RunTerminalReport` / `IRunTerminalStage` / `RunTerminalPipeline` | 运行终态阶段隔离（投影/蒸馏/刷新），失败可见且不阻断后续阶段 |
| `Distill/` | `RunDistillInput`（含 `Evidence`）/ `IBusinessContextExtractor` / `RunDistillPipeline` / `TaskRecipe` / `TaskRecipeBuilder` | 运行后通用蒸馏与业务提取分流，统一校验来源/作用域；配方结构稳定升版；`DataOwnershipCatalog` 数据所有权 |
| `Ownership/` | 数据所有权目录（实际位于 `Distill/DataOwnershipCatalog.cs` 邻接） | 数据集唯一写者、派生可重建、保留策略 |

1. **BCL-only**：零 ProjectReference；不引用 Share/Strategy/Operation/Agent/UI。
2. **零 IO**：不读文件、不写库、不调 LLM；`InMemoryBlobStore` / `InMemoryProjectionStateStore` 仅作语义基准。
3. **状态单源**：终态与迁移只由 `RunLifecycle` 判定；用量只由 `RunUsageAccumulator` 计算——单次字段按桶逐事件加总，只有该桶从未出现单次字段时才用最后累计字段。
4. **投影失败可见**：异常/失败结果必须进入 `ProjectionState` 与 `ProjectionRunReport.Failures`，绝不吞错；一个投影失败不阻断后续投影。
5. **内容寻址**：`ContentDigest` 对原始 payload 计算；包装层/状态/键前缀不得影响 hash。
6. **复用可审计**：`BaseContextPlanner` 输出 `Drops`（reason 非空）与确定性 `Digest`；默认拒绝非 Active/越作用域/过期/不可见条目。
7. **通用与业务分离**：内核不出现业务域词；业务模块通过 `IBusinessContextExtractor` 返回条目，统一由内核校验作用域与来源。

## 宿主接线（Agent）

- `Agent.Tool.Store` 实现 `IBlobStore` / `IProjectionStateStore`（SQLite），并在 `RunFinisher` 中驱动 `ProjectionKernel` 与 `RunDistillPipeline`。
- `RunJournal` / `RunJournalProjection` 的用量与终态映射改为委托 `RunUsageAccumulator` / `RunLifecycle`；事件经 `AgentEvidencePipeline` 转为证据并投影为类型化资产（payload 写入 SQLite Blob，引用记 `blob_reference`）。
- `BaseContextRuntime` 使用 `ScopeResolutionPipeline`（宿主经 `RegisterScopeResolver` 注入业务解析器，默认 `AgentDefaultScopeResolver` 做确定性关键字/路径推断）并记录 scope 来源；请求期用 `ContextAssembler` 统一装配 BaseHistory/BaseTask 与 `ContextAssetRetriever` 资产，写统一复用账。
- `AgentTerminalPipeline` 用 `RunTerminalPipeline` 串联 journal 投影 → checkpoint → 基础上下文蒸馏/配方 → 派生视图刷新；`CpDerivedRebuildDomain` 与 `BaseContextBootstrapDomain`（支持 `forceBootstrap=true` 重蒸馏并重解析兜底作用域）共用同一终态入口。
- `context pack/assets/reuse-stats` 提供只读装配预览、资产查询与复用统计；`TaskRecipeBuilder` 按结构变化升版，历史旧配方兼容。
