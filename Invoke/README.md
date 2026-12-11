# Frame\Invoke

统一调用入口层——薄转发，无业务逻辑。入口只组装参数（按名传参）并转发到唯一实现。

> **M5 收敛**：原 19 个逐件转发脚本 → **单一入口 `Invoke-Frame.ps1`（`-Action` 分发）** + 分发表 `entries.psd1`；
> 公共机制（目标解析 / 按名传参 / SpecCli 装配 / 退出码归一）下沉基础框架 `PowerShellScript\Modules\Dispatcher\`。
> 作者面（spec 链/用例/清点）经 `SpecSourceGen\Cli` 转发（loc 位置反转：机制下沉 `SpecSourceGen\Core\Authoring`）。

## 入口（单一入口 + `-Action`）

调用：`pwsh Frame\Invoke\Invoke-Frame.ps1 -Action <动作> [-参数…]`

| `-Action` | 转发到 | 用途 |
|---|---|---|
| `search-repo` | `PowerShellScript\Share\Search\Search-Repo.ps1` | 多仓检索（git grep） |
| `locate-batch` | `PowerShellScript\Share\Search\Locate-Batch.ps1` | 批量定位（**1 次遍历**：多符号 → 文件:行 表；未命中给 tried 清单 + 检索面自证） |
| `call-shell` | `PowerShellScript\Share\Shell\Invoke-CallShell.ps1` | 裸 shell 唯一合规形态（记账 + ShellDeny/编辑相位拒绝 + 子进程执行；拒绝 exit 3） |
| `test-jsonfiles` | `PowerShellScript\Share\Validate\Test-JsonFiles.ps1` | JSON 批量校验 |
| `invoke-regression` | `Environment\CentralTest\Invoke-CentralTest.ps1 -Action regression` | C# 回归一键跑 |
| `locate-test` | `Environment\CentralTest\Invoke-CentralTest.ps1 -Action locate-test` | 诊断相位 · 零运行定位（失败测试名/caseId → 唯一工程） |
| `locate-build` | `Environment\CentralTest\Invoke-CentralTest.ps1 -Action locate-build` | 诊断相位 · 零运行定位（改动文件 → 构建/测试清单） |
| `locate-port` | `Environment\CentralTest\Invoke-CentralTest.ps1 -Action locate-port` | 诊断相位 · 零运行定位（端口键 → 声明/实现/消费用例/工程） |
| `build` | `Projects\BuildFramework\Entry\Build.ps1`（`-Stage run`） | 构建单入口（验证面第一条；生效断言另由 `invoke-buildeffective` 复算） |
| `invoke-buildeffective` | `Projects\BuildFramework\Entry\Build-Effective.ps1` | 单一生效入口（构建→生效面上效→生效面断言；`-Assert` 复算断言） |
| `invoke-specgen` | `SpecSourceGen\Cli`（`gen`） | 作者面 · 生成（PS 可调用、产物落生成根、可清点；`-EmitManifest` 另出 `_manifest.json`） |
| `get-spec-chain` | `SpecSourceGen\Cli`（`chain-get`） | 作者面 · 只读（链/引用清单 + 内联载荷去重候选；**混装块按 `port` 子块签名**判定） |
| `new-spec-chain` | `SpecSourceGen\Cli`（`chain-new`） | 作者面 · 抽链（内联 invocation → `chain` + `use`；DryRun 缺省 + 三类自检） |
| `use-spec-chain` | `SpecSourceGen\Cli`（`chain-use`） | 作者面 · 切链（匹配用例的内联 → `use <链>`；DryRun 缺省 + 三类自检） |
| `set-spec-chain` | `SpecSourceGen\Cli`（`chain-set`） | 作者面 · 改链载荷（就地更新；幂等 + DryRun 缺省） |
| `remove-spec-chain` | `SpecSourceGen\Cli`（`chain-remove`） | 作者面 · 删链（引用守卫：仍有 use/and use 引用即拒绝；DryRun 缺省） |
| `foreach-speccase` | `SpecSourceGen\Cli`（`case-list`） | 作者面 · 只读遍历（用例选择器 + 调用形态标注） |
| `new-specchains` | `SpecSourceGen\Cli`（`chains-new`） | 作者面 · 批量抽链（DryRun 缺省 + `-Write` 落盘） |
| `test-specrefs` | `SpecSourceGen\Cli`（`refs`） | 作者面 · 引用完整性（悬空 use；只读 + `-Check`） |
| `get-specgenerated` | `SpecSourceGen\Cli`（`generated-list`） | 生成物清点（只读 `_manifest.json`；`-Verify` 复核 sha256） |
| `read-agentdb` | `PowerShellScript\Share\Data\Read-AgentDb.ps1` | 诊断面 · 只读检视 Agent 数据库（SQLite `agent.db` / LiteDB `graph.db`） |
| `task-consistency-audit` | `PowerShellScript\Share\Data\Get-TaskConsistencyAudit.ps1` | 诊断面 · 只读对账 `ur_tasks` 身份/状态多载体（TaskKeyAudit / TaskStateAudit；0 写 0 裁决） |

> 迁移映射：旧 `.\<X>.ps1 -P v` ⇔ 新 `.\Invoke-Frame.ps1 -Action <x> -P v`（`<x>` = 旧文件名小写连字符，如 `Locate-Port` → `locate-port`）。

## 混合部署检测（独立脚本 · 非 `-Action`）

`pwsh Frame\Invoke\Test-BuildCoherence.ps1 -Root <目录> [-Json]`

判断同一目录内的程序集是否来自同一次构建（检测「不同构建时刻混装 / 运行期被原地覆盖」）：

```powershell
pwsh Frame\Invoke\Test-BuildCoherence.ps1 -Root 'D:\Project\Main\Runtime'
pwsh Frame\Invoke\Test-BuildCoherence.ps1 -Root 'Frame\CsharpPrj\BuildOutput\Debug' -Fast -Json
```

- 判据载体 = `.build-identity.json`（`buildId` / 逐文件 `sha256` / `buildId` / `rosterSha256` / `manifest` 哈希），
  mtime 只作证据（`POST_BUILD_MUTATION`）与无身份时的聚类旁证。
- 红色（退出码 1）：`IDENTITY_MISSING`、`ROSTER_TAMPERED`、`MANIFEST_MISMATCH`、`ASSEMBLY_DRIFT`、
  `ASSEMBLY_MISSING`、`ASSEMBLY_UNLISTED`、`POST_BUILD_MUTATION`；`PROVENANCE_MIXED` 仅在 `-StrictSameBuild` 时红。
- 黄色（不改变退出码）：`IDENTITY_FOREIGN`（整体拷贝部署）、`PROVENANCE_MIXED`（增量继承）、
  `MTIME_MULTI_CLUSTER`、`BAKE_MANIFEST_STALE`、`SIBLING_COPY_DIVERGED`。
- 误报条件：整体拷贝 Runtime（root 不同）、正常增量发布（多 buildId）、仅改时间戳不改内容、用户自放第三方 dll、
  `-Fast` 只比大小（同大小替换漏报）。
- 身份写入方：`Distribution` 提交流程（Runtime）与 `Frame\CsharpPrj\Bake-CsharpPrj.ps1`（活构建目录，
  经 `Safety\New-BuildOutputIdentity.ps1`）；本脚本只读，不写盘、不构建。


## 用法

### 检索
```powershell
# 单 pattern，限定文件类型与仓
.\Search-Repo.ps1 -Pattern data-poll-cmd -PathSpec '*.cs' -Repo Frame

