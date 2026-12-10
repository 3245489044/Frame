#requires -Version 5.1
<#
.SYNOPSIS
    UI 运行期契约门禁（超时单源 / 结局单源 / 弃置守卫存在）。
.DESCRIPTION
    判据（结构事实；不读执行者叙述）：
      C1 超时单源：UI 消费面（FrontEndDriven Hosting / BackEndDriven CommandExecution / HtmlViewer Transport / SurfaceHosting）
         内 `FromSeconds(30)` / `30_000` / `30000` 命中 = 0（唯一声明点 = Modules\Foundations\Threading\Time\UiTimeouts.cs）。
      C2 层级不变式：UiTimeouts.cs 内 AfterLoad(30s) < CommandHang(45s)，且存在 Validate() 实现与调用点。
      C3 结局单源：OutcomeMapping.cs 存在，且对 TimeoutOutcome / BoundedRunOutcomeKind 的每个成员都有显式映射。
      C5 弃置守卫存在：UiSettlement 定义在 Threading\Wait；LoadSystem 内 TryWrite / TryWriteSuccess 调用点 >= 1。
      E  负对照：合成违规样本必须被同一判据函数命中（防判据空转）。
.PARAMETER Root
    仓库根（缺省由脚本位置上溯四级：Frame\PowerShellScript\Modules\Ui → 仓库根）。
.PARAMETER Check
    校验模式：存在违规 → 退出码 1（缺省 = 报告模式，退出码 0）。
.PARAMETER SelfTest
    只跑负对照：三条合成违规必须全部判红。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
}

$timeoutsFile = Join-Path $Root 'Frame\CsharpPrj\Modules\Foundations\Threading\Time\UiTimeouts.cs'
$mappingFile = Join-Path $Root 'Frame\CsharpPrj\Modules\Foundations\Threading\Wait\OutcomeMapping.cs'
$settlementFile = Join-Path $Root 'Frame\CsharpPrj\Modules\Foundations\Threading\Wait\UiSettlement.cs'
$loadSystemFile = Join-Path $Root 'Frame\CsharpPrj\Operation\BackEndDriven\CommandExecution\CommandSystems.cs'
$consumerRoots = @(
    (Join-Path $Root 'Frame\CsharpPrj\Operation\FrontEndDriven\Hosting'),
    (Join-Path $Root 'Frame\CsharpPrj\Operation\BackEndDriven\CommandExecution'),
    (Join-Path $Root 'Frame\CsharpPrj\Plate\HtmlViewer\Html\Transport'),
    (Join-Path $Root 'Frame\CsharpPrj\Strategy\SurfaceHosting')
)

$literalPattern = 'FromSeconds\(30\)|FromMilliseconds\(30_000\)|\b30_000\b|\b30000\b'

# 判据函数（负对照与实扫共用同一实现）
function Get-TimeoutLiteralHits([string]$text) {
    return @([regex]::Matches($text, $literalPattern)).Count
}

function Get-HierarchyViolation([string]$text) {
    function Read-Seconds([string]$name) {
        $m = [regex]::Match($text, "$name\s*=\s*TimeSpan\.FromSeconds\((\d+)\)")
        if (-not $m.Success) { return $null }
        return [int]$m.Groups[1].Value
    }
    $after = Read-Seconds 'AfterLoad'
    $hang = Read-Seconds 'CommandHang'
    if ($null -eq $after -or $null -eq $hang) { return 'AfterLoad/CommandHang 声明缺失（无法复算层级）' }
    if ($after -ge $hang) { return "AfterLoad(${after}s) 必须 < CommandHang(${hang}s)" }
    return $null
}

function Get-OutcomeMapGaps([string]$mappingText, [string]$enumText) {
    $gaps = @()
    $enumNames = @('TimeoutOutcome', 'BoundedRunOutcomeKind')
    foreach ($enumName in $enumNames) {
        $block = [regex]::Match($enumText, "enum\s+$enumName\s*\{(?<body>[^}]*)\}")
        if (-not $block.Success) { $gaps += "未找到 enum $enumName"; continue }
        $members = [regex]::Matches($block.Groups['body'].Value, '(?m)^\s*([A-Za-z_][A-Za-z0-9_]*)') |
            ForEach-Object { $_.Groups[1].Value }
        foreach ($member in $members) {
            if ($mappingText -notmatch "\b$enumName\.$member\b") { $gaps += "映射缺口：$enumName.$member" }
        }
    }
    return $gaps
}

