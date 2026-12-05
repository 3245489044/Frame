# 数据切片运行差值通用框架 —— 框架优先 · 设计与实施

> 版本：v1.0（2026-12-05）
> 范围：把「数据切片 → 区间差值 → 运行合同裁决」建成**存储无关、领域无关**的通用框架；
> **先建通用层（含自有测试），再由 Agent 作为消费方接入**；迁移期对外行为零变化。
> 权威边界：本文是「优先建什么、放在哪层、按什么顺序」的设计与实施权威；
> 参数/阈值的数值单源仍在 `.clinerules\axioms.md` §9，本文不复制数值。
> 关联文档：`Frame\DataCenter\Doc\DataCenter-声明式框架提取-框架优先设计与实施.md`（同体例先例）、
> `Projects\Plug\Agent\doc\Agent-框架架构缺陷分析-2026-12-05.md`（消费方结构性缺陷背景）、
> `Frame\DataCenter\Doc\DataCenter-数据切片运行差值通用框架-实施记录与后续.md`（本轮实施记录与待收口事项）。

---

## §0 一句话结论

> 现有切片框架已具备「捕获 + 内容寻址账本 + 六种查询 + 完整性纯函数」四件套，缺的不是存储能力，
> 而是「**区间差值的通用语义**」与「**合同式裁决的通用宿主**」。因此不重写内核，而是按三层优先建设：
> ① 内核补 `Delta / Snapshot / Granularity`（纯函数，零依赖）；
> ② 新建零依赖工程 `Share.DataSlice.Audit`（表角色 / 合同 / 裁决宿主，只依赖内核）；
> ③ 适配层补「通用运行坐标 + 声明驱动的行形状」；
> Agent 最后接入，只提供**声明**（表角色、合同、边界命名）与**接线**，不新增框架机制。

---

## §1 背景取证

### 1.1 已经成立的能力（保留，不重建）

| 能力 | 证据（文件:行） |
|---|---|
| 写侧零侵入捕获：写 host 统一扇出 5 个写入口 | `Frame\CsharpPrj\Operation\DataStoreDriven\Sqlite\ThreadingSqliteWriteHost.cs:252-266`、`:307-336` |
| 一事务 = 一提交；DDL 一等事件；批量降采样 | `Frame\DataCenter\DataCenter.Slice\SliceCaptureObserver.Tx.cs:12-76`、`SliceCaptureObserver.Append.cs:76-92`、`SliceCaptureObserver.Flush.cs:80-94` |
| 内容寻址 + 链连续 + 提交幂等 + 持久化续号 | `Frame\CsharpPrj\Share\Frameworks\DataSlice\SliceAppender.cs:39-110`、`Frame\DataCenter\DataCenter.Slice\SqlSliceStore.Write.cs:101-116` |
| 六种只读语义；区间含缺口 ⇒ 不可判定 | `Frame\CsharpPrj\Share\Frameworks\DataSlice\SliceQuery.cs:22-111` |
| 完整性纯函数（门禁与运行期共用） | `Frame\CsharpPrj\Share\Frameworks\DataSlice\SliceIntegrity.cs:11-185` |
| 分层门禁（内核零库/零领域词、适配层零重定义、读出口唯一） | `Environment\CentralTest\Tools\Gate\Data\Check-DataSliceLayering.ps1:8-12`、`:117-178` |
| 内核零存储依赖（仅引哈希单源） | `Frame\CsharpPrj\Share\Frameworks\DataSlice\Share.DataSlice.csproj` |
| 适配层职责边界（唯一接触驱动，不定义内核语义） | `Frame\DataCenter\DataCenter.Slice\DataCenter.Slice.csproj`（`ModuleRule_Description`） |

### 1.2 阻断「差值核算」的结构缺口（事实）

| # | 缺口 | 证据（文件:行） | 对通用框架的影响 |
|---|---|---|---|
| G1 | run/round 边界标记未接线（`Mark*` 只有定义） | `Frame\DataCenter\DataCenter.Slice\SliceHost.cs:42-62`；`locate-batch` 无其它命中 | 没有命名区间 ⇒ 只能全表扫 |
| G2 | 命名会撞主键：`slice_ref` 主键 `(scope,name)`，而 `RunId`（Member）= `taskKey`，重跑只换 `ExecutionId` | `Frame\DataCenter\DataCenter.Slice\SliceSchema.cs:66-69`；`Projects\Plug\Agent\src\Agent.Contract\Runtime\RunRef.cs:32,47-49`；`Projects\Plug\Agent\src\Agent.Core\Engine\Loops\AgentRunner.cs:227-234` | 通用层一旦接线就会在重跑时抛重复登记 ⇒ **F0 必须先做命名归位** |
| G3 | 行回读硬编码 `[NodeKey],[Doc]` | `Frame\DataCenter\DataCenter.Slice\SliceCaptureObserver.Flush.cs:129-139` | 框架只对一类表成立 ⇒ 不通用 |
| G4 | 删除键退化为 `#rid:<rowid>` | 同上 `:106-110` | 键级差值失真 |
| G5 | 差值只保净结果，`before==after` 被丢弃 | `Frame\CsharpPrj\Share\Frameworks\DataSlice\SliceQuery.cs:53-62` | 无法区分「无变化」与「空转重写」，无法算写放大 |
| G6 | Bulk 与缺口的粒度未进结果 | `SliceCaptureObserver.Flush.cs:84-91`；`SliceQuery.cs:88` | 调用方无法区分「精确 0」与「不可知」 |
| G7 | 适配层已持有域词命名（run/round/iter/cand） | `Frame\DataCenter\DataCenter.Slice\SliceHost.cs:41-59`、`SliceRefNames.cs` | 通用层不应定义业务边界语义 ⇒ 需下移为消费方 |