# 多 pattern（OR），只列文件
.\Search-Repo.ps1 -Pattern 'A,B' -List -Repo Frame,Projects
```
默认字面量匹配（免转义），分仓输出带汇总。

**默认面**（D9 修复后）：
- 默认 `PathSpec` = `*.cs, *.json, *.jsonc, *.md, *.ps1, *.psm1, *.ushar, *.specs`
- **默认仅检索已跟踪文件**；未跟踪文件须显式 `-Untracked`
- 无命中时返回空（`-FailOnEmpty` 时退出码 1）

### JSON 校验
```powershell
# 目录递归校验
.\Test-JsonFiles.ps1 -Path ..\PowerShellScript\Operation\DSL

# 单文件静默模式（只输出失败）
.\Test-JsonFiles.ps1 -Path appsettings.json -Quiet

# 归档校验批次（覆盖 _deprecated 目录）
.\Test-JsonFiles.ps1 -Path ..\..\Projects\Plug\Agent\Config\_deprecated -IncludeDeprecated
```
**默认排除面**（D10 修复后）：`BuildOutput|obj|bin|_deprecated|node_modules|backups|TestResults`；`-IncludeDeprecated` 时退役/归档 JSON（`_deprecated`）也纳入校验。

### 门禁（已废弃）
门禁层（`Invoke-GateCheck.ps1` + `Environment\CentralTest\Tools\Gate\**` + `Operation\DSL\**` 的 `Check-*.ps1` + `GateManifests.psd1`）已于 2026-12-11 随用户指令整体移除，**不提供入口、不得复活**。
验收结论只由 `build` + `invoke-regression` 给出；需要核对的结构约束一律走人工判据（口径见 `.clinerules\project.md`）。

### 回归
```powershell
# 局部测试（免授权）：定向声明式用例（R32）
.\Invoke-Frame.ps1 -Action invoke-regression -Case core.json-rule-engine.unknown-op.callback-logs

