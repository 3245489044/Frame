#requires -Version 7.0
<#
.SYNOPSIS
    UI 声明单源生成器（唯一入口 → ui.generated.json + ui.baseline.json + 期望指纹配置）。

.DESCRIPTION
    -Check  只读复算：解析入口 + 合成指纹 + 与磁盘产物逐字节比对（漂移 ⇒ 退出码 1）；
            并核对期望指纹配置（DF3）：缺失 = Unrecorded(config) exit 0；不一致 = Stale(config) exit 1。
    -Apply  写盘（唯一允许的写模式）。

    唯一编译点 = UiBundleCompiler.psm1；本脚本只做参数/退出码/汇总上报（不复制解析逻辑）。
    产物落点：Config\ui\dist\ui.generated.json（schema ui-declaration-v2）
              Config\ui\dist\ui.baseline.json （schema ui-baseline-v1）
              期望指纹配置：<DataRoot>\UI\ui.bundle.fingerprint.json（DF3/DF4：计算值只留产品一份）

.EXAMPLE
    pwsh Frame\PowerShellScript\Share\Ui\Generate-UiBundle.ps1 -Check
    pwsh Frame\PowerShellScript\Share\Ui\Generate-UiBundle.ps1 -Apply
#>
[CmdletBinding(DefaultParameterSetName = 'Check')]
param(
    [Parameter(ParameterSetName = 'Check')][switch]$Check,
    [Parameter(ParameterSetName = 'Apply')][switch]$Apply,
    # 期望指纹配置落点（缺省 = DataRoot 解析：-DataRoot → WF_DATA_ROOT → <repo>\Data）。
    [string]$FingerprintConfigPath = '',
    [string]$DataRoot = ''
)

$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'UiBundleCompiler.psm1') -Force

$root = Get-UiRepoRoot -Start $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($FingerprintConfigPath)) {
    $FingerprintConfigPath = Resolve-UiFingerprintConfigPath -Root $root -DataRoot $DataRoot
}
$manifest = Read-UiEntryManifest -Root $root

if ($manifest.Errors.Count -gt 0) {
    Write-Host '[FAIL] 入口清单不可判：' -ForegroundColor Red
    foreach ($e in $manifest.Errors) { Write-Host "  $e" -ForegroundColor Red }
    exit 1
}

$generated = New-UiGeneratedArtifact -Manifest $manifest
$baseline = New-UiBaselineArtifact -Manifest $manifest -Generated $generated

if ($Apply) {
    Write-UiBundleArtifacts -Manifest $manifest -Generated $generated -Baseline $baseline -FingerprintConfigPath $FingerprintConfigPath
    Write-Host ("[OK] includes={0} slots={1} tokens={2} materials={3} profiles={4} carriers={5} algorithm={6} fingerprint={7}" -f `
            $generated.Counts.includes, $generated.Counts.slots, $generated.Counts.tokens,
        $generated.Counts.materials, $generated.Counts.profiles, $generated.Counts.carriers,
        $generated.AlgorithmId, $generated.Fingerprint.Substring(0, 16)) -ForegroundColor Green
    exit 0
}

$drift = Test-UiBundleDrift -Manifest $manifest
$config = Test-UiFingerprintConfig -Path $FingerprintConfigPath -Fingerprint $generated.Fingerprint
$configRed = ($config.State -eq 'Mismatch' -or $config.State -eq 'Invalid')

if ($drift.Ok -and -not $configRed) {
    # 权威判据已绿；Data 缺失是 ⊥（不冒充通过，也不因 Data 缺失而红）。
    $color = if ($config.State -eq 'Missing') { 'DarkGray' } else { 'Green' }
    Write-Host ("[OK] 无漂移：algorithm={0} fingerprint={1} includes={2}；期望指纹配置 {3}（{4}）" -f `
            $generated.AlgorithmId, $generated.Fingerprint.Substring(0, 16), $generated.Counts.includes,
        $config.Verdict, $FingerprintConfigPath) -ForegroundColor $color
    exit 0
}

Write-Host '[FAIL] 产物与声明不一致：' -ForegroundColor Red
foreach ($reason in $drift.Reasons) { Write-Host "  $reason" -ForegroundColor Red }
if ($configRed) {
    Write-Host ("  [{0}] 期望指纹配置 ≠ 产品指纹（{1} ≠ {2}）：{3}" -f $config.Verdict, $config.Actual, $generated.Fingerprint, $FingerprintConfigPath) -ForegroundColor Red
}
exit 1
