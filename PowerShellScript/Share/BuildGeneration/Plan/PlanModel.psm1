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
            if ([string]::Equals($Kind, 'launch', [StringComparison]::OrdinalIgnoreCase) -and $State -eq 'running') {
                $result.NextState = 'frozen'
                $result.Warn = 'launch 票据上次构建中断（state=running）⇒ 重新冻结后继续'
            }
            elseif (@('running', 'closed') -contains $State) {
                $result.Allowed = $false
                $result.ExitCode = 1
                $result.Violation = "freeze 不允许从 $State 迁移"
            }
            else {
                $result.NextState = 'frozen'
            }
        }
        'run' {
            if ($State -ne 'frozen') {
                $result.Allowed = $false
                $result.ExitCode = 1
                $result.Violation = "run 要求 state=frozen（实测 $State）"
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

function Get-BuildPlanBaselineCommit {
    <#
    .SYNOPSIS
        基线 = git HEAD（不可得 ⇒ throw；禁以「已冻结」冒充）。
    #>
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $out = @(& git -C $RepoRoot rev-parse HEAD 2>$null)
    if ($LASTEXITCODE -ne 0 -or $out.Count -eq 0 -or [string]::IsNullOrWhiteSpace([string]$out[0])) {
        throw '无法读取 git HEAD（baseline 不可为空；禁以「已冻结」冒充）'
    }
    return ([string]$out[0]).Trim()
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

    return [pscustomobject]@{
        PlanId    = $PlanId
        State     = 'failed'
        ExitCode  = 2
        Reason    = 'judge-unavailable'
        Message   = "判据不可得：$Reason（禁回退全量构建）"
        LogLine   = ("[BuildPlan] {0} plan={1} 判据不可得：{2}（禁回退全量构建）" -f (Get-Date -Format o), $PlanId, $Reason)
    }
}

Export-ModuleMember -Function Get-BuildPlanStateTransition, Get-BuildPlanLedgerPath, New-BuildPlanLedgerPath,
    Get-BuildPlanBaselineCommit, New-BuildPlanJudgeUnavailable