# 局部测试（免授权）：定向工程复跑（自由名 -Test 须与 -Project 同用，FD-14；别名形态如 keys/node 不需）
.\Invoke-Frame.ps1 -Action invoke-regression -Test keys,node -Project 'Keys\.Tests|Node\.Tests'

# 全量矩阵入口（-Matrix / -ThenFull）已删除：显式绑定即 throw；回归只能定向
.\Invoke-Frame.ps1 -Action invoke-regression -Test <别名> -Project <工程正则> -Case <caseId>
```
`-Parallel` 需 PowerShell 7+（PS 5.1 自动回退串行）。
**验证面纪律**：局部面（`-Test`/`-Project`/`-Case`）免授权；放大面（矩阵/无目标全扫/全部门禁）不再由公开开关请求
（放大面不可由参数请求；授权解析仅作历史来源诊断，未授权 fail-closed）。

### 定位（诊断相位 · 零运行）
```powershell
# 失败测试名 → 唯一工程（0 次试跑；诊断相位不产 pass/fail）
.\Invoke-Frame.ps1 -Action locate-test -Name ConversationPipelineTests

# 声明式 caseId / suiteId 显示名
.\Invoke-Frame.ps1 -Action locate-test -Name 'signal-workflow-runner.run-round-async-without-spec-leaves-nodes-empty'
```
索引源（唯一真源，不试跑）：`.specs` 的 `case <caseId>` 行 + `TestTargets.psd1` 别名表 + 各测试工程源码的 `class/record` 声明。
未命中判 `undetermined`（≠「不存在」）。禁逐工程试跑定位（R1）。

### 定位（构建 / 测试落点 · 诊断相位 · 零运行）
```powershell
# 改动文件 → 需构建工程 / 需跑测试工程（0 试跑）
.\Invoke-Frame.ps1 -Action locate-build -Changed 'Frame\CsharpPrj\Share\X.cs','Environment\CentralTest\AgentTest\Agent.Core.Tests\A.cs'

# 冻结清单 / JSON（只读计划）
.\Invoke-Frame.ps1 -Action locate-build -Changed 'Frame\PowerShellScript\Operation\DSL\Process\New-ProcessBatch.ps1' -Json
```
分类面 = 仓库相对路径前缀（结构事实）；未命中判 `Unmapped`（fail-loud，≠「全部」，禁静默全量）。禁 `dotnet build` 全量烘 / 逐工程试探（G6）。

### 作者面（链清单 · 只读 · 诊断相位）
```powershell
# 链/引用清单 + 内联载荷去重候选（供 D4′ 抽链前定标；零写盘）
.\Invoke-Frame.ps1 -Action get-spec-chain -Explain

# 自检（正/负对照，防解析器空转）
.\Invoke-Frame.ps1 -Action get-spec-chain -Check

