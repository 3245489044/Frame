#requires -Version 7.0
<#
.SYNOPSIS
    UI 声明单源生成器（唯一入口 → ui.generated.json + ui.baseline.json）。

.DESCRIPTION
    -Check  只读复算：解析入口 + 合成指纹 + 与磁盘产物逐字节比对（漂移 ⇒ 退出码 1）。
    -Apply  写盘（唯一允许的写模式）。

    唯一编译点 = UiBundleCompiler.psm1；本脚本只做参数/退出码/汇总上报（不复制解析逻辑）。
    产物落点：Config\ui\dist\ui.generated.json（schema ui-declaration-v2）
              Config\ui\dist\ui.baseline.json （schema ui-baseline-v1）

.EXAMPLE
    pwsh Frame\PowerShellScript\Share\Ui\Generate-UiBundle.ps1 -Check
    pwsh Frame\PowerShellScript\Share\Ui\Generate-UiBundle.ps1 -Apply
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

$generated = New-UiGeneratedArtifact -Manifest $manifest
$baseline = New-UiBaselineArtifact -Manifest $manifest -Generated $generated

if ($Apply) {
    Write-UiBundleArtifacts -Manifest $manifest -Generated $generated -Baseline $baseline
    Write-Host ("[OK] includes={0} slots={1} tokens={2} materials={3} profiles={4} carriers={5} fingerprint={6}" -f `
            $generated.Counts.includes, $generated.Counts.slots, $generated.Counts.tokens,
        $generated.Counts.materials, $generated.Counts.profiles, $generated.Counts.carriers,
        $generated.Fingerprint.Substring(0, 16)) -ForegroundColor Green
    exit 0
}

$drift = Test-UiBundleDrift -Manifest $manifest
if ($drift.Ok) {
    Write-Host ("[OK] 无漂移：fingerprint={0} includes={1}" -f $generated.Fingerprint.Substring(0, 16), $generated.Counts.includes) -ForegroundColor Green
    exit 0
}

Write-Host '[FAIL] 产物与声明不一致：' -ForegroundColor Red
foreach ($reason in $drift.Reasons) { Write-Host "  $reason" -ForegroundColor Red }
exit 1
