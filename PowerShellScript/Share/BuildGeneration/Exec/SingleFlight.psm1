#requires -Version 5.1
<#
.SYNOPSIS
    单飞（Single Flight）—— 占用分类与两阶段账本（意图 → 回执）的唯一编排入口。

.DESCRIPTION
    B4：占用判定原先分散在 Build-Effective.ps1（dll 独占打开探测 → exit 3）与启动面
    （宿主进程探测 + `buildRc -eq 3` 再映射一次），同一条事实「忙」存在两个判定点、两套退出码。
    本件把「忙」的判定与出口码收敛为一处：
      · 判据载体 = dll 独占打开失败（结构事实，非进程名/非执行者叙述）；
      · 出口码 = 单一常量（Get-BuildSingleFlightExitCode）；
      · 意图/回执的唯一写入口仍是 PlanLedger（本件只编排，不重写判定）。
    纪律：本件零领域词（守卫 Check-FrameDomainLeak）。
#>

Import-Module (Join-Path $PSScriptRoot '..\Plan\PlanLedger.psm1') -Force -Global -DisableNameChecking

function Get-BuildSingleFlightExitCode {
    <#
    .SYNOPSIS
        「忙」的退出码（单源；调用方禁写字面量）。
    #>
    return 5
}

function Get-BuildBusyMembers {
    <#
    .SYNOPSIS
        占用探测：目录内被其它进程独占持有的 *.dll（独占打开失败 ⇒ 持有）。
    .DESCRIPTION
        判据载体 = 文件独占打开（结构事实）。空目录/不存在 ⇒ 空集（不误判为忙）。
    #>
    param([string]$Directory)

    $locked = [System.Collections.Generic.List[string]]::new()
    if ([string]::IsNullOrWhiteSpace($Directory) -or -not (Test-Path -LiteralPath $Directory)) { return , $locked }
    foreach ($f in @(Get-ChildItem -LiteralPath $Directory -Filter '*.dll' -File -ErrorAction SilentlyContinue)) {
        try {
            $fs = [IO.File]::Open($f.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
            $fs.Close()
        }
        catch {
            $locked.Add($f.Name)
        }
    }
    return $locked
}

function Test-BuildSingleFlightBusy {
    <#
    .SYNOPSIS
        忙判定（唯一实现）：返回 { Busy; Members; ExitCode }。
    #>
    param([string]$Directory)

    $members = @(Get-BuildBusyMembers -Directory $Directory)
    return [pscustomobject]@{
        Busy     = ($members.Count -gt 0)
        Members  = $members
        ExitCode = (Get-BuildSingleFlightExitCode)
    }
}

function Start-BuildRunIntent {
    <#
    .SYNOPSIS
        登记构建意图（两阶段账本①）并把 buildId 贯通到 WF_BUILD_ID。返回 buildId（不可得 ⇒ 空串）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$BuildGateScript,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Configuration,
        [Parameter(Mandatory = $true)][string]$GateDir,
        # 决策账单（B1）：在场时 intent 复用其 repos（禁在意图登记处重算 git）。
        [string]$ReposFile = ''
    )

    $intentArgs = @{
        BuildGateScript = $BuildGateScript; RepoRoot = $RepoRoot
        Configuration = $Configuration; GateDir = $GateDir
    }
    if (-not [string]::IsNullOrWhiteSpace($ReposFile)) { $intentArgs['ReposFile'] = $ReposFile }
    $buildId = Register-BuildGateIntent @intentArgs
    if (-not [string]::IsNullOrWhiteSpace($buildId)) { $env:WF_BUILD_ID = $buildId }
    return $buildId
}

function Complete-BuildRunReceipt {
    <#
    .SYNOPSIS
        写构建回执（两阶段账本②）并清除 WF_BUILD_ID。返回 $true = 回执已登记。
    .PARAMETER PreserveRebuildRequest
        no-op 路径用：写回执会清掉显式重建请求（rebuild.required），但 no-op 并未真正重建 ⇒ 原样保留。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$BuildGateScript,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Configuration,
        [Parameter(Mandatory = $true)][string]$GateDir,
        [ValidateSet('built', 'adopted')][string]$Origin = 'built',
        [switch]$PreserveRebuildRequest
    )

    $rebuildFlag = Join-Path $GateDir 'rebuild.required'
    $pending = $null
    if ($PreserveRebuildRequest -and (Test-Path -LiteralPath $rebuildFlag -PathType Leaf)) {
        $pending = Get-Content -LiteralPath $rebuildFlag -Raw -Encoding UTF8
    }

    $ok = Register-BuildGateReceipt -BuildGateScript $BuildGateScript -RepoRoot $RepoRoot `
        -Configuration $Configuration -Origin $Origin

    if ($null -ne $pending) { Set-Content -LiteralPath $rebuildFlag -Value $pending -Encoding UTF8 }
    [Environment]::SetEnvironmentVariable('WF_BUILD_ID', $null)
    return [bool]$ok
}

Export-ModuleMember -Function Get-BuildSingleFlightExitCode, Get-BuildBusyMembers, Test-BuildSingleFlightBusy,
    Start-BuildRunIntent, Complete-BuildRunReceipt