# 清单 JSON 出口（显式才写盘）
.\Invoke-Frame.ps1 -Action get-spec-chain -Out 'Environment\CentralTest\BuildOutput\Debug\specchain.json'
```
只读 / 幂等 / 零写盘；不产 pass/fail，**不作放行依据**。写侧（`New-/Use-/Set-SpecChain`）另批。

```powershell
# 抽链（内联 invocation → chain + use；DryRun）
.\Invoke-Frame.ps1 -Action new-spec-chain -Suite 'Environment\...\x.specs' -Name probe

# 切链（把匹配用例切到既有链）
.\Invoke-Frame.ps1 -Action use-spec-chain -Suite 'Environment\...\x.specs' -Chain probe

# 改链载荷（就地更新）
.\Invoke-Frame.ps1 -Action set-spec-chain -Suite 'Environment\...\x.specs' -Chain probe -From case-a

# 只读遍历（用例选择器 + 形态标注）
.\Invoke-Frame.ps1 -Action foreach-speccase -Shape inline
```
写侧工具缺省 `-DryRun`（零写盘），`-Write` 落盘；均带「未改写 / 悬空 / 空产物」三类结构自检。

### 验证（两条命令）
```powershell
# ① 构建单入口（默认只覆盖改动面）
.\Invoke-Frame.ps1 -Action build -Stage run -Changed 'Frame\CsharpPrj\Share\X.cs'

# ② 定向回归（对齐证据行 + 目标用例）
.\Invoke-Frame.ps1 -Action invoke-regression -Changed 'Frame\CsharpPrj\Share\X.cs'

# 生效断言（不占验证判定账）
.\Invoke-Frame.ps1 -Action invoke-buildeffective -Assert

# 全量面（测试矩阵）⇒ 默认禁止，须持授权
.\Invoke-Frame.ps1 -Action invoke-regression -TestSet full -GrantFile 'BuildOutput\Debug\verify-grant.json'
```
验证面 = `build` + `invoke-regression`（`% VERIFY_FACE_ENTRIES`，`.clinerules\project.md` §1.10）；门禁阶段已于 2026-12-11 整体废弃，不存在第三条「唯一验证命令」。
原生 `dotnet build`/`dotnet test` 直呼 ⇒ 绕开入口与账本（`ANTI-MULTI-RUN-VERIFY`）。
**验证面裁决（权威 `% VERIFY_FULL_RUN_AUTH_REQUIRED`）**：局部面（映射出的定向测试工程）免授权直跑；
全量面（`-TestSet` 显式请求 / 计划回落全矩阵）**默认禁止**——显式请求未授权即阻断，计划隐式回落先**局部优先**。

### 验证自证对齐（源码指纹 = 产物指纹）
`Invoke-Frame.ps1 -Action invoke-regression` 会在验证前打印 `[ALIGN]` 证据行，并前置断言「源码内容指纹 = 产物(dll)内容指纹」：
- `state=aligned`：产物与源码对齐；
- `state=unverified`：首次运行（建立基线）；
- `state=unaligned`：**产品源码已变但未重烘** ⇒ fail-fast 红「未对齐」（**不出「测试失败」**），修法 `dotnet build Frame\CsharpPrj\MainProj.sln`。
可用 `Invoke-Frame.ps1 -Action run -SkipAlignmentCheck`（或 `CentralTest\Invoke-CentralTest.ps1 -Action run -SkipAlignmentCheck`）跳过（仅在确认对齐由外部保证时）。

### 生效（单一生效入口）
```powershell
# 构建 → 生效面上效 → 生效面断言（dev 就地即生效；locked 产代 gen-<n> + 切 current）
.\Invoke-Frame.ps1 -Action invoke-buildeffective

