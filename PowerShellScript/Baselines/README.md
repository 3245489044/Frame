# Baselines\ —— 门禁基线（纯数据）

> 本目录 = 门禁的**基线/清册单源**；脚本内禁内联数值基线（守卫：`Operation\DSL\Meta\Check-GateBaselines.ps1`）。

## 命名与类型

| 项 | 约定 |
|---|---|
| 文件名 | `<Gate>.psd1`（与 `GateManifests.psd1` 的键同名；`Check-<Gate>.ps1` 用 `Import-GateBaseline -Name <Gate>` 装载） |
| 落点 | 根层（单域/未分域）或 `<Domain>\<Gate>.psd1`（`Domain` 取自 `GateManifests.psd1`，与 `directory-map.json` 的 `gateDomains` 同源）；装载按**名字索引**解析，消费方无需知路径 |
| 前缀 `_` | 非单件门禁基线（清册/登记表），如 `_inline-baselines.psd1` / `_generated-artifacts.psd1` / `_catalog.psd1`；**文件或任一路径段**以 `_` 开头即生效 |
| 格式 | `Import-PowerShellDataFile` 可读的纯数据（仅字面量/数组/哈希表；禁表达式、禁变量） |
| 每条基线 | **必带 `Origin`**，取值 `Derived` / `Debt` / `Verdict`（见下） |

## 分类模型（A1–A4；索引 = `_catalog.psd1`，守卫 = U12）

> 判据轴可以多，**目录轴必须少**：目录每多一维，落点推导与搬迁成本都倍增（«axioms:AX.BlastRadiusNonExemption» 只免权重、不免成本核算）。