### 1.3 依赖现状（决定"放哪层"的硬事实）

| 工程 | 现有依赖 | 约束 |
|---|---|---|
| `Share.DataSlice` | `Share.ContextGeometry`（哈希单源） | 零存储引擎、零领域词（`ModuleRule_Rules` SL8） |
| `DataCenter.Slice` | 内核产物 + `UniversalWorkflowFramework` + `DataManage.Sqlite`（烘焙引用） | L3 适配层；不得重定义内核类型 |
| 新通用审计 | 计划：仅 `Share.DataSlice` + BCL | 不得引存储、不得引 Agent |
| Agent 消费方 | 现有 `DataCenter.Slice` / `Share.DataSlice` 产物 | Agent 侧禁 `ProjectReference` Frame（走烘焙产物） |

**推论（事实 → 建议）**：`DataSlice.Audit` 不能放进 `DataCenter.Slice`（会把"存储无关的裁决"绑死到 SQLite），
也不能放进内核（内核必须保持最小、零领域、零审计政策）。**建议**：新建独立零依赖程序集，与内核同族但独立发布。

---

## §2 目标与原则（框架优先）

1. **框架优先**：通用层先独立建成并配自有测试；Agent 在框架验收后才切换为消费方。
2. **零领域词**：通用层不出现 `run/round/iteration/agent/task/engine` 等业务词；边界命名由消费方组合。
3. **零存储依赖**：`Share.DataSlice.Audit` 只依赖内核与 BCL；不引 SQLite、不引 `DataCenter.*`。
4. **只提机制，不提政策**：表角色、合同阈值、进度口径留消费方声明；框架只提供**判据宿主**与**结构事实类型**。
5. **单一实现**：差值语义只在 `SliceQuery`；完整性只在 `SliceIntegrity`；裁决只在 `DataSlice.Audit`。
   禁止适配层/Agent 各自再写一套比较逻辑（`axioms:Strategy.SingleImplementation`）。
6. **可判据化**：每条新增机制必须给出「复算命令 / 文件:行 / 计数」；给不出 ⇒ 不入库
   （`logic:Sec.4.1@see` ENTRY-WF）。
7. **不超前抽象**：第一个消费方（Agent）接入前，不引入多租户/多存储适配；先让一条链路端到端成立。

---

## §3 归属切分：什么进通用框架，什么留消费方

| 工件 | 归属 | 理由 | 判据 |
|---|---|---|---|
| `SliceDelta / SliceSnapshot / SliceGranularity` | **通用（内核）** | 纯结构运算，与域无关 | 零领域词、零存储 |
| `SliceIntegrity` 扩展（append-only / 写者计数） | **通用（内核）** | 同一事实的判定单源 | 与现有门禁共用 |
| `SliceTableRole`（`Truth/Event/Projection/Cache`） | **通用（审计）** | 结构性角色，不含业务名 | 角色闭集，禁扩展词 |
| `SliceContract / SliceVerdict / SliceAudit` | **通用（审计）** | 判据宿主；输入是结构事实 | 纯函数，无 IO |
| 运行坐标列（`scope_id/segment_id/ordinal/actor_id`） | **通用（适配层）** | 存储侧索引需要固定列名；用中性词承载 | 列名中性、可空 |
| 行形状（key/content 列）来源 | **通用（适配层+委托）** | 适配层不认表，消费方注入 | 委托注入，零表名 |
| `run/round/iter/cand` 命名与文法 | **消费方（Agent）** | 业务边界语义 | Frame 侧零命中（新增门禁） |
| 表角色映射、合同阈值、进度口径 | **消费方（Agent 声明）** | 政策 | 声明面单源 |
| 边界接线、出口、UI 查询 | **消费方（Agent）** | 运行编排 | 不改 Frame |

