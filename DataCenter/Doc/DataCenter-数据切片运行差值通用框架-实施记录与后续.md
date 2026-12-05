# 数据切片运行差值通用框架 —— 实施记录与后续收口

> 日期：2026-12-05
> 对应设计：`Frame\DataCenter\Doc\DataCenter-数据切片运行差值通用框架-框架优先设计与实施.md`
> 本轮范围：F0–F6 全量落地（内核 / 审计 / 适配 / Agent 接线 / 数据差推动）
> 状态：代码与单测已落地；权威构建/生效断言与真实 run 验收待收口（见 §5）

---

## §1 本轮交付总览

| 阶段 | 交付 | 状态 |
|---|---|---|
| F0 | 适配层去域词；`SliceRefNames` 迁入 Agent；`SliceHost` 只留 `Mark(scope,name)` | 完成 |
| F1 | schema v2 坐标列 + 索引 + `slice_rowkey`；结构化 cause；`GetChangesBySpan` | 完成 |
| F2 | 内核 `SliceDelta / SliceSnapshot / SliceGranularity`；`AppendOnlyViolations / WriterCounts` | 完成 |
| F3 | 新工程 `Share.DataSlice.Audit`（策略/合同/三态裁决/声明装载） | 完成 |
| F4 | 行形状委托、删除键恢复、未知表诊断、Bulk 粒度 | 完成 |
| F5 | `Agent.RunAudit` + run/round 边界接线 + `rundelta/runfacts/runverdict` 出口 | 完成 |
| F6 | 数据差 → 推进信号（开关默认关；接入既有 `LoopGovernor` 判据） | 完成 |

---

## §2 代码落点（按层）

### 2.1 内核 `Frame\CsharpPrj\Share\Frameworks\DataSlice\`

| 文件 | 变更 |
|---|---|
| `SliceModel.cs` | 新增 `SliceCoordinates`；`ChangeRecord` / `CommitDraft` 增坐标；新增 `SliceGranularity / SliceDeltaEntry / SliceDeltaStats / SliceDelta / SliceSnapshot` |
| `SlicePorts.cs` | `ISliceStore.AppendChange` 增可选坐标参数 |
| `SliceAppender.cs` | 提交坐标透传 |
| `InMemorySliceStore.cs` | 坐标落账 |
| `SliceQuery.cs` | 新增 `Delta`（首尾哈希 + NetNoop 不丢 + 写放大/写者计数 + Bulk/缺口粒度）与 `Snapshot`（含 `Decidable/Reason`） |
| `SliceIntegrity.cs` | 新增 `AppendOnlyViolations`、`WriterCounts` |

### 2.2 审计框架（新增）`Frame\CsharpPrj\Share\Frameworks\DataSlice.Audit\`

| 文件 | 职责 |
|---|---|
| `Share.DataSlice.Audit.csproj` | 仅 `ProjectReference $(Proj_Share_DataSlice)`；零存储、零领域词 |
| `SlicePolicy.cs` | `SliceTableRole`（Truth/Event/Projection/Cache）+ `SlicePolicy` |
| `SliceContract.cs` | 要求（可枚举）/禁止项/空段豁免/coverage/integrity |
| `SliceVerdict.cs` | `Pass|Fail|Undecidable` + 违规清单 + 事实 |
| `SliceDeltaCalculator.cs` | 差值入口（复用 `SliceQuery.Delta`） |
| `SliceContractEvaluator.cs` | 纯函数裁决（不降级 Undecidable；append-only / 投影漂移 / 空段 / coverage） |
| `SliceAuditDeclaration.cs` | JSON 声明装载；`default` 必填、角色闭集、合同可枚举 |

### 2.3 适配层 `Frame\DataCenter\DataCenter.Slice\`

| 文件 | 变更 |
|---|---|
| `SliceSchema.cs` | v2 追加 `scope_id/segment_id/ordinal/actor_id` + `ix_slice_change_span/seg` + `slice_rowkey`；`Ensure` 幂等 `ALTER`（旧库补列、旧行 NULL） |
| `SqlSliceStore.Write.cs` | 坐标列写入；`UpsertRowKey / FindRowKey / RemoveRowKey` |
| `SqlSliceStore.Read.cs` | 坐标列读取；新增 `GetChangesBySpan`（动态条件，null 不绑参） |
| `SqlSliceReadStore.cs` | 实现 `ISliceSpanSource` |
| `SliceSpan.cs` | 新增 `SliceRowShape` 与 `ISliceSpanSource` |
| `SliceDiagnostics.cs` | `ISliceCauseSource` 返回 `SliceCause(Json, Coordinates)` |
| `SliceCaptureObserver*.cs` | 每批 cause 快照；行形状委托；删除键经 `slice_rowkey` 恢复；未知表一次诊断；Bulk 保留 `*` 表级语义 |
| `SliceScopeCatalog.cs` | `SliceOptions.RowShape` 注入点 |
| `SliceHost.cs` | 删除 `MarkRun*/Round*/Iteration*/Candidate*`，只保留 `Mark` + `TryFlushRefs` |
| `SliceRefNames.cs` | 已删除（迁入 Agent） |

