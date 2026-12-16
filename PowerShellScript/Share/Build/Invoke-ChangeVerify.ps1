#requires -Version 5.1
<#
.SYNOPSIS
    跨框架改动单入口验证：构建生效（含自动补陈旧烘焙区 + 自动封口 provenance）+ 可选定向测试。

.DESCRIPTION
    -Project 缺省时由工作区改动自动推导 owner 工程；
    构建统一走 Projects\BuildFramework\Entry\Build-Effective.ps1；
    测试统一走 Environment\CentralTest\Invoke-CentralTest.ps1（-Action regression -Test <别名>）。
#>
[CmdletBinding()]
param(
    [string[]]$Project = @(),
    [string]$Test = '',
    [ValidateSet('', 'all', 'fast', 'slow')]
    [string]$Speed = '',
    [string[]]$Changed = @(),
    [switch]$Force,
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))

try {
    if (@($Project | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count -eq 0) {
        Import-Module (Join-Path $repoRoot 'Projects\BuildFramework\Mapping\BuildTargetMap.psm1') -Force -Global -DisableNameChecking
        $changedFiles = @(if (@($Changed).Count -gt 0) { $Changed } else { Get-BuildChangedFiles -RepoRoot $repoRoot })
        $derived = @(Get-BuildImpactProjects -Changed $changedFiles -RepoRoot $repoRoot)
        if ($derived.Count -eq 0) {
            Write-Host '[VERIFY-CHANGE] 无法从改动推导工程（请显式传 -Project 或确认改动落在工程目录内）。' -ForegroundColor Red
            exit 2
        }
        $Project = @($derived)
        Write-Host ('[VERIFY-CHANGE] 自动推导工程：{0}' -f ($Project -join ', ')) -ForegroundColor DarkGray
    }

    $buildScript = Join-Path $repoRoot 'Projects\BuildFramework\Entry\Build-Effective.ps1'
    $buildParams = @{
        Project       = @($Project)
        Configuration = $Configuration
    }
    if ($Force) { $buildParams['Force'] = $true }
    if (@($Changed).Count -gt 0) { $buildParams['Changed'] = @($Changed) }

    Write-Host ('[VERIFY-CHANGE] 构建生效：{0} 工程' -f @($Project).Count) -ForegroundColor Cyan
    & $buildScript @buildParams
    $buildRc = if ($null -ne $LASTEXITCODE) { [int]$LASTEXITCODE } else { 0 }
    if ($buildRc -ne 0) {
        Write-Host ("[VERIFY-CHANGE] 构建/生效失败（exit {0}）" -f $buildRc) -ForegroundColor Red
        exit $buildRc
    }

    if (-not [string]::IsNullOrWhiteSpace($Test)) {
        $central = Join-Path $repoRoot 'Environment\CentralTest\Invoke-CentralTest.ps1'
        Write-Host ('[VERIFY-CHANGE] 定向测试：{0}' -f $Test) -ForegroundColor Cyan
        if (-not [string]::IsNullOrWhiteSpace($Speed) -and $Speed -ne 'all') {
            & $central -Action regression -Test $Test -Speed $Speed
        }
        else {
            & $central -Action regression -Test $Test
        }
        $testRc = if ($null -ne $LASTEXITCODE) { [int]$LASTEXITCODE } else { 0 }
        if ($testRc -ne 0) {
            Write-Host ("[VERIFY-CHANGE] 测试失败（exit {0}）" -f $testRc) -ForegroundColor Red
            exit $testRc
        }
    }

    $summary = if ([string]::IsNullOrWhiteSpace($Test)) { '构建生效' } else { '构建生效 + 定向测试' }
    Write-Host ("[VERIFY-CHANGE] 通过：{0}" -f $summary) -ForegroundColor Green
    exit 0
}
catch {
    Write-Host ("[VERIFY-CHANGE] 异常：{0}" -f $_.Exception.Message) -ForegroundColor Red
    exit 2
}
