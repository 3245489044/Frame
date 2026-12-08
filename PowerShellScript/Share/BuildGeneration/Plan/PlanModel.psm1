#requires -Version 5.1
<#
.SYNOPSIS
    计划模型（Plan Model）—— 状态迁移表 / 账本路径 / 基线提交 / 判据不可得结构体。

.DESCRIPTION
    B4「Plan / Exec 拆分」：原 Projects\BuildFramework\Plan\Invoke-BuildPlan.ps1 内联的状态迁移判定、
    账本目录拼装、基线（git HEAD）读取与「判据不可得」出口**迁出**到此处（迁出不复制，原位实现删除）。
    纪律：
      · 本件只给结构事实与结构体，**不 exit、不写结果通道**（输出与退出码由调用方统一）；
      · 状态迁移以表驱动（Resolve 策略 = table）：未声明迁移一律拒绝，禁隐式继续；
      · 时间/路径/数据根一律参数注入，禁读调用方脚本作用域；
      · 本件零领域词（守卫 Check-FrameDomainLeak）。
#>

# ── 状态词表单源（消费方只读：编译器 schema、票据生成器初始态）──
# 迁移语义仍由下方表驱动裁决；本表只声明「合法取值集合」，词表变更只改此处。
$script:BuildPlanStateVocabulary = @('draft', 'validated', 'frozen', 'running', 'succeeded', 'failed', 'cancelled', 'closed')
$script:BuildPlanInitialState = 'draft'

function Get-BuildPlanStateVocabulary {
    <#
    .SYNOPSIS
        计划状态受控词表（单源；schema 校验与票据初始态均读此表）。
    #>
    return @($script:BuildPlanStateVocabulary)
}

function Get-BuildPlanInitialState {
    <#
    .SYNOPSIS
        计划初始状态（单源；票据生成器禁写字面量）。
    #>
    return [string]$script:BuildPlanInitialState
}

function Get-BuildPlanStateTransition {
    <#
    .SYNOPSIS
        动作 × 当前状态 → 迁移裁决（表驱动；唯一实现）。
    .PARAMETER Action
        validate | freeze | run | status | close
    .PARAMETER State
        plan 文件当前 state（draft / validated / frozen / running / succeeded / failed / cancelled / closed）
    .PARAMETER Kind
        change | launch
    .OUTPUTS
        { Action; Allowed; NextState; ExitCode; Violation; Warn }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Action,
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$State,
        [string]$Kind = 'change'
    )

    $result = [pscustomobject]@{
        Action    = $Action
        Allowed   = $true
        NextState = ''
        ExitCode  = 0
        Violation = ''
        Warn      = ''
    }

    switch ($Action) {
        'validate' {
            # 闭包可重算：draft/validated/failed 均允许落到 validated；其余状态只做校验不改状态。
            if (@('draft', 'validated', 'failed') -contains $State) { $result.NextState = 'validated' }
        }
        'freeze' {
            # AUDIT-12 B2：run 只接受 frozen ⇒ running 的前置稳定态恒为 frozen，中断后「重冻结」对任何 kind 都成立。
            #   旧口径只给 launch 开这条口子：change 计划被中断（running 残留）时 freeze 恒拒绝 ⇒ 只能永久失败。
            if ($State -eq 'running') {
                $result.NextState = 'frozen'
                $result.Warn = '上次构建中断（state=running）⇒ 重新冻结后继续（前置稳定态 = frozen）'
            }
            elseif ($State -eq 'closed') {
                $result.Allowed = $false
                $result.ExitCode = 1
                $result.Violation = "freeze 不允许从 $State 迁移（closed 是终态）"
            }
            else {
                $result.NextState = 'frozen'
            }
        }
        'run' {
            if ($State -ne 'frozen') {
                $result.Allowed = $false
                $result.ExitCode = 1
                $result.Violation = "run 要求 state=frozen（实测 $State）；若上次中断在 running，先执行 freeze（running ⇒ frozen）"
            }
        }
        'close' {
            if ([string]::Equals($Kind, 'launch', [StringComparison]::OrdinalIgnoreCase)) {
                $result.Allowed = $false
                $result.ExitCode = 2
                $result.Violation = 'launch 票据不归档（close 只适用于 change 计划；票据由启动器按需重生成）'
            }
            elseif (@('succeeded', 'failed', 'cancelled') -notcontains $State) {
                $result.Allowed = $false
                $result.ExitCode = 1
                $result.Violation = "close 要求 state ∈ {succeeded,failed,cancelled}（实测 $State）"
            }
        }
        'status' {
            # 只读快照：不迁移、不写盘。
        }
        default {
            $result.Allowed = $false
            $result.ExitCode = 2
            $result.Violation = "未声明的动作：$Action"
        }
    }

    return $result
}

function Get-BuildPlanLedgerPath {
    <#
    .SYNOPSIS
        计划账本目录（<DataRoot>\build-plan\<planId>）；路径拼装唯一实现。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$DataRoot,
        [Parameter(Mandatory = $true)][string]$PlanId
    )

    return (Join-Path (Join-Path $DataRoot 'build-plan') $PlanId)
}