### 2.4 Agent 消费方

| 文件 | 变更 |
|---|---|
| `Agent.Contract\Runtime\SliceRefNames.cs` | ref 文法 v2：名称含 `executionId`，重跑不撞 `(scope,name)` |
| `Agent.Contract\Runtime\RunSliceBoundary.cs` | `IRunSliceBoundary` + `NullRunSliceBoundary`（计数可见）+ `RunSliceBoundaryHost` + `RunProgressFacts` + `RunProgressSignal` |
| `Agent.RunAudit\RunSliceBoundary.cs` | 边界登记 + 区间差值（只调 `SliceQuery`） |
| `Agent.RunAudit\RunAuditQuery.cs` | `rundelta / runfacts / runverdict` 出口（只读） |
| `Agent.Core\Engine\Loops\AgentRunner.cs` | run start/end 接线 |
| `Agent.Core\Engine\Loops\AgentStageFixedLayer.cs` | round start/end 接线 + 轮差值日志 |
| `Agent.Modules\Response\StateGovernance\IResponseGovernance.cs` | F6：开关开且可判定时用 `ChangedKeys>0` 覆盖自报推进 |
| `Agent.Launcher\...\AgentStorageBundle.cs` | cause 投影、行形状声明装载、边界注册、合同路径、F6 开关读取 |
| `Agent.Launcher\...\AgentUiLibrarySlice.cs` | `query slice` 增 `rundelta/runfacts/runverdict` |
| `Agent.Launcher.csproj` / `Agent.sln` | 引入 `Agent.RunAudit` |
| `Config\slice\dimensions.json` | 通用列 → Agent 语义映射 |
| `Config\slice\contracts.json` | 表角色 + 合同 + `progressEnabled=false` |

### 2.5 门禁与登记

| 工件 | 变更 |
|---|---|
| `Environment\CentralTest\Tools\Gate\Data\Check-DataSliceLayering.ps1` | 扩 L8（行形状字面量）、L11（适配层零域词）、L12（审计零存储/引用=1）、L13（不新增读实现）+ 负对照 |
| `Check-SliceCoordinates.ps1`（新） | schema/读写/映射声明结构判据（C1–C5）+ 正负对照 |
| `Check-SliceAuditDecl.ps1`（新） | 声明 default/角色/合同可枚举（D1–D4）+ 正负对照 |
| `Check-SliceSpanWiring.ps1`（新） | 四个边界调用成对 + `TryFlushRefs` 调用（W1–W3）+ 正负对照 |
| `Frame\PowerShellScript\Baselines\DataSlice\Coordinates.json` | 中性列 → `cause_json` key 映射 |
| `Frame\CsharpPrj\modules.json` / `Share.csproj` / `ModulePaths.generated.props` | 新审计工程登记 |
| `Projects\BuildFramework\Graph\props\CsharpBakeRefs.props` | 新审计程序集进入烘焙引用清单 |
| `Projects\BuildFramework\Mapping\BuildTargetMap.psd1` | `DataSlice.Audit\` 影响面规则 |
| `Environment\CentralTest\TestRunner\TestTargets.psd1` | 增 `dataslice` / `datasliceaudit` 别名 |
| `Gate\Spec\gate-inventory.json` | 已重生成；新门禁脚本当前未被 git 跟踪，故未入册（见 §5） |

### 2.6 测试

| 测试工程 | 新增用例 | 结果 |
|---|---|---|
| `DataSlice.Tests\SliceDeltaTests.cs` | 改回 NetNoop / Bulk 表级 / 真实缺口不可判定 / 快照 / append-only·写者计数 | 5/5 通过；全量 38/38 通过 |
---

## §3 关键设计与实现口径

1. **差值唯一实现**：所有区间差只经 `SliceQuery.Delta`；审计只做「指标 + 合同」。
2. **坐标是派生投影**：`cause_json` 仍是原文单源；四列由消费方投影（`execution_id→segment_id`、`round→ordinal`、`turn_id→actor_id`、`context→scope_id`）。
3. **缺口不降级**：真实缺口 ⇒ `Granularity=Undecidable`，`SliceVerdict` 只出 `Undecidable`，不得转 `Pass`。
4. **NetNoop 不丢**：`before==after` 且存在 op ⇒ 保留条目并标 `NetNoop`，用于空转重写/写放大。
5. **Bulk 只能表级**：含 `ChangeOp.Bulk` 或键 `*` ⇒ `Granularity=Table`，键级判据不得使用。
6. **未知表不刷屏**：行形状声明未命中的表每表只诊断一次；不产生 `capture-drop` 风暴。
7. **删除键可恢复**：`slice_rowkey(tbl,rowid)→key` 由捕获观察者单写；驱动删除时优先缓存，再查派生索引，最后才用 `#rid:`。
8. **重跑不撞 ref**：ref 名称含 `executionId`；同一 `taskKey` 重跑生成新 `ExecutionId`，`(scope,name)` 唯一。
9. **F6 默认关**：`contracts.json` 的 `progressEnabled=false`；关闭时行为与未接入等价。