| 轴 | 取值 | 是否进目录 | 判定载体（结构事实） |
|---|---|---|---|
| **A1 角色** | `Data`（单件基线）/ `Register`（清册/登记表）/ `Lib`（原语代码） | ✅（扩展名 + `_` 前缀，零迁移） | 扩展名 `.psd1`/`.psm1` + 文件名/路径段 `_` 前缀 |
| **A2 域** | `Agent` `Data` `Declarations` `Frame` `Meta` `Node` `Parsing` `Process` `Spec` `Usharp` `Build` | ✅（子目录 `<Domain>\`） | `GateManifests.psd1` 的 `Domain` 字段（单一生产者） |
| **A3 来源** | `Derived` / `Debt` / `Verdict` | ❌ 只登记（同一文件可混含多 Origin 行） | 事实行 `Origin` / `DueWhen` |
| **A4 形态** | `FactRow`（标量键）/ `Grid`（矩阵清单）/ `Table`（键→计数）/ `Registry`（异构登记表）/ `Flat`（未规整，债务）/ `Code` | ❌ 只登记（形态是校验策略，不是定位维度） | 文件内行键名与嵌套结构 |

**目录轴只落 A1/A2**：`Baselines\<Domain>\<Gate>.psd1`（数据）+ 根层 `*.psm1`（代码）+ 根层 `_*.psd1`（登记册）。A3/A4 不落目录——按 `Origin` 或形态分目录会让同一文件分裂、且销账即触发无意义 `git mv`。

**为什么 `.psm1` 不按域搬**：`GateBaseline.psm1` / `GateFileIndex.psm1` / `GateRuntime.psm1` / `ArtifactFreshness.psm1` / `VerifyScope.psm1` 的引用点合计 91 处（含 `Runtime\manifest.json` 与 `ps-function-index.json` 再生成），收益为目录纯净度、成本为全仓路径改写 ⇒ 判定为机制螺旋。

## 事实四分（Origin 的语义，禁混用）

| Origin | 含义 | 处置 | 示例 |
|---|---|---|---|
| `Derived` | 可由产物/声明机械复算 | **必须由生成器产出**；不得长期内联 | `_generated-artifacts.psd1` 登记的产物数、键族文法落点数 |
| `Debt` | 存量债务棘轮（人工登记，只减不增） | 保留人工，但**必带 `DueWhen`（销账条件）**；**禁由生成器重算** | `KeyAddressingBaselines`、`Check-SessionDuplication` 目标表 |
| `Verdict` | 裁决类（不可生成） | 只记裁决 + 重裁触发条件 | `PostureRequireFlowRequired`、U17 loc 分域 |

> ⚠️ `Debt` 一旦被生成器重算成"当前值"，棘轮即失真为恒绿（假绿）。这是 `Origin` 必须显式标注的原因（对齐 `ANTI-PROXY-SCOREBOARD`）。

## 棘轮登记规则（ratchet-registry-v1）

适用：`FileCounts` 形态的棘轮基线；当前**策略门** = `CF-W-03-ImplNoMutableConfigRef` / `CF-W-09-NoStaticMutableState`（清册 `ratchetPolicy.requireMetaGates`，与本文同步改）。

| # | 规则 | 判据落点 |
|---|---|---|
| R1 | 每条棘轮键在 `_pathkey-ledger.json` 必须是**对象**：`key` / `owner`（谁在还）/ `exitCondition`（什么时候减，一句话、可判定）/ `count`（登记时的基线值）。本轮新登的另记 `ratchetedIn` | `Test-PathKeyRatchetPolicy`（CF-T-02），缺任一字段 ⇒ exit 2 |
| R2 | **同一文件不得连续两轮以「登棘轮」处置**：当前基线值 > 清册 `count` ⇒ 必须给 `reductionPlan`（减量计划）或改判据，否则 exit 2 | 同上（`count` 是上轮快照，禁随基线同步上调） |
| R3 | 减量是默认出路：先修（命中归零）→ 从 `FileCounts` 删键并改 `Sum` → 登记 `WriteOffs`；棘轮只是存量债的**显式容器**，不是长期容器 | `Sum` 守恒 + `Test-PathKeyLedger`（删键未销账 ⇒ exit 2） |
| R4 | 完备性：扫描面的每个**命中项**必须在 `FileCounts` 或 `Exemptions` 里；未登记存量 ⇒ exit 2（守恒只验 Sum，看不见「作用域内命中从未登记」） | `Test-PathKeyCompleteness`（`Initialize-PathKeyGate -Hits`；自接线门 W-07/W-08 同判据） |
| R5 | 豁免不是免死金牌：`Exemptions` 条目必须带 `Reason`、键必须存活、不得与 `FileCounts` 双登记 | CF-T-02 |
| R6 | **基线真实性**：基线值 > 实测 ⇒ exit 2。文案固定为「基线高于实测：`key` 基线 N / 实测 M ⇒ 应销账或登记豁免」，**不得**与「新增散落点」混用一句（两者方向相反）。处置 = 把基线改到实测值（归零也保留键，防悄悄删键）并同步 `Sum`；**不得以 `Exemptions` 代替销账** | `Test-PathKeyInflation`（`Initialize-PathKeyGate` 内常驻；W-07/W-08/W-10/W-12 自接线） |

`Sum` 只保证「改计数时同步改了总和」，**不保证作用域里的东西都进了基线**——R4 才是那一维；`count` 只记登记当时的值，**下一轮不得因基线调高而跟着调高**，否则 R2 失效。

## 负向实验隔离规则（negative-experiment-isolation-v1）

适用：一切**故意改坏被跟踪文件**的负向实测（删键 / 调高计数 / 摘 `Reason` / 补假 `reductionPlan` 等）。与棘轮规则并列，违反本规则得到的实验结论**不得采信**。

| # | 规则 | 判据落点 |
|---|---|---|
| N1 | 默认在**临时副本**上跑：把被测基线/清册/脚本拷到 `%TEMP%\<实验名>\`（或用 `git worktree add <tmp> HEAD --detach` 取替身检出），在副本里改坏、在副本里跑。**不碰被跟踪文件** | 实验期间 `git status --porcelain` 不出现实验文件 |
| N2 | 只有判据依赖真实工作树、副本无法复现时才允许就地改。此时必须四步齐全：① 实验前记录 `git status --porcelain -- <path>` 原样 ② 备份原文件到 `%TEMP%` ③ 实验后恢复 ④ **断言**恢复后的 `git status --porcelain -- <path>` 与 ① **逐字相同**（该文件干净时即为空） | 断言命令的输出必须贴进实验记录；「我记得恢复了」不算 |
| N3 | 断言不通过 ⇒ **立即停止**：不跑下一项实验、不复验、不上报「已恢复」，只上报「就地改未恢复」+ 当前 diff | — |
| N4 | 就地改期间必须确认**无并行提交窗口**：实验前后各取一次 `git rev-parse --short HEAD`，不一致即说明实验值可能已被带走，本条实验结论作废并按 N3 上报 | 前后 HEAD 相同 |
| N5 | 恢复后仍要跑一次被测门（期望回到实验前的退出码）；只回滚不跑，等于只验证了文件字节、没验证判定 | 退出码与实验前一致 |

**事故记录（本规则的由来）**：2026-11-11 的 N3 负向实验把 `CF-W-09` 的 `SkinDecorator` 7→8、`Sum` 101→102 就地写入；恢复发生在「记忆里」而非被断言的动作，并行提交 `98654e71` 在窗口内把 8/102 带进 HEAD，而清册 `count` 仍为 7 ⇒ 任何从 HEAD 干净检出的人跑 `CF-T-02` 都是 **exit 2**（实测）。把「恢复」写成被验证的断言，就是为了让这类事故在实验当场失败，而不是在下一次干净检出时失败。

## 生成物哨兵与漂移判据

同目录 `_generated-artifacts.psd1` 登记「生成物 ↔ 生成器 ↔ 易变字段」。守卫
`Operation\DSL\Meta\Check-GeneratedArtifactsDrift.ps1`：① 产物存在 ② 哨兵在位 ③ 复算到 temp 逐字比对 ⇒ 漂移即红。

| 产物 | 生成器 | 易变字段 |
|---|---|---|
| `Frame\generated\ModulePaths.generated.props` | `Share\Solution\Generate-ModulePaths.ps1` | `生成时间:` 行 |
| `Frame\PowerShellScript\PScriptManager\Framework\ps-function-index.json` | `Build-FunctionIndex.ps1`（`-IndexOut`） | `builtAt` |
| `Frame\CsharpPrj\generated\ContractIndex.json` | `Share\Index\Build-ContractIndex.ps1`（`-Update`） | `builtAt` |

`Frame\CsharpPrj\Generate-CsharpBakeManifest.ps1` 不在本表：它是**烘焙就绪判定器**（写 manifest + stamp，`generatedUtc` 天然易变），新鲜度判据由 `BakeFramework` 件承担。

## 迁移进度（只减不增）

| 面 | 状态 |
|---|---|
| `Baselines\` 规范根（`<Domain>\<Gate>.psd1`；件数以文件系统为准，禁写死） | ✅ 单件基线按域落位（15 个域目录；`OrchestrationKernel` 死数据已删、`FixedSleepBaseline` 转登记册 `_fixed-sleep.psd1`）· 分类索引 `_catalog.psd1`（U12 双射，**批次 5 起随「并入 spec」计划退役**）· 装载按名字索引解析（消费方零路径耦合） |
| **遗留子根** `Modules\Node\Baselines\` | ✅ **已并入规范根并删除**（禁第二基线根；U8「退役名再入即红」强制） |
| 内联数值基线（`$*Baseline* = <n>` 形态） | ⚠️ **3 处 / 3 件**（2026-11-09 批次 5 实测；已登记 `_inline-baselines.psd1` 为 Debt，逐件外置后销账） |
| 事实行类型（`@{ Value; Origin; DueWhen }`） | ⏳ U9 已退役（批次 5）：其判的是单件基线载体，该载体由 `Gate\Spec\*.gate.psd1` 取代；存量裸值随迁移清掉 |
| `_inline-baselines.psd1` 清册 | ⚠️ 3 件 Debt 在册（2026-11-09 批次 5；每件带 DueWhen，只减不增） |
| **第二形态**：内联目标表（`<X> = <n>` 键值行） | ⏳ SR-1c：实测 **47 行 / 2 件**（`Check-SessionDuplication.ps1` 32 · `Check-ContentSingleSource.ps1` 15）+ `Check-AgentOrchestrationFlow.ps1` 的两张 `[ordered]@{}` 表（7 行）⇒ 待整体外置为 `<Gate>.psd1` |

## 判据清单（守卫 = `Check-GateBaselines.ps1`）

| # | 判据 | 拦什么 |
|---|---|---|
| U1 | 内联数值基线清点 | 脚本内出现 `$*Baseline* = <十进制>` |
| U2 | 在册性 | 内联基线未在 `_inline-baselines.psd1` 在册（拦新增；只减不增） |
| U3 | 条目类型 | `Origin` 非法（∉ Derived/Debt/Verdict）/ Debt·Verdict 缺 `DueWhen` |
| U4 | 正对照 | 基线文件数 0 或 K1 事实 < 7（判据无标的 ⇒ 假绿） |
| U5 | 负对照 | 合成样本未捕获 / 非赋值式样被误捕（正则被改坏） |
| U6 | 可见化（不拦） | 清册 `[待迁移]` / `[可销账]` 台账 |
| U7 | ~~接线一致性~~ | **已退役（批次 5）**：前提「消费脚本必为同名 `Check-<Gate>.ps1`」与 `_catalog.psd1` 的 `Consumer` 映射矛盾（合并门/策略文件被误判），实测 64 条全为误报；载体随 spec 迁移 |
| U8 | 命名唯一性 | 规范函数名定义数 > 1；**退役名再入**（`Import-NodeGateBaseline` / `Get-LegacyBaselinesRoots`） |
| U9 | ~~事实行类型强制~~ | **已退役（批次 5）**：判的是单件基线载体形态，该载体由 `Gate\Spec\*.gate.psd1` 取代 |
| U10 | 声明面路径存在性 | 声明面（`GateManifests` / `Baselines\*.psd1` / 本 README / 门禁脚本头注）引用的 `…\Baselines\<X>.psd1` 不存在 |
| U11 | ~~行形态唯一~~ | **已退役（批次 5）**：同 U9，随载体迁移 |
| U12 | ~~分类索引双射~~ | **已退役（批次 5）**：`_catalog.psd1` 本身在合并方案 §5 第 3 批删除清单内；索引保留为说明性文档，不再由机器判红 |

> 扫描面 = 「`Frame\PowerShellScript` 目录规约」 ∪ 「`GateManifests` 登记的 `Path` 所在目录」—— 后者覆盖 `Modules`/`Projects` 侧门禁（此前硬编码单根 ⇒ 覆盖漏洞）。

## 命名唯一性（U8，SR-1f/SR-2a 实测教训）

`Import-GateBaseline` **曾同名两实现**（本目录 `GateBaseline.psm1` 与 `Modules\Node\NodeGateCommon.ps1`，根不同）
⇒ 消费脚本运行时**绑到旧实现**（找遗留子根的 psd1 不存在）而抛错；
`ps-function-index.json` 早已把它记为「多属主」，但**无判据消费该记录**。

| 名 | 状态 | 守卫 |
|---|---|---|
| `Import-GateBaseline`（根 = `PowerShellScript\Baselines\`） | ✅ 唯一实现 = `Baselines\GateBaseline.psm1` | U8（定义数 > 1 即红） |
| `Get-BaselinesRoot` / `Get-BaselineFiles` / `Test-BaselineEntryTyped` / `Get-InlineBaselineRegex` | ✅ 同件唯一实现 | 同上 |
| `Import-NodeGateBaseline` / `Get-LegacyBaselinesRoots` | ❌ **已退役**（SR-2a 并根 ⇒ 禁第二基线根） | U8（定义数 > 0 即红） |

## 用法

```powershell
# 在门禁脚本内（**必须** Import-Module：.psm1 点源不带函数进调用方作用域）
Import-Module (Join-Path $PSScriptRoot '..\..\Baselines\GateBaseline.psm1') -Force
$b = Import-GateBaseline -Name KeyGrammar
$k2 = [int]$b.KeySlice.Value          # 事实行：Value + Origin + DueWhen

