<#
.SYNOPSIS
    启动 trace 门禁（Gate=LaunchTrace）—— K4 失败可复算：每次启动必留可复算日志。

.DESCRIPTION
    判据载体 = 契约 Trace 表 + 实跑产物（结构事实；禁读执行者叙述）：
      TR1 每份契约声明 Trace.Dir / Tee(stdout,stderr) / KeepDays>0
      TR2 执行体含 trace 写入锚点（Baseline.TraceContractAnchors）
      TR3 实跑 `--diagnose --no-pause` 后新增日志存在，且含全部 LogMarkers（头部可复算 + 阶段行 + 判定证据）
      TR4 实跑耗时 ≤ MaxSeconds
    静态判据单源 = LaunchContract.Test-LaunchTraceContract（本件与 Invoke-LaunchSelfTest T5 共用）。
    退出码：0 无违规 / 1 违规 / 2 前置缺失。
#>
[CmdletBinding()]
param([switch]$Check)

$ErrorActionPreference = 'Stop'

$repoRoot = & (Join-Path ([regex]::Match($PSScriptRoot, '^(.+?)\\(?:Frame|Projects|Environment)\\').Groups[1].Value) 'Frame\PowerShellScript\Baselines\Initialize-GateModule.ps1')
Import-Module (Join-Path $PSScriptRoot '..\..\..\Baselines\GateBaseline.psm1') -Force
Import-Module (Join-Path $PSScriptRoot '..\..\..\Share\Launch\LaunchContract.psm1') -Force -DisableNameChecking

$baseline = Import-GateBaseline -Name LaunchTrace

Write-Host ''
Write-Host '============================================================' -ForegroundColor Cyan
Write-Host '  启动 trace 守卫（LaunchTrace / K4 失败可复算）' -ForegroundColor Cyan
Write-Host '============================================================' -ForegroundColor Cyan

$violations = [System.Collections.Generic.List[string]]::new()

$executor = Join-Path $repoRoot ([string]$baseline.ExecutorRelative.Value)
if (-not (Test-Path -LiteralPath $executor)) {
    Write-Host ("  [FAIL] 执行体缺失: {0}" -f $executor) -ForegroundColor Red
    exit 2
}

$contracts = @(Get-LaunchContractList -RepoRoot $repoRoot)
if ($contracts.Count -eq 0) {
    Write-Host '  [FAIL] 无契约（trace 声明面缺失）' -ForegroundColor Red
    exit 2
}

$executorText = [System.IO.File]::ReadAllText($executor)
foreach ($file in $contracts) {
    $contract = Import-LaunchContract -Path $file.FullName
    $violations.AddRange([string[]]@(Test-LaunchTraceContract -ExecutorText $executorText -Contract $contract -Baseline $baseline -ContractFileName $file.Name))
}

# 实跑断言：--diagnose 也必须落日志（A3 的根因：失败没有日志）
$firstContract = Import-LaunchContract -Path $contracts[0].FullName
$product = [string]$firstContract['Product']
$traceRel = [string]$firstContract['Trace']['Dir']
$traceRoot = Join-Path (Join-Path $repoRoot $traceRel) $product

$before = @{}
if (Test-Path -LiteralPath $traceRoot) {
    foreach ($f in @(Get-ChildItem -LiteralPath $traceRoot -Filter '*.log' -File -ErrorAction SilentlyContinue)) { $before[$f.FullName] = $true }
}

$sw = [System.Diagnostics.Stopwatch]::StartNew()
& $executor -Product $product -RawArgs @($baseline.DiagnoseArgs.Value) | Out-Null
$rc = if ($null -eq $LASTEXITCODE) { 2 } else { [int]$LASTEXITCODE }
$sw.Stop()

if ($rc -ne 0) { $violations.Add(("[TR3] 诊断实跑未通过（exit={0}）；该次失败必须有日志可复算" -f $rc)) }
if ($sw.Elapsed.TotalSeconds -gt [double]$baseline.MaxSeconds.Value) {
    $violations.Add(("[TR4] 诊断实跑耗时 {0:N1}s > {1}s" -f $sw.Elapsed.TotalSeconds, [double]$baseline.MaxSeconds.Value))
}

$newLogs = @()
if (Test-Path -LiteralPath $traceRoot) {
    $newLogs = @(Get-ChildItem -LiteralPath $traceRoot -Filter '*.log' -File -ErrorAction SilentlyContinue | Where-Object { -not $before.ContainsKey($_.FullName) })
}
if ($newLogs.Count -eq 0) {
    $violations.Add("[TR3] 诊断实跑未新增 trace 日志（失败将不可复算）")
}
else {
    $latest = $newLogs | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $content = Get-Content -LiteralPath $latest.FullName -Raw -Encoding UTF8
    foreach ($marker in @($baseline.LogMarkers.Value)) {
        if ($content -notmatch [regex]::Escape([string]$marker)) {
            $violations.Add(("[TR3] trace 缺标记 '{0}'（{1}）" -f [string]$marker, $latest.Name))
        }
    }
    Write-Host ("  最近 trace: {0}" -f $latest.FullName) -ForegroundColor Gray
}

Write-Host ''
if ($violations.Count -gt 0) {
    Write-Host ("  [FAIL] 违规 {0} 项" -f $violations.Count) -ForegroundColor Red
    foreach ($v in $violations) { Write-Host ("         {0}" -f $v) -ForegroundColor DarkRed }
    if ($Check) { exit 1 }
    exit 0
}
Write-Host '  [OK] trace 可复算（头部 + 阶段 + 判定证据齐备）' -ForegroundColor Green
exit 0