---

## §4 已验证证据（本轮实测）

| 验证面 | 命令/对象 | 结果 |
|---|---|---|
| 内核编译 | `dotnet build Share.DataSlice.csproj` | 0 错误 |
| 审计编译 | `dotnet build Share.DataSlice.Audit.csproj` | 0 错误 |
| 适配层编译 | `dotnet build DataCenter.Slice.csproj` | 0 错误 |
| 内核+适配测试 | `dotnet test DataSlice.Tests`（--no-build） | 38/38 通过 |
| 审计测试 | `dotnet test DataSlice.Audit.Tests` | 9/9 通过 |
| RunAudit 编译 | `dotnet build Agent.RunAudit.csproj`（跳过烘焙新鲜度） | 0 错误 |
| Agent.Contract / Agent.Core 编译 | 同上 | 0 错误 |
| 层边界门 | `Check-DataSliceLayering.ps1 -SelfTest -Check` | SelfTest PASS；L1–L13 OK |
| 坐标门 | `Check-SliceCoordinates.ps1 -SelfTest -Check` | PASS / OK |
| 声明门 | `Check-SliceAuditDecl.ps1 -SelfTest -Check` | PASS / OK |
| 接线门 | `Check-SliceSpanWiring.ps1 -SelfTest -Check` | PASS / OK |
| 门禁注册表 | `Check-GateRegistry.ps1 -Check` | OK |

---

## §5 未收口事项（必须继续）

### P0 · 阻塞权威验收

1. **Launcher 仍有无关编译错误**
   - `Agent.Core\Orchestration\SessionWorkflow\ConversationSessionService.cs:195/215`：`AttachPipelineOwnership` 无 5 参重载。
   - 该文件属其他在途改动，本轮未改；需由该改动负责人收口，或按新签名补重载。
   - 已顺带修复的同层阻断：`AgentOperationEntry` 的 `OperationFactResult → ContextResult<OperationFacts>`、Entry 缺 `Agent.Axioms` 引用、`ConversationSignalRunner` 缺 `Agent.Session.Workflow` using、`SessionLeaseRenewer` 缺 `Agent.Axioms.Diagnostics` using、`AgentFramework.cs` 多一个右括号。

2. **权威构建与生效断言未跑**
   - 需执行：`Frame\Invoke\Invoke-Frame.ps1 -Action invoke-buildeffective`，随后 `-Action invoke-buildeffective -Assert`。
   - 目的：清除 `BAKE001`（Frame 源已改、权威产物未重建/未记 provenance），并确认 `Share.DataSlice.Audit.dll` 进入烘焙清单与生效面。

3. **唯一验证入口未跑**
   - 需执行：`Frame\Invoke\Invoke-Frame.ps1 -Action invoke-verify -Changed <本轮文件>`。
   - 目的：把内核/适配/门禁/测试一次跑齐，产出批次账与门禁差集。

4. **门禁入册**
   - 三个新门禁脚本尚未被 git 跟踪，`Invoke-GateRunner.ps1 -Inventory` 不会收录。
   - 提交这些脚本后需重跑 `-Inventory`，再跑 `-VerifyInventory`。
   - 当前 `-VerifyInventory` 的 I2/I3 还包含其他在途未跟踪门禁，属既有状态，不是本轮独有。

