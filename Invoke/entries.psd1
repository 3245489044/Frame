@{
    # ===== Frame\Invoke 单一入口分发表（纯数据，单源）=====
    # 消费方 = Frame\Invoke\Invoke-Frame.ps1（经 Modules\Dispatcher 的 Import-DispatchTable/Get-DispatchEntry）。
    # 收敛前 19 个 *.ps1 薄转发件 → 本表集中声明（含诊断面 read-agentdb / state-root-audit /
    # task-consistency-audit / watch-observe）。
    # （结构事实；守卫 Check-InvokeEntrypoints 判据⑤ 校验 Target 存在性）。
    #
    # 表项字段：
    #   Kind    : Ps（转发到 PowerShell 脚本） | SpecCli（转发到 SpecSourceGen.Cli）
    #   Target  : Ps 目标路径（相对 Frame\Invoke）
    #   Verb    : SpecCli 子命令（gen / chain-get / …）
    #   Renames : 入口形参名 → 目标形参名（仅命名不同的少数项；目标名须存在于目标 param）
    #             —— 参数契约单源 = 目标脚本 param（Dispatcher.Get-DispatchParamMap 反射派生），
    #             本表禁再写 Map（ANTI-DUAL-COMPOSITION：双写必漂移）。
    #   Always  : 未显式绑定也下发（取入口默认值）的形参名
    #   Fixed   : 常量目标形参（如转发到「单一入口 + -Action」形态）
    #   Options : SpecCli 选项表 @{ Param; Token; Always?; Switch?; Repeat? }
    #
    # 依赖方向（硬约束）：Frame\Invoke 只转发，不含业务逻辑；本表须为纯数据（Import-PowerShellDataFile）。
    Schema  = 'frame-invoke-v1'
    Entries = @{

        # ---------- 检索 / 校验 ----------
        'search-repo' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Search\Search-Repo.ps1'
            Always = @('Pattern')
        }
        # 批量定位（机制 1「疏」）：一次 git grep 遍历返回 符号 → 文件:行 表。
        # 替代逐符号 Get-ChildItem -Recurse（ANTI-SHELL-LOCATE）。
        'locate-batch' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Search\Locate-Batch.ps1'
            Always = @('Symbols')
        }
        # 裸 shell 唯一合规形态（机制 2「堵」）：记账 + 命令串拒绝 + 子进程执行。
        'call-shell' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Shell\Invoke-CallShell.ps1'
            Always = @('Command')
        }
        'test-jsonfiles' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Validate\Test-JsonFiles.ps1'
            Always = @('Path')
        }

        # ---------- 诊断 / 数据检视 ----------
        'locate-failure' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Operation\DSL\Tooling\Locate-Failure.ps1'
        }
        'read-agentdb' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Data\Read-AgentDb.ps1'
        }
        'state-root-audit' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Data\Get-StateRootAudit.ps1'
        }
        'task-consistency-audit' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Data\Get-TaskConsistencyAudit.ps1'
        }
        'graph-doctor' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Data\Invoke-GraphDoctor.ps1'
        }
        'graph-archive-legacy' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Data\Invoke-GraphArchiveLegacyDb.ps1'
        }
        'graph-key-normalize' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Data\Invoke-GraphKeyNormalize.ps1'
        }
        'edge-stamp-repair' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Data\Invoke-EdgeStampRepair.ps1'
        }
        'graph-rebuild' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Data\Invoke-GraphRebuild.ps1'
        }
        'watch-observe' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Observe\Watch-AgentObserve.ps1'
        }

        # ---------- 门禁 ----------
        'invoke-gatecheck' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Operation\DSL\Tooling\Invoke-GateCheck.ps1'
        }

        # ---------- 引用对账（scan 只读 / apply 受控写 / manual 人工项）----------
        # 参数契约：目标脚本 -ConfigRoot 由本入口的 -Config 重命名提供；-DataRefMode/-AutoRegister/-Manual/-DryRun/-ShowDetail 同名直传。
        'invoke-dataref' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\DataRef\Invoke-DataRef.ps1'
            Renames = @{ Config = 'ConfigRoot' }
        }

        # ---------- KeySpace 组合动作（P4：只编排，不复制判据） ----------
        # keyspace-check：一次调用覆盖 KeySpace 域全部门禁；-Json/-EmitActual 时直接聚合 actual 表。
        'keyspace-check' = @{
            Kind    = 'Ps'
            Target  = '..\PowerShellScript\Operation\DSL\KeySpace\Invoke-KeySpaceCheck.ps1'
            Renames = @{ OnlyPath = 'Only' }
        }
        # keyspace-verify：改键面文件后一次验证；计划缺 KeySpace 门禁即显式列缺口（fail-loud）。
        'keyspace-verify' = @{
            Kind   = 'Ps'
            Target = '..\PowerShellScript\Operation\DSL\KeySpace\Invoke-KeySpaceVerify.ps1'
            Always = @('Changed')
        }

        # ---------- 验证 / 回归 / 定位（转发到 CentralTest 单一实现入口）----------
        # ContractTable：目标本身是分发器 ⇒ 契约取「被转发动作的最终实现件」param
        #   （否则接受分发器全参面 ⇒ 多参数静默忽略，等于放宽 arg-contract）。
        'invoke-verify' = @{
            Kind = 'Ps'
            Target = '..\..\Environment\CentralTest\Invoke-CentralTest.ps1'
            ContractTable = 'Internal\entries.psd1'
            Fixed = @{ Action = 'verify' }
        }
        'invoke-regression' = @{
            Kind = 'Ps'
            Target = '..\..\Environment\CentralTest\Invoke-CentralTest.ps1'
            ContractTable = 'Internal\entries.psd1'
            # 全量矩阵入口已删除：只保留定向面（-Test / -Project / -Case）。
            Fixed = @{ Action = 'regression' }
        }
        'locate-test' = @{
            Kind = 'Ps'
            Target = '..\..\Environment\CentralTest\Invoke-CentralTest.ps1'
            ContractTable = 'Internal\entries.psd1'
            Always = @('Name')
            Fixed = @{ Action = 'locate-test' }
        }
        'locate-build' = @{
            Kind = 'Ps'
            Target = '..\..\Environment\CentralTest\Invoke-CentralTest.ps1'
            ContractTable = 'Internal\entries.psd1'
            Always = @('Changed')
            Fixed = @{ Action = 'locate-build' }
        }
        'locate-port' = @{
            Kind = 'Ps'
            Target = '..\..\Environment\CentralTest\Invoke-CentralTest.ps1'
            ContractTable = 'Internal\entries.psd1'
            Fixed = @{ Action = 'locate-port' }
        }

        # ---------- 启动（唯一入口：契约驱动执行体）----------
        'launch' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Launch\Invoke-LaunchEntry.ps1'
            Renames = @{ EntryId = 'Entry' }
        }
        'invoke-launch-selftest' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Launch\Invoke-LaunchSelfTest.ps1'
        }
        'launch-smoke' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Share\Launch\Invoke-LaunchSmoke.ps1'
        }

        # ---------- LlmGate（LLM API 观测与拦截） ----------
        'llm-gate' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Operation\LlmGate\Start-LlmGate.ps1'
        }

        # ---------- 生效 ----------
        'invoke-buildeffective' = @{
            Kind = 'Ps'
            Target = '..\..\Projects\BuildFramework\Entry\Build-Effective.ps1'
        }

        # ---------- 构建单入口（B7：阶段语义收敛；执行体仍是 Plan\Invoke-BuildPlan.ps1）----------
        'build' = @{
            Kind = 'Ps'
            Target = '..\..\Projects\BuildFramework\Entry\Build.ps1'
        }

        # 旧 plan-validate / plan-freeze / plan-run / plan-status / plan-close 已删除（B8）：
        # 阶段语义已收敛到 build -Stage（plan|freeze|run|status|close），禁双路径（ANTI-DUAL-PATH）。

        # ---------- SpecSourceGen.Cli（生成 / 链 / 引用 / 清点）----------
        'invoke-specgen' = @{
            Kind = 'SpecCli'
            Verb = 'gen'
            Options = @(
                @{ Param = 'Project'; Token = '--project'; Always = $true }
                @{ Param = 'Source'; Token = '--source'; Always = $true; Repeat = $true }
                @{ Param = 'Config'; Token = '--config' }
                @{ Param = 'Ports'; Token = '--ports' }
                @{ Param = 'Out'; Token = '--out' }
                @{ Param = 'Manifest'; Token = '--manifest'; Switch = $true }
                @{ Param = 'DryRun'; Token = '--dry-run'; Switch = $true }
            )
        }
        'get-spec-chain' = @{
            Kind = 'SpecCli'
            Verb = 'chain-get'
            Options = @(
                @{ Param = 'CasesRoot'; Token = '--cases'; Always = $true }
                @{ Param = 'Out'; Token = '--out' }
                @{ Param = 'MinShare'; Token = '--min-share' }
                @{ Param = 'Explain'; Token = '--explain'; Switch = $true }
                @{ Param = 'Check'; Token = '--check'; Switch = $true }
            )
        }
        'new-spec-chain' = @{
            Kind = 'SpecCli'
            Verb = 'chain-new'
            Options = @(
                @{ Param = 'Suite'; Token = '--suite'; Always = $true }
                @{ Param = 'Name'; Token = '--name'; Always = $true }
                @{ Param = 'From'; Token = '--from' }
                @{ Param = 'Write'; Token = '--write'; Switch = $true }
            )
        }
        'use-spec-chain' = @{
            Kind = 'SpecCli'
            Verb = 'chain-use'
            Options = @(
                @{ Param = 'Suite'; Token = '--suite'; Always = $true }
                @{ Param = 'Chain'; Token = '--chain'; Always = $true }
                @{ Param = 'Case'; Token = '--case' }
                @{ Param = 'Write'; Token = '--write'; Switch = $true }
            )
        }
        'set-spec-chain' = @{
            Kind = 'SpecCli'
            Verb = 'chain-set'
            Options = @(
                @{ Param = 'Suite'; Token = '--suite'; Always = $true }
                @{ Param = 'Chain'; Token = '--chain'; Always = $true }
                @{ Param = 'From'; Token = '--from' }
                @{ Param = 'JsonPayload'; Token = '--json' }
                @{ Param = 'Write'; Token = '--write'; Switch = $true }
            )
        }
        'remove-spec-chain' = @{
            Kind = 'SpecCli'
            Verb = 'chain-remove'
            Options = @(
                @{ Param = 'Suite'; Token = '--suite'; Always = $true }
                @{ Param = 'Chain'; Token = '--chain'; Always = $true }
                @{ Param = 'Write'; Token = '--write'; Switch = $true }
            )
        }
        'new-specchains' = @{
            Kind = 'SpecCli'
            Verb = 'chains-new'
            Options = @(
                @{ Param = 'CasesRoot'; Token = '--cases'; Always = $true }
                @{ Param = 'MinUses'; Token = '--min-share' }
                @{ Param = 'Write'; Token = '--write'; Switch = $true }
            )
        }
        'foreach-speccase' = @{
            Kind = 'SpecCli'
            Verb = 'case-list'
            Options = @(
                @{ Param = 'CasesRoot'; Token = '--cases'; Always = $true }
                @{ Param = 'SuitePattern'; Token = '--suite-pattern' }
                @{ Param = 'CasePattern'; Token = '--case-pattern' }
                @{ Param = 'Shape'; Token = '--shape' }
                @{ Param = 'Out'; Token = '--out' }
            )
        }
        'test-specrefs' = @{
            Kind = 'SpecCli'
            Verb = 'refs'
            Options = @(
                @{ Param = 'CasesRoot'; Token = '--cases'; Always = $true }
                @{ Param = 'Check'; Token = '--check'; Switch = $true }
            )
        }
        'get-specgenerated' = @{
            Kind = 'SpecCli'
            Verb = 'generated-list'
            Options = @(
                @{ Param = 'Manifest'; Token = '--manifest'; Always = $true }
                @{ Param = 'Verify'; Token = '--verify'; Switch = $true }
                @{ Param = 'Json'; Token = '--emit-json'; Switch = $true }
            )
        }

        # ---------- 场景素材管线（SceneBake）----------
        # 唯一动作面 = PowerShellScript\Scene\Invoke-Scene.ps1；本组各行只做 Fixed Action 转发。
        # 参数契约单源 = 目标脚本 param（Dispatcher 反射派生），此处不写 Map。
        'scene-build' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Scene\Build-SceneToolchain.ps1'
        }
        'scene-plan' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Scene\Invoke-Scene.ps1'
            Fixed = @{ Action = 'plan' }
        }
        'scene-bake' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Scene\Invoke-Scene.ps1'
            Fixed = @{ Action = 'bake' }
        }
        'scene-preview' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Scene\Invoke-Scene.ps1'
            Fixed = @{ Action = 'preview' }
        }
        'scene-check' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Scene\Invoke-Scene.ps1'
            Fixed = @{ Action = 'check' }
        }
        'scene-catalog' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Scene\Invoke-Scene.ps1'
            Fixed = @{ Action = 'catalog' }
        }
        'scene-batch' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Scene\Invoke-Scene.ps1'
            Fixed = @{ Action = 'batch' }
        }
        'scene-kinds' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Scene\Invoke-Scene.ps1'
            Fixed = @{ Action = 'kinds' }
        }
        'scene-item' = @{
            Kind = 'Ps'
            Target = '..\PowerShellScript\Scene\Invoke-Scene.ps1'
            Fixed = @{ Action = 'item' }
        }
    }
}