# 仅复算断言（不构建；未对齐 ⇒ 退出码 1）—— EffectiveFaceAssertion 的机械复算命令
.\Invoke-Frame.ps1 -Action invoke-buildeffective -Assert
```
`Invoke-Frame.ps1 -Action invoke-buildeffective` = `BUILD_EFFECTIVE_SINGLE_ENTRY`（`.clinerules\project.md` §1.10）；转发到 `Projects\BuildFramework\Build-Effective.ps1`，内部串 `Build-Product.ps1 -All`（[locked] `Build-AgentGeneration.ps1`）→ `Check-EffectiveFace.ps1`。
完成判据 = **生效面已对齐**（结构事实 = 内容指纹），非「我编译了」（「编译成功」≠「生效」，判 `ANTI-COMPILE-NOT-EFFECTIVE`）。

## 分发增量计划（Build-Distribution）

分发构建不在 `Invoke-Frame` 动作表内，根入口是仓库根的 `Build-Distribution.bat`；其只读计划入口为：

```bat
Build-Distribution.bat plan -ChangedFromGit -Json
Build-Distribution.bat plan -Changed "Projects\Plug\Agent\src\Agent.Core\X.cs" -Json
```

计划零运行、零写盘，输出 `buildTargetIds / stages / plugins / unmapped`；`unmapped` 非空时退出码 1（fail-loud，禁静默全量）。

## 结构

```
Frame/Invoke/             ← 入口（本目录，仅转发）
  ├─ Invoke-Frame.ps1     ← 单一入口（-Action 分发）
  ├─ entries.psd1         ← 分发表（动作：Kind/Target/Verb/Renames/Always/Fixed/Options；无手写 Map）
  ├─ Test-BuildCoherence.ps1 ← 混合部署检测（独立只读诊断，非 -Action；实现原语在 BuildFramework\Foundation）
  └─ README.md
Frame/PowerShellScript/   ← 主体实现
  ├─ Modules/             ← .psm1 可复用模块
  │   └─ Dispatcher/      ← 入口转发通用机制（目标解析/按名传参/SpecCli 装配/退出码归一）
  ├─ PScriptManager/Framework/ ← owner 索引加载器（ps-function-index.json 编译表）
  ├─ Share/Search/        ← SR-2
  ├─ Share/Validate/      ← VE-1
  ├─ Share/Data/          ← Read-AgentDb（诊断面只读检视 agent.db / graph.db）
  └─ Operation/DSL/       ← VE-3 + 过程工具（Tooling/Process/Registry；门禁检查器已移除）
Environment/CentralTest/  ← VE-2（薄转发到 Run-CSharpTests）
  ├─ Invoke-CentralTest.ps1 ← A 层单一实现入口（-Action 分发）
  └─ Internal/            ← A 层实现件（原根目录 8 脚本）+ entries.psd1 + Import-FrameModules.ps1
```

**前置依赖**：`PScriptManager\Framework\ps-function-index.json`（owner 函数索引编译表）。缺失时加载器自动调用 `Build-FunctionIndex.ps1` 自举生成（D3 修复）；自举失败则以固定码退出并打印可复制的修复命令。

## 约束

- 入口只转发，不含业务逻辑；**参数一律哈希表 splatting（按名传参）**，禁止数组 splatting 传开关
- **退出码**：
  | 码 | 语义 |
  |---|---|
  | 0 | 通过 |
  | 1 | 失败（校验/断言未通过） |
  | 2 | 异常/依赖缺失（目标抛错或未显式 exit；入口统一 try/catch 归一） |
- 零静默失败（零匹配/路径不存在均显式报错；子脚本必 `exit`）
- 回归入口不出现 `dotnet test` / `dotnet build`（全部转发到 `CentralTest\Internal\Run-CSharpTests.ps1`）

## 守卫（门禁层已移除，以下为人工核对口径）

2026-12-11 门禁层整体废弃后，`Check-InvokeEntrypoints.ps1` / `Check-VerifySingleShot.ps1` / `Check-BatchScope.ps1` / `Check-VerifyProportionality.ps1` 均不存在，下列约束改由**提交前人工核对**：

① 入口不得出现数组 splatting 传开关；② 每入口含 `try` + `catch` + 确定 `exit`；③ `entries.psd1` 中 `Kind='Ps'` 的分发目标存在；④ `Frame\Invoke\*.ps1` 禁原生 `dotnet test/build`；⑤ 实际改动文件集 ⊆ 活动批 `allowSet`（授权单 `Docs\analysis\2026\10\10.5\2026-10-05-过程层缺陷结构治理.batches.json`）。

运行面纪律（相位白名单 + `[批次声明]`）由 `project.md` §1.10 承担；`Baselines\CallGovernance.psd1` + `CallGovernor.psm1` 仍在运行期记账并按原因码拒绝，属治理而非门禁脚本。

