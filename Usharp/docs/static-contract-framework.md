# Usharp 静态契约框架（P0 声明面 + P1 实现面）

> 目的：把「声明 ↔ 实现」的矛盾在**编译/装载期**判出来，而不是等引擎在运行期以 `exec.port-missing`、
> `node.endpoint` missing、`commit.apply` 超时等形式爆炸。判据全部数据化，新增一类缺陷通常只改数据、不写代码。

## 分层（单向依赖，下层不许知道上层）

| 层 | 位置 | 职责 | 禁止 |
|---|---|---|---|
| 事实 | `Static/StaticFact.cs`、`Static/StaticFactBuilder.cs`、`Static/StaticImplFacts.cs` | 把一次编译投影为 `Kind/Id/File/Line/Fields` 的事实集合 | 不做归一、不回填默认值（「未声明」与「声明为空」必须可区分） |
| 内核 | `Static/StaticContractKernel.cs` | 跑「规则 × 谓词」，按 `Code|File|Line|FactId|Detail` 去重 | 不含任何领域知识 |
| 谓词 | `Static/StaticContractPredicates.cs` | 通用判据算子（closure/subset/unique/each/exists/cardinality/acyclic/fresh） | 未注册的谓词引用即抛（禁空规则假绿） |
| 规则 | `Static/StaticContractRules.cs` | 纯数据：规则 id + 码 + 来源种类 + 谓词 + 参数 | 不写 if |
| 接入 | `Static/StaticContractGateRule.cs` → `UsharpValidator` | 常驻闸（排在 `UnregisteredPrefixGateRule` 之后、领域包之前） | 事实文件坏先报 US1024，再跑内核 |

## 事实来源（三类，互不覆盖）

1. **声明面**：`.ushar` 的 `[KeySpace]/[Node]/[Flow]/[Relation]/[Edge]`，由 `StaticFactBuilder` 读既有 facet 视图产出（端口解析复用 `ResourceNodeType.ParsePorts`，与 Emit 同一原始实现）。
2. **实现面**：`functions.facts.json`（`schemaVersion=1`），由抽取器 `src/Usharp.Facts` 产出，`StaticImplFacts` 只读。
3. **实现自述**：描述符第三参 `producedPorts`，抽取器写入 `produced[]`，落成 `Impl.declared` 字段。

实现面事实刻意**不进运行时配置树**（在 `Projects/Plug/Agent/Facts/`）：没有事实 ⇒ 交叉判据按「目标面为空 ⇒ 跳过」，启动行为不变；CI/门禁用 `USHARP_IMPL_FACTS` 显式开启。

## 规则表（`StaticContractRules.Core`）

| # | 规则 id | 码 | 来源种类 | 谓词 | 关键参数 |
|---|---|---|---|---|---|
| ① | `node.inport.vocabulary` | US1020 | Node | closure | `field=inports`、`targetKind=Port`、`exemptPrefix=nodes.` |
| ② | `node.nullable.subset` | US1021 | Node | subset | `nullable ⊆ outports` |
| ③ | `node.conditional.subset` | US1021 | Node | subset | `conditional ⊆ outports` |
| ④ | `node.required.subset` | US1021 | Node | subset | `required ⊆ inports` |
| ⑤ | `node.name.unique` | US1022 | Node | unique | `scope=file`（一个文件=一个 `[Flow]`，跨流同名合法） |
| ⑥ | `node.outport.realized` | US1023 | Node | each | `outports \ (nullable∪conditional) ⊆ keys(每分支)`、`guardKind=Impl` |
| ⑦ | `impl.outport.declared` | US1025 | Impl | each | `declared ⊆ keys(每分支)` |
| ⑧ | `impl.coverage.gap` | US1026 | ImplSkip | report | 抽出盲区逐条报出（Warning，不判对错） |

⑤ 的 `scope=file` 是被真实数据打出来的：首版全局唯一，扫 `Config/workflows` 报 36 条全为跨文件同名（`intake`/`verify`/`initialize`）。

⑥ 必须用 **∀（每个分支）** 而不是键并集：`PurgeAsync` 主分支产 `status/reason_code`、早退分支不产，并集判「有」而引擎按实际分支判缺失 —— 判据粒度必须与引擎一致。