function New-BuildPlanLedgerPath {
    <#
    .SYNOPSIS
        计划账本目录（不存在则建）。返回绝对路径。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$DataRoot,
        [Parameter(Mandatory = $true)][string]$PlanId
    )

    $dir = Get-BuildPlanLedgerPath -DataRoot $DataRoot -PlanId $PlanId
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    return $dir
}

function Resolve-BuildPlanOutcome {
    <#
    .SYNOPSIS
        计划结局表（唯一实现）：结局 → { State; ExitCode; ReasonCode }。
    .DESCRIPTION
        「state=failed 写几处」= 1 表。退出码与原因码只在此声明；调用方禁各自写魔数。
        ExitCode = 0 的结局表示「退出码由现场事实提供」（如构建器退出码）。
        PreserveState = $true 表示「瞬时判据缺口/环境占用，不改写 state 为本结局的 State」：
        由调用方回退到计划记录的 resume_state（缺省 frozen）⇒ 可重试，禁置永久 failed。
    #>
    param([Parameter(Mandatory = $true)][string]$Outcome)

    $table = @{
        'judge-unavailable' = @{ State = ''; PreserveState = $true; ExitCode = 2; ReasonCode = 'judge-unavailable' }
        # AUDIT-12 B3：产物目录被占用（长驻宿主加载/锁定 dll）⇒ 忙族（退出码 5 = BUSY，与入口层同码）：
        # 回退 resume_state（默认 frozen），不置永久 failed（占用是环境事实，退出宿主后重跑即可），
        # 也绝不继续烘焙/编译（半套产物 = 运行期 TypeLoad 抽奖）。
        'output-in-use'     = @{ State = ''; PreserveState = $true; ExitCode = 5; ReasonCode = 'output-in-use' }
        # 判定段超预算（性能红线，不是判据缺口）：PreserveState ⇒ 回退 resume_state 可重试，
        # 退出码 2 = 判据/前置不成立族（计划层未产出可用判定）。预算单源 = PlanContracts.DecisionBudget（档位表；实现 = PlanBudget.psm1）。
        'decision-budget-exceeded' = @{ State = ''; PreserveState = $true; ExitCode = 2; ReasonCode = 'decision-budget-exceeded' }
        'schema-violation'  = @{ State = 'failed'; ExitCode = 1; ReasonCode = 'schema-violation' }
        'build-failed'      = @{ State = 'failed'; ExitCode = 0; ReasonCode = 'build-failed' }
        'bake-failed'       = @{ State = 'failed'; ExitCode = 0; ReasonCode = 'bake-failed' }
        'snapshot-failed'   = @{ State = 'failed'; ExitCode = 2; ReasonCode = 'snapshot-failed' }
        'not-effective'     = @{ State = 'failed'; ExitCode = 8; ReasonCode = 'not-effective' }
        'provenance-not-converged' = @{ State = 'failed'; ExitCode = 9; ReasonCode = 'provenance-not-converged' }
    }
    if (-not $table.ContainsKey($Outcome)) {
        throw "未声明的计划结局：$Outcome（结局表 = Resolve-BuildPlanOutcome）"
    }
    $row = $table[$Outcome]
    return [pscustomobject]@{
        Outcome       = $Outcome
        State         = [string]$row.State
        PreserveState = [bool]$row.PreserveState
        ExitCode      = [int]$row.ExitCode
        ReasonCode    = [string]$row.ReasonCode
    }
}