> 一句话：**框架提供"怎么算"，消费方声明"算什么、算到什么程度算合格"**。

---

## §4 通用框架形态

### 4.1 工程布局（新增 + 小改）

```text
Frame\CsharpPrj\Share\Frameworks\
├── DataSlice\                         既有内核（小改：新增差分原语）
│   ├── SliceModel.cs                   + SliceGranularity / SliceDeltaEntry / SliceDelta
│   ├── SliceQuery.cs                   + Delta / Snapshot
│   ├── SliceIntegrity.cs               + AppendOnlyViolations / WriterCounts
│   └── Share.DataSlice.csproj          依赖不变（仅 Share.ContextGeometry）
├── DataSlice.Audit\                   新增 · 零依赖审计框架
│   ├── Share.DataSlice.Audit.csproj    仅 ProjectReference: Share.DataSlice
│   ├── SliceTableRole.cs               Truth | Event | Projection | Cache（闭集）
│   ├── SlicePolicy.cs                  表策略（角色/append-only/排除/责任方标识）
│   ├── SliceContract.cs                合同（require/forbid/progress/coverage/integrity）
│   ├── SliceVerdict.cs                 Pass | Fail | Undecidable + 违规清单 + 事实
│   ├── SliceDeltaCalculator.cs         Span + 策略 → 指标（纯函数）
│   └── SliceContractEvaluator.cs       指标 + 合同 → 裁决（纯函数）
└── DataSlice.Audit\Declarations\       声明装载（BCL + System.Text.Json）

Frame\DataCenter\DataCenter.Slice\      既有适配层（小改）
├── SliceSchema.cs                      + 通用坐标列与索引；+ slice_rowkey（派生索引）
├── SliceCaptureObserver.*.cs           坐标落列；行形状委托；删除键恢复
├── SqlSliceStore.Read/Write.cs         + GetChangesBySpan(scope, segment, ordinal?)
└── SliceHost.cs                        仅保留 Mark(scope,name)（域命名下移）

Projects\Plug\Agent\                   消费方（只加声明与接线，不加框架机制）
├── src\Agent.RunAudit\                 新增：RunDeltaCalculator 装配 / RunContract 装载 / 出口
├── Config\slice\dimensions.json        新增：通用坐标 → Agent 语义映射
├── Config\slice\contracts.ushar        新增：表角色 + 运行合同
└── src\Agent.Launcher\...\Storage\     接线 SliceHost（Mark/flush）
```

工程登记（必做，否则构建面找不到）：

1. `Frame\CsharpPrj\modules.json` 增 `"Share.DataSlice.Audit": "Share\\Frameworks\\DataSlice.Audit\\Share.DataSlice.Audit.csproj"`；
2. 运行 `Frame\PowerShellScript\Share\Solution\Generate-ModulePaths.ps1` 重新生成模块路径 props；
3. 伞工程登记（`Share` 伞）；叶子工程不直挂 `MainProj.sln`（门禁 `SolutionUmbrella`）；
4. 产物随烘焙产出（`DataCenter.Slice` 已有 `CsharpPrjBakedRefs` 先例），并登记烘焙引用清单。

### 4.2 通用坐标词汇（中性名，承载业务语义）

| 通用列 | 含义 | Agent 映射（声明面） | 可空 |
|---|---|---|---|
| `scope_id` | 区间所在作用域 | `RunId`（Member = taskKey） | 是 |
| `segment_id` | 一次执行的唯一段 | `ExecutionId` | 是 |
| `ordinal` | 段内序号 | `Round` | 是 |
| `actor_id` | 执行体引用 | `TurnId` | 是 |

```sql
-- v2 追加列（向后兼容：旧行 NULL）
ALTER TABLE slice_change ADD COLUMN scope_id   TEXT;
ALTER TABLE slice_change ADD COLUMN segment_id TEXT;
ALTER TABLE slice_change ADD COLUMN ordinal    INTEGER;
ALTER TABLE slice_change ADD COLUMN actor_id   TEXT;
CREATE INDEX IF NOT EXISTS ix_slice_change_span ON slice_change(scope_id, ordinal, seq);
CREATE INDEX IF NOT EXISTS ix_slice_change_seg  ON slice_change(segment_id, seq);

-- 删除键恢复（派生索引：单写者 = 捕获观察者，可重建；不承载业务语义）
CREATE TABLE IF NOT EXISTS slice_rowkey(
  tbl TEXT NOT NULL, rowid INTEGER NOT NULL, key TEXT NOT NULL, seq INTEGER NOT NULL,
  PRIMARY KEY(tbl,rowid)
);
```

**单源纪律**：`cause_json` 仍是原文单源；四列是**派生投影**。门禁逐行断言「列值 == 解析 `cause_json`」，
不一致即红（防第二真源）。

