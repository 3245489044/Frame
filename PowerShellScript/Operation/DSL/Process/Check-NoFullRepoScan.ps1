#requires -Version 7.0
<#
.SYNOPSIS
    构建链路递归扫描棘轮门（NoFullRepoScan）。

.DESCRIPTION
    F0：当前存量登记为 Debt 基线，只拦上涨、未登记命中与基线失真；实际低于基线只在 -Detail 可见。
    -Final（F5）：实际总命中必须为 0；唯一例外是受控 bootstrap：
      Projects/BuildFramework/BuildFact/Rebuild-BuildFactStore.ps1（文件级白名单，当前尚不存在）。

    扫描面严格为：
      Projects/BuildFramework
      Frame/PowerShellScript/Share/BuildGeneration
      Frame/PowerShellScript/Share/AssemblyClosure
      Frame/PowerShellScript/Operation/DSL/Meta/Check-GenerationFace.ps1（显式加入，若存在）

    递归命中按文件原始文本计数，正则与设计单 §11 一致：
      Get-ChildItem\s+[^\r\n]*-Recurse|EnumerateFiles\(|SearchOption\.AllDirectories|GetDirectories\(

    本脚本只用 Get-GateFiles 取源文件，不在运行期递归枚举源文件。
    模式：默认报告；-Check 违规退出 1；-Detail 输出逐文件实际/基线；-Json 机器可读；
          -SelfTest 仅用合成文本验证同一谓词，不扫描仓库。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check,
    [switch]$Detail,
    [switch]$SelfTest,
    [switch]$Final,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'

$__repoRoot = & (Join-Path ([regex]::Match($PSScriptRoot, '^(.+?)\\(?:Frame|Projects|Environment)\\').Groups[1].Value) 'Frame\PowerShellScript\Baselines\Initialize-GateModule.ps1')
$ctx = New-GateContext -ScriptRoot $PSScriptRoot -Root $Root -Check:$Check -Detail:$Detail -Json:$Json -Key 'NoFullRepoScan'
$repoRoot = $ctx.Root
$violations = $ctx.Violations

Import-Module (Join-Path $repoRoot 'Frame\PowerShellScript\Baselines\GateBaseline.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $repoRoot 'Frame\PowerShellScript\Baselines\GateFileIndex.psm1') -Force -DisableNameChecking

# 与基线复算/负对照共用的唯一命中谓词；对原始文本的全部匹配计数。
$scanPattern = 'Get-ChildItem\s+[^\r\n]*-Recurse|EnumerateFiles\(|SearchOption\.AllDirectories|GetDirectories\('
$testScanText = {
    param([string]$Text)
    return [regex]::IsMatch([string]$Text, $scanPattern)
}
$countScanText = {
    param([string]$Text)
    return [int]([regex]::Matches([string]$Text, $scanPattern)).Count
}
$ordinaryPattern = 'Get-ChildItem\b(?![^\r\n]*-Recurse)'

if ($SelfTest) {
    foreach ($issue in @(Assert-GateControls -Label 'NoFullRepoScan' -Cases @(
        @{
            Id        = 'S1'
            Predicate = $testScanText
            Good      = 'Get-ChildItem -LiteralPath $fixedDir -Filter "*.json" -File'
            Bad       = 'Get-ChildItem -LiteralPath $root -Recurse -File'
        },
        @{
            Id        = 'S2'
            Predicate = $testScanText
            Good      = '$files = Get-ChildItem -LiteralPath $fixedDir'
            Bad       = '$items = $directory.EnumerateFiles()'
        },
        @{
            Id        = 'S3'
            Predicate = $testScanText
            Good      = '[IO.Directory]::GetFiles($fixedPath)'
            Bad       = '[IO.Directory]::GetDirectories($root)'
        },
        @{
            Id        = 'S4'
            Predicate = $testScanText
            Good      = '[IO.Directory]::GetFiles($fixedPath, "*.json")'
            Bad       = '[IO.Directory]::GetFiles($root, "*", SearchOption.AllDirectories)'
        }
    ))) { $violations.Add([string]$issue) }

    # 计数口径自证：同一行两处匹配必须计 2，合法非递归样本必须计 0。
    $countProbe = 'Get-ChildItem $a -Recurse; $d.EnumerateFiles()'
    if ((& $countScanText $countProbe) -ne 2) {
        Add-GateViolation 'S5' '原始文本计数自证失败（递归 + EnumerateFiles 应计 2）' -Violations $violations
    }
    if ((& $countScanText 'Get-ChildItem -LiteralPath $fixedDir -File') -ne 0) {
        Add-GateViolation 'S5' '非递归 Get-ChildItem 被误计为递归扫描' -Violations $violations
    }

    Write-GateVerdict -Violations $violations -Check -Key 'NoFullRepoScan' -Hint 'SelfTest 不扫描仓库；负样本必须被同一命中谓词捕获。'
    return
}

$baseline = $null
try {
    $baseline = Import-GateBaseline -Name 'FullScanBaseline'
} catch {
    Add-GateViolation 'B0' ("基线不可解析：{0}" -f $_.Exception.Message) -Violations $violations
    Write-GateVerdict -Violations $violations -Check:$Check -Json:$Json -Key 'NoFullRepoScan'
    return
}

if ([string]$baseline.Schema -ne 'gate-baseline-v1' -or [string]$baseline.Gate -ne 'NoFullRepoScan') {
    Add-GateViolation 'B1' ("基线 Schema/Gate 不匹配：Schema='{0}' Gate='{1}'" -f $baseline.Schema, $baseline.Gate) -Violations $violations
}

$repoPrefix = $repoRoot.Replace('\', '/').TrimEnd('/') + '/'
$relativePath = {
    param([string]$Path)
    $full = [IO.Path]::GetFullPath($Path).Replace('\', '/')
    if ($full.StartsWith($repoPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $full.Substring($repoPrefix.Length)
    }
    return $full
}

# 基线结构 fail-closed：Total/Files 必填，逐行 Origin/Owner/FlipBy/DueWhen 不得缺。
$baselineFiles = @()
$baselineByPath = [System.Collections.Generic.Dictionary[string, int]]::new([System.StringComparer]::OrdinalIgnoreCase)
$registeredSum = 0
if ($null -eq $baseline.Total -or $null -eq $baseline.Files) {
    Add-GateViolation 'B2' '基线缺 Total 或 Files（禁隐式空基线）' -Violations $violations
} else {
    if ([string]$baseline.Total.Origin -ne 'Debt' -or [string]::IsNullOrWhiteSpace([string]$baseline.Total.DueWhen)) {
        Add-GateViolation 'B2' 'Total 必须 Origin=Debt 且 DueWhen 非空' -Violations $violations
    }
    $index = 0
    foreach ($row in @($baseline.Files)) {
        $index++
        $path = ([string]$row.Path).Replace('\', '/')
        $value = 0
        if (-not [int]::TryParse([string]$row.Value, [ref]$value) -or $value -lt 0) {
            Add-GateViolation 'B3' ("Files[{0}] Value 非法：'{1}'" -f $index, $row.Value) -Violations $violations
            continue
        }
        if ([string]::IsNullOrWhiteSpace($path)) {
            Add-GateViolation 'B3' ("Files[{0}] 缺 Path" -f $index) -Violations $violations
            continue
        }
        if ([string]$row.Origin -ne 'Debt') {
            Add-GateViolation 'B3' ("{0}：Origin 必须为 Debt（实际 '{1}'）" -f $path, $row.Origin) -Violations $violations
        }
        foreach ($field in @('Owner', 'FlipBy', 'DueWhen')) {
            if ([string]::IsNullOrWhiteSpace([string]$row.$field)) {
                Add-GateViolation 'B3' ("{0}：缺 {1}" -f $path, $field) -Violations $violations
            }
        }
        if ($baselineByPath.ContainsKey($path)) {
            Add-GateViolation 'B3' ("{0}：Files 路径重复登记" -f $path) -Violations $violations
            continue
        }
        $baselineByPath.Add($path, $value)
        $registeredSum += $value
        $baselineFiles += [pscustomobject]@{ Path = $path; Baseline = $value; FlipBy = [string]$row.FlipBy; Owner = [string]$row.Owner }
    }
    $totalValue = -1
    if (-not [int]::TryParse([string]$baseline.Total.Value, [ref]$totalValue) -or $totalValue -lt 0) {
        Add-GateViolation 'B4' ("Total.Value 非法：'{0}'" -f $baseline.Total.Value) -Violations $violations
    } elseif ($totalValue -ne $registeredSum) {
        Add-GateViolation 'B4' ("Total={0} 与 Files 合计 {1} 不守恒（改计数必须同步两处）" -f $totalValue, $registeredSum) -Violations $violations
    }
}

$scanRoots = @(
    'Projects\BuildFramework',
    'Frame\PowerShellScript\Share\BuildGeneration',
    'Frame\PowerShellScript\Share\AssemblyClosure'
)
$files = [System.Collections.Generic.List[string]]::new()
foreach ($relativeRoot in $scanRoots) {
    $rootPath = Join-Path $repoRoot $relativeRoot
    if (-not (Test-Path -LiteralPath $rootPath -PathType Container)) {
        Add-GateViolation 'P1' ("扫描根缺失：{0}" -f $relativeRoot) -Violations $violations
        continue
    }
    foreach ($file in @(Get-GateFiles -Root $rootPath -Extension ps1, psm1 -IncludeBuildOutput)) { $files.Add($file) }
}
$generationFace = Join-Path $repoRoot 'Frame\PowerShellScript\Operation\DSL\Meta\Check-GenerationFace.ps1'
if (Test-Path -LiteralPath $generationFace -PathType Leaf) { $files.Add($generationFace) }
$files = @($files | Sort-Object -Unique)

if ($files.Count -lt 1) {
    Add-GateViolation 'P2' '扫描面源文件数 = 0（面坍缩，不可判定）' -Violations $violations
}

$whitelist = 'Projects/BuildFramework/BuildFact/Rebuild-BuildFactStore.ps1'
$actualByPath = [System.Collections.Generic.Dictionary[string, int]]::new([System.StringComparer]::OrdinalIgnoreCase)
$hitRows = [System.Collections.Generic.List[object]]::new()
$actualTotal = 0
$ordinaryTotal = 0
$readableTotal = 0
$examinedTotal = 0
foreach ($file in $files) {
    $relative = & $relativePath $file
    if ($relative -ieq $whitelist) { continue }
    $examinedTotal++
    $text = [string][IO.File]::ReadAllText($file)
    $readableTotal++
    $count = & $countScanText $text
    $ordinaryTotal += [regex]::Matches($text, $ordinaryPattern).Count
    if ($count -le 0) { continue }
    $actualTotal += $count
    $actualByPath[$relative] = $count
    $baselineValue = if ($baselineByPath.ContainsKey($relative)) { $baselineByPath[$relative] } else { $null }
    $hitRows.Add([pscustomobject]@{
        Path     = $relative
        Actual   = $count
        Baseline = $baselineValue
        Delta    = if ($null -eq $baselineValue) { $count } else { $count - $baselineValue }
    })
}

# 正对照：普通非递归 Get-ChildItem 必须仍可见，防扫描面/扩展名/读取链路坍缩。
if ($ordinaryTotal -lt 1) {
    Add-GateViolation 'P3' '扫描面普通 Get-ChildItem 命中 = 0（面坍缩，递归命中 0 不可信）' -Violations $violations
}
if ($readableTotal -ne $examinedTotal) {
    Add-GateViolation 'P4' ("可读源文件 {0} / 应检文件 {1}（存在不可读件，不可判定）" -f $readableTotal, $examinedTotal) -Violations $violations
}

$baselineTotal = if ($null -ne $baseline.Total) { [int]$baseline.Total.Value } else { 0 }

if ($Final) {
    if ($actualTotal -ne 0) {
        Add-GateViolation 'F1' ("-Final 要求实际总命中 = 0（白名单 {0} 除外）；实际 {1}" -f $whitelist, $actualTotal) -Violations $violations
    }
    foreach ($row in $hitRows) {
        Add-GateViolation 'F1' ("{0}：终态命中 {1}" -f $row.Path, $row.Actual) -Violations $violations
    }
} else {
    if ($actualTotal -gt $baselineTotal) {
        Add-GateViolation 'R1' ("实际总命中 {0} > 基线 Total {1}（只降不升；新增 {2}）" -f $actualTotal, $baselineTotal, ($actualTotal - $baselineTotal)) -Violations $violations
    }
    foreach ($path in $actualByPath.Keys) {
        $actual = $actualByPath[$path]
        if (-not $baselineByPath.ContainsKey($path)) {
            Add-GateViolation 'R2' ("未登记命中文件：{0} = {1} 处（须迁移消除；若确属存量则同步基线并说明 Owner/FlipBy/DueWhen）" -f $path, $actual) -Violations $violations
            continue
        }
        $expected = $baselineByPath[$path]
        if ($actual -gt $expected) {
            Add-GateViolation 'R3' ("{0}：实际 {1} > 基线 {2}（+{3}；禁止上涨）" -f $path, $actual, $expected, ($actual - $expected)) -Violations $violations
        }
    }
}

# 基线中已无命中的文件不判红；Detail 标记可销账，避免“债务已还仍占名册”不可见。
$detailRows = [System.Collections.Generic.List[object]]::new()
foreach ($entry in $baselineFiles) {
    $actual = if ($actualByPath.ContainsKey($entry.Path)) { $actualByPath[$entry.Path] } else { 0 }
    $detailRows.Add([pscustomobject]@{
        Path     = $entry.Path
        Actual   = $actual
        Baseline = $entry.Baseline
        Delta    = $actual - $entry.Baseline
        FlipBy   = $entry.FlipBy
        Owner    = $entry.Owner
    })
}
foreach ($path in $actualByPath.Keys) {
    if ($baselineByPath.ContainsKey($path)) { continue }
    $detailRows.Add([pscustomobject]@{
        Path = $path; Actual = $actualByPath[$path]; Baseline = 0; Delta = $actualByPath[$path]; FlipBy = '未登记'; Owner = ''
    })
}

if ($Detail -and -not $Json) {
    Write-Host ""
    Write-Host ("  NoFullRepoScan 扫描面：{0} 件；实际 {1} / 基线 {2}；普通 GCI 对照 {3}" -f $files.Count, $actualTotal, $baselineTotal, $ordinaryTotal) -ForegroundColor Gray
    foreach ($row in @($detailRows | Sort-Object Path)) {
        $color = if ($row.Delta -gt 0) { 'Yellow' } elseif ($row.Delta -lt 0) { 'DarkGreen' } else { 'DarkGray' }
        Write-Host ("    {0} actual={1} baseline={2} delta={3} flip={4}" -f $row.Path, $row.Actual, $row.Baseline, $row.Delta, $row.FlipBy) -ForegroundColor $color
    }
    $stats = Get-GateFileStats
    Write-Host ("  GateFileIndex：source={0} files={1} ms={2}" -f $stats.Source, $stats.Files, $stats.Ms) -ForegroundColor DarkGray
}

$actual = [ordered]@{
    total         = $actualTotal
    baselineTotal = $baselineTotal
    fileCount     = $files.Count
    hitFiles      = $hitRows.Count
    ordinaryGci   = $ordinaryTotal
    files         = @($detailRows | Sort-Object Path)
    final         = [bool]$Final
    whitelist     = $whitelist
}

Write-GateVerdict -Violations $violations -Check:$Check -Json:$Json -Actual $actual -Key 'NoFullRepoScan' `
    -Hint 'F0/F2 只拦新增与未登记命中；实际下降请在 -Detail 复核并于后续基线销账。-Final（F5）要求总命中 0。' `
    -Repro 'pwsh -NoProfile -File Frame\PowerShellScript\Operation\DSL\Process\Check-NoFullRepoScan.ps1 -Check -Detail'