5. **真实运行验收**
   - 用一次确定性 run 验证：refs 成对无重复、`rundelta.changes == 区间 slice_change 计数`、`runverdict` 三态可复现、同一 task 重跑不撞 ref 主键。
   - 旧 `agent.db` 启动应自动补列；旧行 NULL 可读。

### P1 · 语义与性能

6. **`Check-SliceCoordinates` 目前是结构判据**：校验 schema/读写/映射声明，未做「逐行抽样 == 解析 cause_json」。需补真实库抽样（可通过 C# 辅助或 SQLite 只读连接）。
7. **缺口检测成本**：`SliceQuery.Delta/Snapshot` 通过 `GetChanges(0, hi)` 计算 material gap；大账本上是全量扫描。建议由 `ISliceReadStore` 提供区间 gap 查询，或先按候选 gap 窗口取数。
8. **未知表覆盖缺口**：当前只做一次性诊断，未落 `GapRecord`。若要求「覆盖缺口」可审计，需在未知表首次出现时登记 gap（并纳入门禁）。
9. **`slice_rowkey` 清理**：删除后保留旧映射（利于 rowid 复用恢复），长期增长需清理策略（按 seq 窗口或重建）。
10. **F6 作用域对齐**：`RunProgressSignal` 以 `runId` 为键，治理侧以 `scope` 消费；需确认两者在 task/history 两种 run 下同键，否则信号不生效（开关关闭时无影响）。

### P2 · 可选增强

11. Snapshot 分页/流式（大区间）。
12. 多坐标组合索引（scope+segment+ordinal）。
13. `graph.db`（LiteDB）在合同中显式 `out-of-scope`，禁伪装 pass。

---

## §6 回退与开关

| 能力 | 回退方式 |
|---|---|
| 坐标列 | 列保留、旧行 NULL 可读；代码回退后不影响旧库 |
| F5 接线 | 不注册 `IRunSliceBoundary` ⇒ `NullRunSliceBoundary`（计数可见，不阻断业务） |
| F6 数据差推进 | `Config\slice\contracts.json` 置 `progressEnabled=false`（默认） |
| 合同裁决 | 合同不装载 / 路径缺失 ⇒ `runverdict` 全部 `Undecidable`（不误绿） |
| 审计框架 | Agent 不引用即零影响；纯新增工程 |

---

## §7 运行/验收命令速查

```powershell
# 内核差分 + 完整性
Frame\Invoke\Invoke-Frame.ps1 -Action invoke-regression -Test 'DataSlice\.Tests'
Frame\Invoke\Invoke-Frame.ps1 -Action invoke-regression -Test 'DataSlice\.Audit\.Tests'

# 门禁（开发自检可直接跑；正式验收走 invoke-verify）
pwsh Environment\CentralTest\Tools\Gate\Data\Check-DataSliceLayering.ps1 -SelfTest -Check
pwsh Environment\CentralTest\Tools\Gate\Data\Check-SliceCoordinates.ps1 -SelfTest -Check
pwsh Environment\CentralTest\Tools\Gate\Data\Check-SliceAuditDecl.ps1 -SelfTest -Check
pwsh Environment\CentralTest\Tools\Gate\Data\Check-SliceSpanWiring.ps1 -SelfTest -Check

# 权威构建/生效断言（收口必跑）
Frame\Invoke\Invoke-Frame.ps1 -Action invoke-buildeffective
Frame\Invoke\Invoke-Frame.ps1 -Action invoke-buildeffective -Assert

# 唯一验证入口（批次验收）
Frame\Invoke\Invoke-Frame.ps1 -Action invoke-verify -Changed <本轮文件>

# 门禁入册（新脚本纳入版本控制后）
pwsh Environment\CentralTest\Tools\Gate\Invoke-GateRunner.ps1 -Inventory
pwsh Environment\CentralTest\Tools\Gate\Invoke-GateRunner.ps1 -VerifyInventory
```

---

## §8 结论

通用层（内核差值 / 审计裁决 / 适配坐标与泛化捕获）与消费方接线（Agent 边界、只读出口、F6 开关）已完成代码级闭环，新增单测与门禁均通过。当前唯一硬阻塞是 **Agent.Launcher 中其他在途文件的编译错误** 与 **权威烘焙/生效断言未跑**；这两项收口后即可按 §5 P0 的真实 run 验收进入 trial。

