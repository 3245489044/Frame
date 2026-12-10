# UI 运行期门禁 —— 彻底删除方案

> **定位**：`Check-UiRuntimeContract.ps1`（`Frame\PowerShellScript\Modules\Ui\`，7909 B，**untracked**）在门禁体系中是**孤件**：
> 门禁发现机制为「`Gate\Spec\*.gate.psd1` + `GateManifests.psd1`」双源（`GateManifest.psm1:30-32` 自描述重扫），
> 而该件在两处**均无登记**；`.clinerules`、`Environment\CentralTest\Tools\Gate\Spec\_index.json`、`gate-inventory.json` 全部 0 命中。
> 本方案给出**彻底删除**的落点清册、依赖序、验证判据与回滚路径。
>
> **删除边界（默认档 2）**：
> - 档 1：仅删物理件（脚本 + 空目录）。
> - **档 2（默认）**：档 1 + 清除文档内全部门禁语义（C 编号、Check-* 名称、"门禁"措辞）。
> - 档 3：档 2 + 回滚运行期重构（`UiTimeouts.cs` / `OutcomeMapping.cs` / `UiSettlement.cs` + 13 个 M 文件）——**不在本方案内**，须与并行执行者协调，且会破坏编译（`TimingDefaults.cs` 已引用 `UiTimeouts`）。
>
> **不在本方案内**：既有门禁（`Check-CallGovernance.ps1`、`Check-DimensionReduction.ps1` 等）一律不动。

---

## §0 已核实的事实（删除前基线）

| 判据 | 结果 | 复算命令 |
|---|---|---|
| 物理件数量 | **1**（`Check-UiRuntimeContract.ps1`） | `Get-ChildItem Frame\PowerShellScript\Modules\Ui -Recurse -File` |
| 所在目录内容 | 仅此 1 件（删后为空目录） | 同上 |
| git 跟踪状态 | `?? PowerShellScript/Modules/Ui/`（**未跟踪**） | `git -C Frame status --short` |
| `GateManifests.psd1` 登记 | **无** | `search-repo -Pattern 'UiRuntimeContract' -Repo Frame -Untracked -List` → 仅脚本自身 + 文档 |
| `Gate\Spec\*.gate.psd1` 登记 | **无** | `search-repo -Pattern 'UiRuntimeContract' -Repo Environment -Untracked -List` → **0** |
| `_index.json` / `gate-inventory.json` | **无** | 同上（Environment 0 命中，正对照 3578） |
| `.clinerules` 引用 | **无** | `search-repo -Pattern 'UiRuntimeContract' -Repo '.clinerules' -List` → **0** |
| `known-gate-violations.json` / `_generated-artifacts.psd1` | **无**（未命中任一模式） | 同 Frame 检索结果 |
| `ps-function-index.json` 收录 | **无**（Frame 检索未命中该文件） | 同 Frame 检索结果 |
| 创建时间 | `2026/12/11 2:53:36`（非本会话产物） | `Get-Item ... \| Select CreationTime` |

> 结论：删除该件**不会**改变任何门禁件数、不会产生悬空登记、不会触发"孤儿条目"（因为它从未进入任何册）。

---

## §1 删除落点清册（穷举）

### 1.1 必须删除（档 2）

| # | 类型 | 落点 | 判据 |
|---|---|---|---|
| D1 | 文件 | `Frame\PowerShellScript\Modules\Ui\Check-UiRuntimeContract.ps1` | 删除后 `Test-Path` = False |
| D2 | 目录 | `Frame\PowerShellScript\Modules\Ui\` | 删除后 `Test-Path` = False（空目录不得残留） |
| D3 | 文档段落 | `Frame\CsharpPrj\Operation\FrontEndDriven\doc\UI运行期收拢-超时等待所有权与出口单源-重构施工单.md` §3.1 注释 `（判据见 §6.1 C1）` | 删除后该文件 `UiRuntimeContract` 命中 = 0 |
| D4 | 文档章节 | 同文件 `§6.1 判据清单（C1–C6 + "阻断"列）` | 整节删除，`C1`…`C6` 编号消失 |
| D5 | 文档措辞 | 同文件 `§8` 里程碑表 `C1/C2/C3 通过` / `判据 C4/C6 通过` | 改为「运行期计数=0」，不引用 C 编号 |
| D6 | 文档措辞 | 同文件 `§0.1` 表格末列出现的 `search-repo` 复算（**保留**，它不含门禁语义） | 不改 |

> D3–D5 的执行方式：**只删"门禁/C 编号/脚本名"语义**，保留该文件其余内容（诊断、架构、U1–U8 施工项、附录 A/C）。
> 保留 §6.2「运行期判据（计数必须为 0）」与 §6.3「与既有门禁的关系」——它们是**观察/影响面说明**，不是本次新增的门禁件。

### 1.2 可删除（运行数据，非真源）

| # | 落点 | 说明 |
|---|---|---|
| O1 | `Data\Tests\call-ledger\del-ui-1..4.json` | 本次诊断产生的调用账本（工具自动写），不参与仓库真源；保留亦无副作用 |
| O2 | `Data\Logs\artifacts\20261211\no-trace\*-surface.refresh.failed.card.log` 等 | 缺陷取证产物，**建议保留**（附录 A 的 cite 依赖它们） |

### 1.3 明确不删除（防误删）

| 落点 | 为什么不删 |
|---|---|
| `CsharpPrj\Modules\Foundations\Threading\Time\UiTimeouts.cs` | 运行期超时单源（**不是门禁**）；`TimingDefaults.cs` 已引用，删则编译失败 |
| `CsharpPrj\Modules\Foundations\Threading\Wait\OutcomeMapping.cs` | 结局映射（运行期） |
| `CsharpPrj\Modules\Foundations\Threading\Wait\UiSettlement.cs` | 弃置守卫（运行期） |
| 13 个 `M` 状态 `.cs`（`TimingDefaults` / `CommandCoordinator` / `CommandSystems` / `InitCommandExecutor` / `ScopeLifecycleAdapter` / `LayoutSystem` / `LoopbackProbe` / `UiThreadMarshaler` / `SurfaceCardDelivery` / `SurfaceCardFaceCache` 等） | 运行期重构产物，非门禁 |
| `GateManifests.psd1` / `Gate\Spec\` / `GateRegistry.psd1` / `_index.json` / `gate-inventory.json` | 既有门禁体系，且**从未收录**该件（无可删条目） |
| 既有 `Check-*.ps1` | 与本件无关 |
| `TypeScriptPrj\...\stream.ts` 等 | 与 UI 无关的并行改动 |

---

## §2 删除步骤（依赖序，不可交换）

```text
S1 冻结（可选，防文件占用）
   └ 确认无在途构建/门禁进程（构建门租约空闲）；否则删除会被占用但不会损坏其他件