### 4.3 API 草案（通用层）

```csharp
namespace Share.DataSlice;

public enum SliceGranularity { Key, Table, Undecidable }

public sealed record SliceDeltaEntry(
    string Table, string Key, ChangeKind Kind,
    ContentId? Before, ContentId? After,
    int Ops, long Bytes, long SeqLo, long SeqHi,
    int WriterCount, bool NetNoop);

public sealed record SliceDeltaStats(
    int Changes, int Added, int Removed, int Changed, int NetNoop, int Tables);

public sealed record SliceDelta(
    bool Decidable, string? Reason, SliceGranularity Granularity,
    IReadOnlyList<SliceDeltaEntry> Entries, SliceDeltaStats Stats);

public static class SliceQuery
{
    // 净差（键首尾）+ 全量 op 统计；before==after 不再丢弃，标 NetNoop
    public static SliceDelta Delta(ISliceReadStore store, long loExclusive, long hiInclusive);

    // 只读快照（不写文件）：用于回放等价与跨点比较
    public static IReadOnlyDictionary<(string Table, string Key), ContentId?> Snapshot(
        ISliceReadStore store, long seq);
}
```

```csharp
namespace Share.DataSlice.Audit;

public enum SliceTableRole { Truth, Event, Projection, Cache }

public sealed record SlicePolicy(
    string Table, SliceTableRole Role, bool AppendOnly,
    bool ExcludedFromProgress, string? Owner);

public sealed record SliceContract(
    string Name,
    IReadOnlyList<SliceRequirement> Requirements,
    IReadOnlyList<SliceForbid> Forbids,
    bool AllowEmptySegment,
    string EmptyExcuseSuffix,      // 例：":no-progress"（消费方命名）
    double MinCauseCoverage,
    bool RequireIntegrity);

public sealed record SliceVerdict(
    SliceVerdictState State, IReadOnlyList<string> Violations,
    IReadOnlyDictionary<string, object?> Facts);

public static class SliceDeltaCalculator
{
    // span 只是 seq 区间 + 可选坐标过滤；不认识 run/round
    public static SliceDelta Calculate(
        ISliceReadStore store, long seqLo, long seqHi,
        IReadOnlyDictionary<string, SlicePolicy> policies);
}

public static class SliceContractEvaluator
{
    public static SliceVerdict Evaluate(
        SliceContract contract, SliceDelta delta,
        IReadOnlyList<GapRecord> gaps, IReadOnlyList<SliceRef> refs);
}
```

> 关键：`Audit` 只消费 `ISliceReadStore`（或调用 `SliceQuery`），**不再实现 `ISliceReader`**
> —— 保住适配层门禁 L6「读出口实现恰 1 个」。

### 4.4 适配层新增查询（不改变语义单源）

```csharp
public interface ISliceSpanSource
{
    // 按通用坐标取区间变更（走 ix_slice_change_span / seg）
    IReadOnlyList<ChangeRecord> GetChangesBySpan(
        string? scopeId, string? segmentId, int? ordinal,
        long seqLoExclusive, long seqHiInclusive);
}
```

实现只做 SQL 取数（映射到 `ChangeRecord`），**差值仍在 `SliceQuery`**。

---

## §5 通用判据语义（Delta → 指标 → 裁决）

### 5.1 三层差值（禁止混用）

| 层 | 定义 | 回答的问题 | 载体 |
|---|---|---|---|
| 净差 | 每键首尾哈希（before=首条 prev，after=末条 next） | 区间结束后**结果**变了什么 | `SliceDeltaEntry` |
| 事件流 | 逐条 `op/seq/cause` | **过程**怎么写、重试/写放大多少 | `slice_change` |
| 快照等值 | `Snapshot(seq)` 摘要 | **回放**是否等价 | `ContentId` 摘要 |

### 5.2 指标（全部由 Delta 机械计算）

| 指标 | 定义 | 用途 |
|---|---|---|
| `ChangedKeys` | `Added+Removed+Changed` 计数 | 推进量 |
| `NetNoop` | 首尾哈希相同但存在 op | 空转重写检测 |
| `WriteAmplification` | `Ops / max(1, ChangedKeys)` | 写放大 |
| `WriterCount` | 同键的 `segment_id` 去重数 | 运行期单写者 |
| `CauseCoverage` | 非空 `cause_json` 占比 | 可归因性 |
| `AppendOnlyViolations` | append-only 表上非 Insert 的 op 数 | 事件表纪律 |
| `ProjectionDrift` | 同区间 projection 有变而 truth 无变 | 投影漂移 |
| `Granularity` | 含 Bulk ⇒ `Table`；含缺口 ⇒ `Undecidable` | 可判定性 |

### 5.3 角色语义（结构性，不含业务名）