# 内联基线守卫（报告模式 / 严格模式；U1–U10）
& Frame\PowerShellScript\Operation\DSL\Meta\Check-GateBaselines.ps1
& Frame\PowerShellScript\Operation\DSL\Meta\Check-GateBaselines.ps1 -Check -ShowDetail

# 生成物漂移守卫
& Frame\PowerShellScript\Operation\DSL\Meta\Check-GeneratedArtifactsDrift.ps1 -Check
```

## 过程层治理基线（修复文档 G/H 批）

把框架自己的「单一生产者 + 单一可判定面 + 判据载体=结构事实」公理，从**代码**扩展到**过程**：

| 基线 | 守卫 | 语义 |
|---|---|---|
| `BatchScope.psd1` | `Operation\DSL\Process\Check-BatchScope.ps1` | 批次授权单路径（单源）+ 活动批允许面模式数下限；判据载体 = 实际改动文件集（`git status`，含子模块） |
| `VerifyProportionality.psd1` | `Operation\DSL\Process\Check-VerifyProportionality.ps1` | 验证/改动比上限（≤ 1.5）+ 比例复算样本数下限；消费 `Get-VerifyPlan` 的工程影响面映射 |

> 授权单本体 = `Docs\analysis\2026\10\10.5\2026-10-05-过程层缺陷结构治理.batches.json`（机器可读，单一生产者）。