## 盲区与新鲜度（框架可信度的两个前置）

**盲区可见（US1026）。** 判据对「无事实」的语义是跳过（不能把缺事实判成缺产出），但跳过必须**可见**，
否则「事实文件里没这个函数」与「这个函数被完整覆盖且合规」在输出上完全同形。抽取器把抽不出的函数写进
`manifest.skipped[]`，落成 `ImplSkip` 事实，用 `report` 谓词逐条报成 Warning。

**新鲜度（US1027）。** `functions.facts.json` 是外部产物，必须能判「它对应的是不是当前代码」：
`manifest.root` + `manifest.sources[]`（相对路径 + `sha256(utf8) 前 16 位`）与磁盘重算比对，三项任一命中即报 error：

1. 已登记源文件内容哈希变了；
2. 事实登记的源文件已不存在；
3. 源码根下有 `*.cs` 不在事实里（新函数完全没被抽 ⇒ 判据对它瞎）。

文件发现口径两侧必须逐字一致（`*.cs`、排除 `obj/`、`bin/`），否则互相误报——这是整套契约最脆的一处。

## 豁免层（baseline，US1028/US1029）

没有这一层，框架只有「全开被欠账淹没」与「全关等于没门禁」两档，92 条 US1020 就是二值困境的产物。
开启方式：`USHARP_CONTRACT_BASELINE=<路径>`（与 `USHARP_IMPL_FACTS` 同一种显式开法），文件形如：

```json
{ "schemaVersion": 1, "waivers": [
  { "code": "US1023", "file": "task-delete.ushar", "line": 10, "factId": "entity_purge",
    "reason": "早退分支补产端口在排期", "expires": "2026-12-31" } ] }
```

三条纪律：① 必须带 `reason` 与 `expires`；② 匹配键 = `code + file/line/factId`（**不含 detail/actual**，
否则实现一改就换指纹）；③ **过期不抑制**（报 US1028，诊断照报）、**未命中要报**（US1029 Warning，
欠账已修好却挂着豁免 = 永久盲区）。

## 新增一类缺陷的代价

- 事实已覆盖 → 只加一行 `StaticRuleSpec.Of(...)`（数据）。
- 需要新算子 → 在 `StaticContractPredicates` 加一个 `EvaluateX` + `Kernel()` 注册（一处）。
- 需要新事实面 → 在 `StaticFactBuilder` 与抽取器各加一个来源（两处），并在 `StaticFactKind` 登记。

US1025 就是零新代码的例证：复用 ⑥ 的 `each`，只换来源（`Impl.declared` vs `Node.outports`）。

## 实测数据（2026-12-09）

- 抽取器覆盖：**67 个函数 / 172 条分支**，**盲区 67 项**（全部进 `manifest.skipped`，US1026 逐条可见）；21 个函数自述 `producedPorts`。
- 默认关（无 `USHARP_IMPL_FACTS`）：US1020=92、其余全 0，exit 1（92 为既有端口欠账，未修补）。
- 显式开：**US1023=9、US1026=67（Warning）、US1025=0、US1027=0（事实新鲜）、US1024=0**。
  US1023 分布：`task-delete.ushar:10` ×2、`graph-rebuild.ushar:11`、`task-provision.ushar:43` ×3、
  `signal-intake.ushar:60/68`、`transfer-key.ushar:11`（`xfer_read` 未装配分支不产 `payload_ref/payload_digest/status/revision`）。
- 豁免层实跑：抑制 1 条 task-delete → US1023 9→7；过期豁免 → US1028 报出且诊断不被抑制；未命中豁免 → US1029。
- 新鲜度实跑：改一个源文件后从 0 → 1 条 US1027（fixture 验证）。
- 回归套件 4 个全绿：`static-contract`、`static-contract-broken`、`static-contract-declared`、`regression`。

## 已知边界（未落地，不假装已覆盖）