| 角色 | 净差含义 | 缺省判据 |
|---|---|---|
| `Truth` | 运行推进 | 非空段至少 1 项变更（或声明允许空段 + 豁免标记） |
| `Event` | 过程证据 | append-only；每段至少 1 条（可声明豁免） |
| `Projection` | 由 Truth 解释 | 有变更 ⇒ 同段（或声明窗口）内 Truth 有变更 |
| `Cache` | 不参与进度 | 只计数；写点越界 ⇒ 违规 |

### 5.4 三态裁决

```text
Pass        : 合同全部满足
Fail        : 任一硬判据违反（逐条给 表:键:seq + 违规码）
Undecidable : 缺口 / Bulk / Blob 缺失 / 声明缺失 / 证据不足
```

**铁律**：`Undecidable` 不得降级为 `Pass`（`axioms:AX.NoSilentOutlet`）；
`Fail` 与 `Undecidable` 都必须给出可复算依据（`复算命令` 或 `文件:行`）。

---

## §6 优先序：为什么按 F0 → F6 建

### 6.1 依赖图（先建叶，后建枝）

```text
F0 命名/归属归位（Frame 适配层去域词）
      │  （否则后续通用层继续携带 run/round 词）
      ▼
F1 通用坐标列 + SliceCause（适配层）
      │  （没有坐标 ⇒ 差值只能全表扫；审计无法按段取数）
      ▼
F2 差分原语 Delta/Snapshot/Granularity（内核）
      │  （差值语义唯一实现，先于任何裁决）
      ▼
F3 通用审计框架 Share.DataSlice.Audit（新工程）
      │  （策略/合同/裁决宿主，只依赖内核）
      ▼
F4 适配层泛化捕获（行形状/删除键/Bulk 粒度）
      │  （否则框架只对一类表成立，不通用）
      ▼
F5 Agent 接线 + 声明 + 出口（消费方）
      │  （最后接入，验证"通用层真的够用"）
      ▼
F6 数据差驱动推进（消费方开关，可选）
```

### 6.2 逐阶段施工单

#### F0 · 命名与归属归位（通用化前置，改动最小、阻塞最大）

| 项 | 内容 |
|---|---|
| 交付 | ① `SliceRefNames`（run/round/iter/cand）从 `DataCenter.Slice` 下移到 Agent；② Frame 适配层只保留 `SliceHost.Mark(scope,name)` 与 `TryFlushRefs`；③ ref 文法 v2（含 `ExecutionId`）由消费方组合，Frame 不解释 |
| 理由 | G2：`RunId` = `taskKey`，重跑只换 `ExecutionId`；若框架保留 `run:{runId}:start` 生成器，接线即撞 `(scope,name)` 主键 |
| 判据 | 适配层源码 `run/round/iter/cand/agent/task` 命中 = 0（新增门禁 L11）；`SliceRefNames` 在 `DataCenter.Slice` 零命中（正对照：`Mark(` 仍 ≥1） |
| 回退 | 保留 v1 生成器为 `dep` 别名；单提交可撤 |
| 风险 | 低（当前 `SliceRefNames`/`Mark*` 无消费点，见 §1.2 G1） |

#### F1 · 通用坐标列 + 结构化 cause（适配层）

| 项 | 内容 |
|---|---|
| 交付 | `SliceSchema` v2（4 列 + 2 索引 + `slice_rowkey`）；`SliceCause` 结构化（`ISliceCauseSource` 扩为返回结构 + JSON 序列化单点）；`CommitDraft.Coordinates`；`GetChangesBySpan` |
| 理由 | 按段取差值是所有后续能力的前提；`cause_json` 已含 `execution_id/round/turn_id`（`Projects\Plug\Agent\src\Agent.Operation\Agent.Operation.Runtime\Context\OperationSliceCause.cs:24-38`），只是未落列 |
| 判据 | `Check-SliceCoordinates -Check`：抽样 1000 行列值 == 解析 `cause_json`；`GetChangesBySpan` 结果 == JSON 过滤结果；旧库（无列）启动自动 `ALTER` 成功且旧行 NULL 可读 |
| 回退 | 列保留但停写；读取退回 JSON 路径（开关） |
| 风险 | 中（账本 schema 变更；必须幂等迁移 + 备份说明） |

#### F2 · 差分原语（内核，纯函数）