# ---------------- E 负对照 ----------------
$selfTestFailures = @()
if ((Get-TimeoutLiteralHits 'var t = TimeSpan.FromSeconds(30);') -eq 0) { $selfTestFailures += 'C1 负对照未命中' }
if ($null -eq (Get-HierarchyViolation 'public static readonly TimeSpan AfterLoad = TimeSpan.FromSeconds(60); public static readonly TimeSpan CommandHang = TimeSpan.FromSeconds(45);')) {
    $selfTestFailures += 'C2 负对照未命中'
}
$fakeEnum = 'enum TimeoutOutcome { Completed, TimedOut, Ghost }'
if ((Get-OutcomeMapGaps 'TimeoutOutcome.Completed TimeoutOutcome.TimedOut' $fakeEnum).Count -eq 0) {
    $selfTestFailures += 'C3 负对照未命中'
}

if ($SelfTest) {
    if ($selfTestFailures.Count -gt 0) {
        foreach ($f in $selfTestFailures) { Write-Host "[SELFTEST-FAIL] $f" -ForegroundColor Red }
        exit 1
    }
    Write-Host '[SELFTEST-PASS] C1/C2/C3 负对照均判红' -ForegroundColor Green
    exit 0
}

# ---------------- 实扫 ----------------
$violations = [System.Collections.Generic.List[string]]::new()

if (-not (Test-Path $timeoutsFile)) { $violations.Add("[C1] 缺少超时账本：$timeoutsFile") }
if (-not (Test-Path $mappingFile)) { $violations.Add("[C3] 缺少结局映射：$mappingFile") }
if (-not (Test-Path $settlementFile)) { $violations.Add("[C5] 缺少弃置守卫：$settlementFile") }

foreach ($consumerRoot in $consumerRoots) {
    if (-not (Test-Path $consumerRoot)) { continue }
    $files = @(Get-ChildItem -LiteralPath $consumerRoot -Recurse -File -Filter *.cs |
        Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' })
    foreach ($file in $files) {
        $text = Get-Content -LiteralPath $file.FullName -Raw
        $hits = Get-TimeoutLiteralHits $text
        if ($hits -gt 0) {
            $violations.Add("[C1] $($file.Name) 出现 $hits 处 30s 字面量（唯一声明点 = UiTimeouts.cs）")
        }
    }
}

if (Test-Path $timeoutsFile) {
    $timeoutsText = Get-Content -LiteralPath $timeoutsFile -Raw
    $hierarchy = Get-HierarchyViolation $timeoutsText
    if ($hierarchy) { $violations.Add("[C2] $hierarchy") }
    if ($timeoutsText -notmatch 'static\s+void\s+Validate\s*\(') { $violations.Add('[C2] UiTimeouts 缺少 Validate() 实现') }
    $validateCallers = @(Get-ChildItem -LiteralPath (Join-Path $Root 'Frame\CsharpPrj\Modules\Foundations\Threading') -Recurse -File -Filter *.cs |
        Where-Object { $_.FullName -ne $timeoutsFile } |
        Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match 'UiTimeouts\.Validate\s*\(' })
    if ($validateCallers.Count -eq 0) { $violations.Add('[C2] UiTimeouts.Validate() 无调用点（装配期断言未接线）') }
}

if ((Test-Path $mappingFile) -and (Test-Path $timeoutsFile)) {
    $enumFiles = @(
        (Join-Path $Root 'Frame\CsharpPrj\Modules\Foundations\Threading\Time\TimeoutResult.cs'),
        (Join-Path $Root 'Frame\CsharpPrj\Modules\Foundations\Threading\Bounded\BoundedRun.cs')
    )
    $enumText = ($enumFiles | Where-Object { Test-Path $_ } | ForEach-Object { Get-Content -LiteralPath $_ -Raw }) -join "`n"
    $mappingText = Get-Content -LiteralPath $mappingFile -Raw
    foreach ($gap in (Get-OutcomeMapGaps $mappingText $enumText)) {
        $violations.Add("[C3] $gap")
    }
}

if ((Test-Path $loadSystemFile) -and (Test-Path $settlementFile)) {
    $loadText = Get-Content -LiteralPath $loadSystemFile -Raw
    $settlementUses = @([regex]::Matches($loadText, 'settlement\.(TryWrite|TryWriteSuccess)\s*\(')).Count
    if ($settlementUses -lt 1) { $violations.Add('[C5] LoadSystem 未接线弃置守卫（TryWrite/TryWriteSuccess 调用点 = 0）') }
}

# ---------------- 报告 ----------------
if ($violations.Count -eq 0) {
    Write-Host '[PASS] UiRuntimeContract：C1/C2/C3/C5 全绿' -ForegroundColor Green
    exit 0
}

foreach ($v in $violations) { Write-Host $v -ForegroundColor Red }
Write-Host ("[UI-RUNTIME-CONTRACT] violations={0}" -f $violations.Count) -ForegroundColor Red
if ($Check) { exit 1 }
exit 0
