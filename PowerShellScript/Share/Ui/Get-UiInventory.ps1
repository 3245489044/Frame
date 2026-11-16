#requires -Version 7.0
<#
.SYNOPSIS
    M0 盘点器：把手写源 / 生成物 / 运行期表 / 门禁基线变成可复算清单。

.DESCRIPTION
    产出 Config\ui\dist\ui.inventory.json（schema ui-inventory-v1）：
      sources       手写源（含 SHA256 / 字节数 / 事实域）
      artifacts     生成物 + 生成器 + 消费者
      runtimeTables 运行期表（符号出现次数；bounded 显式清单，无递归枚举）
      baselines     门禁基线清单（存在性）
      counts        批前/批后对账用的结构计数
      knownMissing  入口登记的未迁移事实（可见化债务）

    判据：两次运行输出逐字节相同（幂等）；-Apply 后 -Check 必须绿。

.EXAMPLE
    pwsh Frame\PowerShellScript\Share\Ui\Get-UiInventory.ps1 -Check
    pwsh Frame\PowerShellScript\Share\Ui\Get-UiInventory.ps1 -Apply
#>
[CmdletBinding(DefaultParameterSetName = 'Check')]
param(
    [Parameter(ParameterSetName = 'Check')][switch]$Check,
    [Parameter(ParameterSetName = 'Apply')][switch]$Apply
)

$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'UiBundleCompiler.psm1') -Force

$root = Get-UiRepoRoot -Start $PSScriptRoot
$manifest = Read-UiEntryManifest -Root $root

if ($manifest.Errors.Count -gt 0) {
    Write-Host '[FAIL] 入口清单不可判：' -ForegroundColor Red
    foreach ($e in $manifest.Errors) { Write-Host "  $e" -ForegroundColor Red }
    exit 1
}

$inventory = New-UiInventoryArtifact -Manifest $manifest

if ($Apply) {
    Write-UiInventoryArtifact -Manifest $manifest -Inventory $inventory
    Write-Host ("[OK] sources={0} artifacts={1} runtimeTables={2} baselines={3} (miss={4}/{5})" -f `
            $inventory.Counts.sources, $inventory.Counts.artifacts, $inventory.Counts.runtimeTables,
        $inventory.Counts.baselines, $inventory.Counts.runtimeTableMiss, $inventory.Counts.baselineMiss) -ForegroundColor Green
    exit 0
}

$path = Join-Path $root 'Config\ui\dist\ui.inventory.json'
if (-not (Test-Path -LiteralPath $path)) {
    Write-Host "[FAIL] 盘点产物缺失：$path（先 -Apply）" -ForegroundColor Red
    exit 1
}

$actual = [System.IO.File]::ReadAllText($path)
if ($actual -ne $inventory.Text) {
    Write-Host '[FAIL] 盘点漂移：磁盘 ≠ 复算（禁手改盘点产物）' -ForegroundColor Red
    exit 1
}

Write-Host ("[OK] 盘点无漂移：sources={0} runtimeTables={1} baselines={2} miss={3}/{4}" -f `
        $inventory.Counts.sources, $inventory.Counts.runtimeTables, $inventory.Counts.baselines,
    $inventory.Counts.runtimeTableMiss, $inventory.Counts.baselineMiss) -ForegroundColor Green
exit 0