| 项 | 内容 |
|---|---|
| 交付 | `SliceGranularity/SliceDeltaEntry/SliceDeltaStats/SliceDelta`；`SliceQuery.Delta`（NetNoop 不丢）；`SliceQuery.Snapshot`；`SliceIntegrity.AppendOnlyViolations/WriterCounts` |
| 理由 | G5/G6：现有 `Frame\CsharpPrj\Share\Frameworks\DataSlice\SliceQuery.cs:53-62` 丢弃"改了又改回"，且不表达 Bulk/缺口粒度；差值必须有**唯一实现** |
| 判据 | `DataSlice.Tests` 新增：① Insert→Update→改回 ⇒ 1 条 `Changed+NetNoop`、`Ops=3`；② 含 Bulk ⇒ `Granularity=Table`、键级为空；③ 含 material gap ⇒ `Undecidable`；④ Snapshot 摘要 == 锚点摘要；⑤ append-only/写者计数各 1 正 1 负 |
| 回退 | 纯新增，删文件即回退 |
| 风险 | 低 |

#### F3 · 通用审计框架（新工程，零依赖）

| 项 | 内容 |
|---|---|
| 交付 | `Share.DataSlice.Audit`：`SliceTableRole/SlicePolicy/SliceContract/SliceVerdict`、`SliceDeltaCalculator`、`SliceContractEvaluator`、声明装载（JSON/ushar，`default` 必填）、`ModuleRule`（零存储、零领域词） |
| 理由 | 把"校验"变成可复用宿主，消费方只写声明；放内核会污染最小内核，放适配层会绑死 SQLite |
| 判据 | `DataSlice.Audit.Tests`：策略/合同/裁决表驱动（每判据 1 正 1 负）；`default:∅` 拒绝装载；`Undecidable` 传播；工程引用数 = 1（仅内核）；新工程 `run/round/agent/task` 命中 = 0 |
| 回退 | 纯新增；Agent 不引用即零影响 |
| 风险 | 低 |

#### F4 · 适配层泛化捕获（让框架"对任意表成立"）

| 项 | 内容 |
|---|---|
| 交付 | 行形状委托 `Func<string, SliceRowShape?>`（Agent 用 `Config\nodes\foundation\tables.ushar` 的 `key=NodeKey` + `Doc` 注入）；未知表一次性诊断 + 覆盖缺口；删除键经 `slice_rowkey` 恢复；Bulk 粒度显式 |
| 理由 | G3/G4：当前 `Frame\DataCenter\DataCenter.Slice\SliceCaptureObserver.Flush.cs:129-139` 硬编码 `[NodeKey],[Doc]`，只对节点表成立 ⇒ 不满足"基础通用框架" |
| 判据 | 非节点形表（临时造）能产出正确键级变更；未知表不产生 `capture-drop` 风暴（诊断计数 = 1）；删除后同键历史链连续 |
| 回退 | 委托返回 `null` ⇒ 退回既有硬编码路径（过渡） |
| 风险 | 中（捕获热路径；需性能对照） |

#### F5 · Agent 接入（消费方：声明 + 接线 + 出口）

| 项 | 内容 |
|---|---|
| 交付 | ① `Projects\Plug\Agent\Config\slice\dimensions.json`（通用列 → RunId/ExecutionId/Round/TurnId）；② `Contracts.ushar`（表角色 + 合同）；③ 4 个边界接线（见 §6.3）；④ `Agent.RunAudit` 装配与 `query slice rundelta/runfacts/runverdict` 出口 |
| 理由 | 通用层验收后再接入，才能证明"通用层够用、没有偷偷塞域逻辑" |
| 判据 | 一次确定性 run：refs 成对、无重复；`rundelta` 的 `Changes` == 区间内 `slice_change` 计数；`runverdict` 三态可复现；同一 task 重跑不撞 ref 主键 |
| 回退 | 不接线 = 现行为；声明不装载 = 全部 `Undecidable`（不误绿） |
| 风险 | 中 |

#### F6 · 数据差驱动推进（消费方开关，收益最大、最后做）

| 项 | 内容 |
|---|---|
| 交付 | round 结束用 `SliceDelta` 计算「本轮是否推进」，喂给既有 `SM.EvaluateDrivenUpdate` 的**声明判据**；run 结束落一条审计事实；开关默认关 |
| 理由 | 把"进度/空转"从自报换成结构事实（`axioms:AX.MacroMicroSeparation` / `theorems:TH.TH-15`） |
| 判据 | 开关关 = 行为等价（全量回归绿）；开关开 = 合成"零差值轮"被判空转、"有差值轮"不清零；写账者仍唯一（`EvaluateDrivenUpdate` 调用点不增） |
| 回退 | 开关关闭即回旧路径 |
| 风险 | 高（触及轮决策；必须独立提交 + 故障注入） |

### 6.3 Agent 边界接线点（F5 用，已核实）

