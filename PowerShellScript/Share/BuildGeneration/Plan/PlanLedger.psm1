#requires -Version 5.1
<#
.SYNOPSIS
    计划账本（Plan Ledger）—— 预算账 gates.json 与两阶段构建账（intent/receipt）的唯一写入口。

.DESCRIPTION
    B4「Plan / Exec 拆分」：原 Projects\BuildFramework\Plan\Invoke-BuildPlan.ps1 内同一事实存在多个写点
    （no-op 短路路径与正常构建路径各写一次 gates.json；意图/回执各写两处）⇒ 收敛为本模块单实现。
    纪律：
      · 调用方负责解析路径与跳过条件（可写性 / 已存在），本件只写；
      · 意图/回执的语义由构建判定件（Test-BuildGate.ps1）承载，本件不重写判定；
      · 本件零领域词（守卫 Check-FrameDomainLeak）。
#>

function Write-BuildPlanGatesLedger {
    <#
    .SYNOPSIS
        写预算账 gates.json（schema = build-plan-gates-v1）。唯一写者。
    .PARAMETER Totals
        有序字典（msbuild_invocations / asserts / elapsed_ms / compiles / files_hashed /
        projects_evaluated / snapshot_ms / snapshot / noop）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$PlanId,
        [Parameter(Mandatory = $true)][string]$Kind,
        [Parameter(Mandatory = $true)][string]$Configuration,
        [AllowEmptyCollection()]$Phases = @(),
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Totals,
        [AllowEmptyCollection()][string[]]$Targets = @(),
        [int]$Count = 0,
        [int]$MaxProjects = 0
    )

    $doc = [ordered]@{
        schema        = 'build-plan-gates-v1'
        plan          = $PlanId
        kind          = $Kind
        configuration = $Configuration
        phases        = @($Phases)
        totals        = $Totals
        targets       = @($Targets)
        count         = $Count
        maxProjects   = $MaxProjects
        at            = (Get-Date).ToString('o')
    }
    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $Path -Encoding UTF8
}

function Update-BuildPlanGatesField {
    <#
    .SYNOPSIS
        回写 gates.json 的 totals 字段（构建后补写快照事实）。字段缺失 ⇒ 不静默跳过，返回 $false。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Name,
        $Value
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    try {
        $doc = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -eq $doc.totals) { return $false }
        $doc.totals | Add-Member -NotePropertyName $Name -NotePropertyValue $Value -Force
        $doc | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $Path -Encoding UTF8
        return $true
    }
    catch { return $false }
}

function Register-BuildGateIntent {
    <#
    .SYNOPSIS
        登记构建意图（两阶段账本①）。返回 buildId（不可得 ⇒ 空串，调用方按「回执只能登记 adopted」处理）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$BuildGateScript,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Configuration,
        [Parameter(Mandatory = $true)][string]$GateDir
    )

    & $BuildGateScript -RepoRoot $RepoRoot -Configuration $Configuration -BeginIntent | Out-Null
    if ($LASTEXITCODE -ne 0) { return '' }
    $intentFile = Join-Path $GateDir 'intent.json'
    if (-not (Test-Path -LiteralPath $intentFile -PathType Leaf)) { return '' }
    try {
        $intentDoc = Get-Content -LiteralPath $intentFile -Raw -Encoding UTF8 | ConvertFrom-Json
        return ([string]$intentDoc.buildId)
    }
    catch { return '' }
}

function Register-BuildGateReceipt {
    <#
    .SYNOPSIS
        写构建回执（两阶段账本②）。返回 $true = 回执已登记。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$BuildGateScript,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Configuration,
        [ValidateSet('built', 'adopted')][string]$Origin = 'built'
    )

    & $BuildGateScript -RepoRoot $RepoRoot -Configuration $Configuration -CompleteReceipt -Origin $Origin | Out-Null
    return ([int]$LASTEXITCODE -eq 0)
}

Export-ModuleMember -Function Write-BuildPlanGatesLedger, Update-BuildPlanGatesField,
    Register-BuildGateIntent, Register-BuildGateReceipt