S2 备份（可选，符合 project.md §2 的 _deprecated 规范）
   └ Copy-Item Check-UiRuntimeContract.ps1 → Frame\PowerShellScript\_deprecated\Ui\
      （若要求"彻底"，跳过 S2；跳过即无回滚点）

S3 删文件（D1）
   └ Remove-Item -LiteralPath '...\Modules\Ui\Check-UiRuntimeContract.ps1' -WhatIf → 确认 → 去 -WhatIf

S4 删目录（D2）
   └ Remove-Item -LiteralPath '...\Modules\Ui' -Recurse -Force -WhatIf → 确认 → 去 -WhatIf
      （前置：目录内文件数 = 0，见 §3 V4）

S5 改文档（D3–D5）
   └ 逐段删除门禁语义；不改其余内容

S6 索引重建（条件触发）
   └ 仅当 `ps-function-index.json` 命中该脚本函数时执行 Build-FunctionIndex.ps1
      （本次实测未命中 ⇒ 跳过，禁无谓重建）

S7 验证（§3 全绿）
```

> **禁止**：为"让门禁消失"去修改 `GateManifests.psd1` / `Gate\Spec\*.gate.psd1`（本无条目，改了反而制造漂移）；
> **禁止**：删除 `UiTimeouts.cs` 等运行期文件来"配套清理"（会把 UI-1 的修复一起删掉）。

---

## §3 验证判据（删除后必须全绿）

| # | 判据 | 期望 | 复算命令 |
|---|---|---|---|
| V1 | Frame 内无该门禁任何引用 | **0** | `Invoke-Frame.ps1 -Action search-repo -Pattern 'UiRuntimeContract' -Repo Frame -Untracked -List` |
| V2 | Environment 门禁索引无该件 | **0** | 同命令 `-Repo Environment -Untracked`（正对照须 >0，否则判 undetermined） |
| V3 | 规则库无引用 | **0** | 同命令 `-Repo '.clinerules'` |
| V4 | 物理目录不存在 | **False** | `Test-Path -LiteralPath 'Frame\PowerShellScript\Modules\Ui'` |
| V5 | 工作区不再出现该未跟踪目录 | 无该行 | `git -C Frame status --short` |
| V6 | 文档内无门禁标识 | **0** | 对施工单执行：`Select-String -Pattern 'Check-UiRuntimeContract','C1 超时单源','C2 层级','C3 结局','C4 布局','C5 弃置','C6 质量'` → 计数 0 |
| V7 | 既有门禁不受影响 | 件数与改前一致、全绿 | `Invoke-Frame.ps1 -Action invoke-gatecheck -Only <改动无关的既有件>` |
| V8 | 编译不受影响 | 成功 | `Invoke-Frame.ps1 -Action invoke-verify -Changed <本批改动>`（验证相位唯一命令） |

> V6 口径说明：「门禁」一词在 §6.3「与既有门禁的关系」中**允许保留**（讲既有体系影响面）；V6 只禁**本次新增件的标识**（脚本名 + C 编号标题）。
> 任一判据为 `⊥`（不可判定）时，不得声明"已删除"，只能声明"未检出"。

---

## §4 风险与回滚

| 风险 | 触发条件 | 处置 |
|---|---|---|
| R1 复生 | 并行执行者再次生成同名脚本 | 删除后按 V1 复算；若复现，先确认来源会话，再决定"再删"或"改为不落地" |
| R2 误删运行期件 | 把 `UiTimeouts.cs` / `UiSettlement.cs` 当作"门禁配套"删除 | §1.3 白名单；删前必须过 V8（编译） |
| R3 备份被重新发现 | 备份放 `_deprecated` 且被目录扫描 | `_deprecated` 在既有排除面内（`Test-JsonFiles` 默认排除）；门禁聚合为清单/spec 驱动，不扫目录 ⇒ 低风险 |
| R4 文件占用 | VS Code / 杀软持有句柄 | 关闭对应窗口后重试；不建议强删进程 |
| R5 文档删过头 | 连 §6.2 运行期判据一起删 | §6.2 是"计数=0"的观察判据，保留；只删 C1–C6 与脚本名 |

**回滚**（仅当执行了 S2 备份）：

| 步骤 | 动作 |
|---|---|
| RB1 | 从 `Frame\PowerShellScript\_deprecated\Ui\Check-UiRuntimeContract.ps1` 复制回 `Modules\Ui\` |
| RB2 | 若已执行 S6 索引重建，重跑 `Build-FunctionIndex.ps1` |
| RB3 | 文档 D3–D5 按原文恢复（原文见本方案 §1.1 描述） |

> 未执行 S2（彻底删除）时，**无回滚点**——这是"彻底"的代价，须在动手前确认。

---

## §5 与并行执行者的协调（前置条件）

删除前必须回答一个问题：**`Modules\Ui\` 与 3 个运行期新文件是谁建的？**

| 产物 | 归属 | 与门禁的关系 |
|---|---|---|
| `Check-UiRuntimeContract.ps1` | 未确认（非本会话） | **删除对象** |
| `UiTimeouts.cs` / `OutcomeMapping.cs` / `UiSettlement.cs` | 未确认（非本会话） | 仅被门禁脚本**引用**；删门禁不需删它们 |
| 13 个 `M` 文件 | 未确认（非本会话） | 无关 |

- 若并行执行者仍在运行：先停止（否则 R1 必然发生）。
- 若并行执行者计划"门禁 + 重构一起提交"：删门禁后需同步告知，避免它再次落地。
- 本方案**不处理**档 3（回滚重构）；若需要，另立一单，且必须先解耦 `TimingDefaults.cs → UiTimeouts` 的引用。

---

## §6 执行清单（照此勾选）

```text
[ ] 0. 确认并行执行者已停止（§5）
[ ] 1. 记录基线：V1–V5 的当前值（应分别为 2 / 0 / 0 / True / 有该行）
[ ] 2. （可选）S2 备份到 _deprecated
[ ] 3. S3 删文件（先 -WhatIf）
[ ] 4. S4 删目录（先确认目录内为空）
[ ] 5. S5 改文档：删 §3.1 括号、删 §6.1 整节、改 §8 两处措辞
[ ] 6. S6 索引重建（默认跳过；仅命中时执行）
[ ] 7. V1–V8 全绿
[ ] 8. 回报：删除清单 + 判据实测值 + 是否存在复生风险
```

> 完成判据 = V1–V6 全绿 **且** V7/V8 不红；仅"我删了文件"不构成完成（`ANTI-NARRATIVE-COMPLETION`）。

---

## 附录：本方案的复算证据（删除前实测）

| 项 | 值 |
|---|---|
| `Check-UiRuntimeContract.ps1` | 7909 B，CreationTime `2026/12/11 2:53:36`，LastWrite `2:53:39` |
| `Modules\Ui` 目录文件数 | 1 |
| git 状态 | `?? PowerShellScript/Modules/Ui/` |
| Frame 命中 | 24 文件（其中 `UiRuntimeContract` 仅 2：脚本自身、施工单） |
| Environment 命中 | **0**（正对照 3578） |
| `.clinerules` 命中 | **0**（正对照 3） |
| GateManifests / Gate\Spec / known-violations / _generated-artifacts / ps-function-index | 均未命中 |