| 边界 | 落点 | 说明 |
|---|---|---|
| run start | `Projects\Plug\Agent\src\Agent.Core\Engine\Loops\AgentRunner.cs:227-234` | `ExecutionIdentityContext.Enter` 后；`ExecutionId` 此时已生成 |
| round start | `Projects\Plug\Agent\src\Agent.Core\Engine\Loops\AgentStageFixedLayer.cs:60-68` | `state.BeginRound(ct)` 之后；round 已播种 |
| round end | `Projects\Plug\Agent\src\Agent.Core\Engine\Loops\AgentStageFixedLayer.cs:346-380` | 结算完成后；此处 flush refs + 触发轮核算 |
| run end | `Projects\Plug\Agent\src\Agent.Core\Engine\Loops\AgentRunner.cs:287-466` | `finally` 内终态判定后；flush refs + 触发 run 核算 |

> 注入方式：经 `AgentRunPorts` 加只读端口（`IRunSliceBoundary`），组合根装配；
> 未装配 ⇒ no-op **但计数可见**（禁静默，`axioms:AX.NoSilentOutlet`）。

### 6.4 为什么不做的事

| 不做 | 理由 |
|---|---|
| 新建第二套切面/第二账本 | 违反 `axioms:Strategy.SingleImplementation`；现有账本已够 |
| 把表角色/合同放进内核或适配层 | 政策不属于机制；会让通用层携带消费方语义 |
| 让审计结果直接翻转业务终态（先） | 误报会把任务判死；先 shadow 出误报率 |
| 用日志/自述作为差值来源 | 载体不可外部复算（`axioms:SEP.JudgmentCarrierStructural`） |
| 一次性把 `graph.db`（LiteDB）纳入 | 无行级钩子；二阶段在单一写点装饰，避免半成品抽象 |

---

## §7 门禁与测试（通用层自带判据）

### 7.1 新增/扩展门禁

| 门禁 | 判据（结构事实） | 负对照 |
|---|---|---|
| `Check-DataSliceLayering` 扩 L8 | 适配层 `[NodeKey]`/`[Doc]` 字面量 = 0（行形状必须经委托） | 写死一列 ⇒ 红 |
| 同上 扩 L9 | 每个 in-scope 表在声明面有 key/content；未知表诊断点 ≥1 | 删一条声明 ⇒ 红 |
| 同上 扩 L10 | `new SQLiteConnection(` 写路径仅出现在 `ThreadingSqliteWriteHost`（写入口唯一） | 造第二写连接 ⇒ 红 |
| 同上 扩 L11 | 适配层目录 `run/round/iter/cand/agent/task/engine` 命中 = 0 | 造一行 `run` ⇒ 红 |
| 同上 扩 L12 | 新审计工程：`System.Data`/`SQLite`/`DataCenter` 引用 = 0；ProjectReference 数 = 1（内核） | 加一条 SQLite using ⇒ 红 |
| 同上 扩 L13 | `ISliceReader` 实现点仍 = 1（审计不得新增实现） | 造第二实现 ⇒ 红 |
| `Check-SliceCoordinates`（新） | 抽样行：`scope_id/segment_id/ordinal/actor_id` == 解析 `cause_json` | 篡改一列 ⇒ 红 |
| `Check-SliceAuditDecl`（新） | 每表一条策略；角色 ∈ 闭集；`default` 非空；`crit:macro` 判据带复算命令 | 删策略/置空 default ⇒ 红 |
| `Check-SliceSpanWiring`（新） | 4 个边界调用点成对存在（start/end），且 `TryFlushRefs` ≥2 | 删一处 ⇒ 红 |