function Invoke-BuildPlanModelSelfTest {
    <#
    .SYNOPSIS
        计划模型自证：词表/初始态/迁移表/结局表的一致性（D-04 防漂移）。
    .OUTPUTS
        { Passed; Failed; Cases[] }
    #>
    $cases = [System.Collections.Generic.List[object]]::new()
    function Add-Case([string]$Id, [bool]$Ok, [string]$Note) {
        $cases.Add([pscustomobject]@{ Id = $Id; Ok = $Ok; Note = $Note })
    }

    $vocab = @(Get-BuildPlanStateVocabulary)
    $initial = Get-BuildPlanInitialState
    Add-Case 'V1-vocabulary' ([bool]($vocab.Count -gt 0 -and @($vocab | Sort-Object -Unique).Count -eq $vocab.Count -and $vocab -contains $initial)) `
        ("n={0} initial={1}" -f $vocab.Count, $initial)

    $t = Get-BuildPlanStateTransition -Action 'validate' -State 'draft'
    Add-Case 'V2-validate-draft' ([bool]($t.Allowed -and $t.NextState -eq 'validated')) ("next={0}" -f $t.NextState)

    $t = Get-BuildPlanStateTransition -Action 'run' -State 'frozen'
    Add-Case 'V3-run-frozen' ([bool]$t.Allowed) ("allowed={0}" -f $t.Allowed)

    $t = Get-BuildPlanStateTransition -Action 'run' -State 'draft'
    Add-Case 'V4-run-draft-denied' ([bool](-not $t.Allowed -and $t.ExitCode -eq 1)) ("exit={0}" -f $t.ExitCode)

    $t = Get-BuildPlanStateTransition -Action 'freeze' -State 'running' -Kind 'launch'
    Add-Case 'V5-freeze-launch-running' ([bool]($t.Allowed -and $t.NextState -eq 'frozen' -and -not [string]::IsNullOrWhiteSpace($t.Warn))) `
        ("next={0} warn={1}" -f $t.NextState, [bool](-not [string]::IsNullOrWhiteSpace($t.Warn)))

    # AUDIT-12 B2：中断恢复对 change 计划同样成立（旧口径只给 launch 开口 ⇒ change 自锁）。
    $t = Get-BuildPlanStateTransition -Action 'freeze' -State 'running' -Kind 'change'
    Add-Case 'V5b-freeze-change-running' ([bool]($t.Allowed -and $t.NextState -eq 'frozen')) ("next={0}" -f $t.NextState)

    # run 被拒的文案必须给出可执行的重冻结路径（否则调用方只能手工改 state）。
    $t = Get-BuildPlanStateTransition -Action 'run' -State 'running'
    Add-Case 'V5c-run-running-hints-freeze' ([bool](-not $t.Allowed -and $t.Violation -match 'freeze')) ("violation={0}" -f $t.Violation)

    $t = Get-BuildPlanStateTransition -Action 'close' -State 'succeeded' -Kind 'launch'
    Add-Case 'V6-close-launch-denied' ([bool](-not $t.Allowed -and $t.ExitCode -eq 2)) ("exit={0}" -f $t.ExitCode)

    $t = Get-BuildPlanStateTransition -Action 'no-such-action' -State 'draft'
    Add-Case 'V7-unknown-action' ([bool](-not $t.Allowed -and $t.ExitCode -eq 2)) ("exit={0}" -f $t.ExitCode)

    # 结局表写入的 State 必须 ∈ 词表（PreserveState=$true 的结局不改写 state，豁免）。
    $outcomes = @('judge-unavailable', 'output-in-use', 'schema-violation', 'build-failed', 'bake-failed', 'snapshot-failed', 'not-effective', 'provenance-not-converged', 'decision-budget-exceeded')
    $badStates = @($outcomes | Where-Object {
            $o = Resolve-BuildPlanOutcome -Outcome $_
            -not $o.PreserveState -and $vocab -notcontains $o.State
        })
    Add-Case 'V8-outcome-state-in-vocabulary' ([bool]($badStates.Count -eq 0)) ("bad={0}" -f ($badStates -join ','))

    # AUDIT-12 B3：占用结局 = 忙族（exit 5 + 回退 resume_state），枚举可判。
    $o = Resolve-BuildPlanOutcome -Outcome 'output-in-use'
    Add-Case 'V9-outcome-output-in-use' ([bool]($o.PreserveState -and $o.ExitCode -eq 5 -and $o.ReasonCode -eq 'output-in-use')) `
        ("preserve={0} exit={1}" -f $o.PreserveState, $o.ExitCode)

    # 判定预算超限 = 可重试的性能红线（PreserveState + exit 2），与占用/判据缺口同族。
    $o = Resolve-BuildPlanOutcome -Outcome 'decision-budget-exceeded'
    Add-Case 'V10-outcome-decision-budget' ([bool]($o.PreserveState -and $o.ExitCode -eq 2 -and $o.ReasonCode -eq 'decision-budget-exceeded')) `
        ("preserve={0} exit={1}" -f $o.PreserveState, $o.ExitCode)

    $failed = @($cases | Where-Object { -not $_.Ok }).Count
    return [pscustomobject]@{ Passed = ($failed -eq 0); Failed = $failed; Cases = @($cases) }
}

function New-BuildPlanJudgeUnavailable {
    <#
    .SYNOPSIS
        判据不可得 ⇒ 返回结构体（调用方统一落账 + exit；禁在判定件内直出退出码）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$PlanId,
        [Parameter(Mandatory = $true)][string]$Reason
    )

    $outcome = Resolve-BuildPlanOutcome -Outcome 'judge-unavailable'
    return [pscustomobject]@{
        PlanId        = $PlanId
        State         = $outcome.State
        PreserveState = [bool]$outcome.PreserveState
        ExitCode      = $outcome.ExitCode
        Reason        = $outcome.ReasonCode
        Message       = "判据不可得：$Reason（禁回退全量构建；state 保持原值，可重试）"
        LogLine       = ("[BuildPlan] {0} plan={1} 判据不可得：{2}（禁回退全量构建；state 保持原值，可重试）" -f (Get-Date -Format o), $PlanId, $Reason)
    }
}

Export-ModuleMember -Function Get-BuildPlanStateVocabulary, Get-BuildPlanInitialState,
    Get-BuildPlanStateTransition, Get-BuildPlanLedgerPath, New-BuildPlanLedgerPath,
    Resolve-BuildPlanOutcome, Invoke-BuildPlanModelSelfTest, New-BuildPlanJudgeUnavailable
