#requires -Version 5.1
<#
.SYNOPSIS
    从 Gate\Spec\*.gate.psd1 生成门禁派生表面（清单 / 运行期注册表 / 索引 / 文件哈希册）。

.PARAMETER Check
    只读新鲜度校验；任何生成面缺失、内容漂移、spec Id 重复或不可解析均退出 1。
.PARAMETER WhatIf
    输出生成统计，不写盘。
#>
[CmdletBinding()]
param(
    [switch]$Check,
    [switch]$WhatIf,
    [string]$RepoRoot = '',
    [string]$SpecRoot = ''
)

$ErrorActionPreference = 'Stop'
$registryDir = $PSScriptRoot
$frameworkRoot = [IO.Path]::GetFullPath((Join-Path $registryDir '..\..\..'))
if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = [IO.Path]::GetFullPath((Join-Path $frameworkRoot '..\..'))
}
$RepoRoot = [IO.Path]::GetFullPath($RepoRoot).TrimEnd([char[]]@('\', '/'))
if ([string]::IsNullOrWhiteSpace($SpecRoot)) {
    $SpecRoot = Join-Path $RepoRoot 'Environment\CentralTest\Tools\Gate\Spec'
}
$gateRoot = Join-Path $RepoRoot 'Environment\CentralTest\Tools\Gate'
$manifestPath = Join-Path $registryDir 'GateManifests.psd1'
$registryPath = Join-Path $registryDir 'GateRegistry.psd1'
$indexPath = Join-Path $SpecRoot '_index.json'
$inventoryPath = Join-Path $SpecRoot 'gate-inventory.json'
$markdownPath = Join-Path $registryDir 'index.generated.md'

Import-Module (Join-Path $frameworkRoot 'Baselines\GateSurface.psm1') -Force -DisableNameChecking

if ($Check) {
    $violations = @(Get-GateSurfaceFreshViolations -RepoRoot $RepoRoot -SpecRoot $SpecRoot -GateRoot $gateRoot `
        -ManifestPath $manifestPath -RegistryPath $registryPath -IndexPath $indexPath -InventoryPath $inventoryPath -MarkdownPath $markdownPath)
    if ($violations.Count -gt 0) {
        $violations | ForEach-Object { Write-Host "[VIOLATION] $_" -ForegroundColor Red }
        Write-Host "GateSurfaceFresh: FAIL（$($violations.Count)）" -ForegroundColor Red
        exit 1
    }
    Write-Host 'GateSurfaceFresh: PASS（清单/注册表/索引/inventory 均为 spec 的最新派生）' -ForegroundColor Green
    exit 0
}

try {
    $artifacts = Get-GateSurfaceArtifacts -RepoRoot $RepoRoot -SpecRoot $SpecRoot -GateRoot $gateRoot `
        -ManifestPath $manifestPath -RegistryPath $registryPath -IndexPath $indexPath -InventoryPath $inventoryPath -MarkdownPath $markdownPath
} catch {
    Write-Host "[FAIL] GateSpec 装载失败：$($_.Exception.Message)" -ForegroundColor Red
    exit 2
}

$recordCount = @(Get-GateSurfaceRecords -RepoRoot $RepoRoot -SpecRoot $SpecRoot).Count
Write-Host "GateSurface: specs=$recordCount artifacts=$($artifacts.Count)"
if ($WhatIf) {
    foreach ($path in $artifacts.Keys) {
        $same = (Test-Path -LiteralPath $path) -and ([IO.File]::ReadAllText($path) -eq [string]$artifacts[$path])
        Write-Host ("  {0} {1}" -f $(if ($same) { 'unchanged' } else { 'would-write' }), $path)
    }
    exit 0
}

$changed = @(Write-GateSurfaceArtifacts -Artifacts $artifacts)
Write-Host ("GateSurface: 已刷新 {0} 个派生文件（未变化 {1}）" -f $changed.Count, ($artifacts.Count - $changed.Count))
$changed | ForEach-Object { Write-Host "  updated: $_" }
exit 0