> 门禁实现落 `Environment\CentralTest\Tools\Gate\Data\`；基线/数值单源放 `Frame\PowerShellScript\Baselines\`；
> 注册进 `GateManifests.psd1`（禁在文档里写死件数）。

### 7.2 测试矩阵

| 测试面 | 用例（正/负各一） | 归属 |
|---|---|---|
| 差分语义 | 改回 ⇒ `NetNoop`；Bulk ⇒ `Table`；gap ⇒ `Undecidable` | `Environment\CentralTest\Frame\CSharpTest\Share.Tsets\DataSlice.Tests` |
| 快照等值 | 回放摘要 == 锚点摘要；blob 缺失 ⇒ 失败可见 | 同上 |
| 策略/合同 | 角色闭集；append-only 违规；projection 漂移；coverage 不足 | 新增 `DataSlice.Audit.Tests` |
| 迁移 | 旧库自动加列；旧行 NULL 可读；回退开关 | `DataSlice.Tests` |
| 通用捕获 | 非节点形表键级变更；未知表诊断=1；删除键恢复 | `DataSlice.Tests` + `DataCenter.Slice` 集成 |
| Agent 接入 | refs 成对；重跑不撞键；`rundelta` 计数对账；三态出口 | `Agent.Launcher.Tests` / 新增 `Agent.RunAudit.Tests` |

---

## §8 迁移与兼容

1. **行为零变化**：F0–F4 全部为新增或可停写；Agent 未接线时，现有捕获/查询行为逐字不变。
2. **schema 兼容**：`ALTER TABLE ... ADD COLUMN` 幂等；旧行 NULL 视为「坐标未知」，
   按 run 查询时不被选中；`Check-SliceCoordinates` 只对非 NULL 行抽样。
3. **读面兼容**：`ISliceReader` 签名不变；新增能力走 `ISliceReadStore` + 静态 `SliceQuery`，
   不需要改任何既有实现（L6 仍成立）。
4. **消费方切换**：Agent 先只读（`query slice rundelta/runfacts`），再按开关启用合同裁决；
   合同未装载 ⇒ 全部 `Undecidable`，不会误绿。
5. **产物与登记**：新工程登记 `modules.json`、生成模块路径、进伞工程、进烘焙清单；
   漏登记即构建面找不到（门禁 `SolutionUmbrella` / `BakeRefsCoverage`）。

---

## §9 风险与不可判定边界

| 风险 | 表现 | 处置 |
|---|---|---|
| Bulk 降采样 | 只能表级判定 | `Granularity=Table`；键级判据 `Undecidable`；阈值可声明 |
| 缺口/伪 gap | 账本不可判定 | 沿用 `SliceIntegrity.MaterialGaps` 过滤；剩余 gap ⇒ `Undecidable` |
| 跨库（LiteDB 图） | 不在切片范围 | 声明为 `out-of-scope`；合同中显式标注，禁伪装 pass |
| 崩溃窗口 | 业务写已提交、提交行未补写 | 复用 `CommitKind.Repair` 作补账入口（需补生产者） |
| 性能 | 大区间扫描 | 走 `ix_slice_change_span/seg`；`Cache` 表只计数；`Snapshot` 分页 |
| 审计误报 | 任务被误判失败 | 先 shadow；`Fail` 只出证据不翻转业务终态；误报率达标后再定 enforce |
| 契约漂移 | 列与 `cause_json` 不一致 | `Check-SliceCoordinates` 门禁逐行判红 |

---

## §10 验收清单（每阶段复制即用）

```powershell
# 通用层回归（示例：以 TestTargets 别名表为准）
Frame\Invoke\Invoke-Frame.ps1 -Action invoke-regression -Test dataslice -Project 'DataSlice\.Tests'

# 分层与完整性门禁（含负对照自检）
pwsh Environment\CentralTest\Tools\Gate\Data\Check-DataSliceLayering.ps1 -Check -SelfTest
pwsh Environment\CentralTest\Tools\Gate\Data\Check-SliceIntegrity.ps1 -Check -SelfTest

# 新增门禁（F1/F3/F5 各自落地后启用）
pwsh Environment\CentralTest\Tools\Gate\Data\Check-SliceCoordinates.ps1 -Check -SelfTest
pwsh Environment\CentralTest\Tools\Gate\Data\Check-SliceAuditDecl.ps1 -Check -SelfTest
pwsh Environment\CentralTest\Tools\Gate\Data\Check-SliceSpanWiring.ps1 -Check -SelfTest
```

**每阶段完成的硬条件**（缺一不算完成）：

```text
① 新增/变更件有 复算命令（或 文件:行 清单）
② 正向样本通过 + 负向样本判红（负对照不可省）
③ 通用层零领域词、零存储依赖（L11/L12 绿）
④ 单源未被破坏（差值在 SliceQuery、完整性在 SliceIntegrity、裁决在 Audit、读出口=1）
⑤ 行为零变化证据（未接线路径的既有测试全绿）
```

---

## §11 待决事项（实施前需确认，缺省不视为已定）

| # | 议题 | 选项 | 建议 | 影响面 |
|---|---|---|---|---|
| D1 | 坐标列形态 | ① 固定 4 列（`scope_id/segment_id/ordinal/actor_id`）② 通用 `slice_dim(seq,name,value)` 归一表 | **①**：可索引、查询简单；②会放大写量且需 join | `slice_change` schema、索引、迁移 |
| D2 | 审计工程命名 | ① `Share.DataSlice.Audit` ② `Share.DataSlice.Contracts` | **①**：与"裁决"语义一致 | modules.json、伞工程、烘焙清单 |
| D3 | 合同装载格式 | ① `.ushar`（与 Config 声明面一致）② JSON | **①**：项目声明面统一；解析器单源 | 声明面、门禁、热重载 |
| D4 | 裁决后果 | ① 先 shadow（只出证据/门禁判红）② 硬合同直接判 run 失败 | **①**：先拿误报率；②需独立评审 | 运行终态、用户可见性 |
| D5 | F6 是否本期 | ① 本次只到 F5（只读核算）② 同批做 F6（数据差驱动推进） | **①**：先让"可判"成立，再改运行决策 | 轮决策、回归面 |

> 决策未定前：默认只做 F0–F4（通用层），F5/F6 视为未授权范围。