1. **受限抽取**：只读语法树、不做绑定。`Fail(...)`/`Guard(...)`/`BuildResult(...)` 等工厂信封若最终返回变量（`IdentifierName`）或目标类型 `new(...)`，判为不可判并**拒绝输出该函数**（不输出 ≠ 判通过）。
2. **端点面**：`exists=tgt ⇒ 目标族有 /Endpoint` 仍缺「节点 → 族」声明边，无坐标可读。
3. **US1020 的 92 条**按「不打补丁」原则保留，属声明面欠账。
4. **P2**：20+ 个既有 `Usharp*Gate.cs` 尚未迁到规则数据化，当前新旧并行。
5. **哈希口径双写**：`sha256(utf8)[..16]` 在 `Usharp.Facts` 与 `Usharp.Semantics` 各实现一次（两工程无共享引用），
   两侧必须同步改，否则互报过期。
6. **豁免层只走环境变量**：未进 `UsharpValidator` 参数链，因此套件里没有它的自动化负样本（靠 fixture 手验）。
7. **US1026 是覆盖率而非缺陷**：67 条 Warning 反映抽取盲区，不等于 67 个代码缺陷。

## 复跑

```powershell
# 抽取（改实现代码后必须重抽，否则判据读旧事实）
dotnet run --project 'D:\Project\Main\Frame\Usharp\src\Usharp.Facts\Usharp.Facts.csproj' -v q -- `
  'D:\Project\Main\Projects\Plug\Agent\src' --out 'D:\Project\Main\Projects\Plug\Agent\Facts\functions.facts.json'

# 门禁（显式开实现面事实）
$env:USHARP_IMPL_FACTS='D:\Project\Main\Projects\Plug\Agent\Facts\functions.facts.json'
$env:USHARP_CONTRACT_BASELINE='D:\Project\Main\Projects\Plug\Agent\Facts\contract-baseline.json'   # 可选
dotnet run --project 'D:\Project\Main\Frame\Usharp\src\Usharp.Cli\Usharp.Cli.csproj' -v q -- build 'D:\Project\Main\Projects\Plug\Agent\Config'
Remove-Item Env:USHARP_IMPL_FACTS
Remove-Item Env:USHARP_CONTRACT_BASELINE
```

## 面可用性（surface availability，2026-12-09 追加）

**问题**：一个诊断码承担两种消费。US1023（实现面承诺未兑现）与 US1020（端口词表缺项）此前被同一根绳子捆住——`DeclarationCompileFacade` 只问"本域文档里有没有 error"，任意一条 red ⇒ 节点端口面 `Unavailable` ⇒ 13 个节点域全部不装配 ⇒ 150 条脚本一条都跑不了。

**做法**（不是分级降级，而是**归属**）：

- `Usharp.Semantics/Static/StaticSurfaceCatalog.cs`：面 Id → 该面独占的码集（`decl.node-port` = US1020/21/22；`decl.impl` = US1023/24/25/26/27；`decl.waiver` = US1028/29）。
- 归属规则保守优先：**显式登记的面优先，未登记的码一律归端口面**。语法/结构类错误（未知码）必须仍然能打死端口面，否则真坏声明会变成"不影响装配"的假绿。
- `DeclarationCompileRequest.Surface`：给定后，可用性只由「本面拥有的码」判定；与既有 `Scope`（文档子集）是**与**关系，两个过滤器各管一维。
- `NodePortDeclarationSource` 传 `Surface = decl.node-port`：实现面/豁免面的 error 不再把端口面判死。

**为何不是"把 error 降成 warning"**：降级改的是裁决，归属改的是**它是谁的问题**。实现面对不上是 `decl.impl` 的账，端口读不出来才是 `decl.node-port` 的账；两者混账时，准入只能选"一起死"或"一起过"。

**实测（2026-12-09）**：US1020 92→0 后，`FrameworkSegmentB` 不再报 `agent-loop.ushar 编译失败（错误数=22）`（那 22 条正是单文件路径的词表缺失放大）；13 个节点域仍 `parse-failed`——与 US1020 无关，现由 `AgentNodeSpec` 的 `DeclaredDomainCompiler.CompileDomain(profile=SingleFileWithKeyspace)` 决定，且日志只留 `reason=parse-failed`、丢掉 `error`/`compileReason` 字段（下一个要补的可见性缺口）。
