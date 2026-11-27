<#
.SYNOPSIS
    Locate-Batch —— 多符号批量定位（一次 git grep 遍历；替代逐符号递归枚举）
.DESCRIPTION
    为什么：单批「逐个符号 Get-ChildItem -Recurse | Select-String」= O(n) 次枚举（实测 30+ 次 / >70s），
    且绕过检索入口（ANTI-SHELL-LOCATE）。本件把 n 个符号压成**恰 1 次** git grep（多 -e = OR），
    再按行内文本归组为「符号 → 文件:行」表。

    判据载体 = 1 次 Find-GitMatch 调用（结构事实）+ 返回表；执行者叙述不参与。
    出口三态（AX.NoSilentOutlet）：
      命中        → 表 + 合计
      miss[]      → 显式未命中清单 + tried{repos,pathspec,untracked}（⊥ 不压平为「不存在」）
      search-face-dead → 正对照 0 命中 ⇒ 检索面失效（结论只能记 undetermined）
.PARAMETER Symbols
    符号（字面量；多值 = OR）。逗号/分号串按多值展开。
.PARAMETER PathSpec
    git pathspec 限界（默认沿用 Search-Repo 的扩展名表）。
.PARAMETER Json
    以 JSON 输出（机器消费：{ symbols: { name: [file:line] }, miss[], totals }）。
.PARAMETER FailOnMiss
    任一符号未命中 ⇒ 退出码 1（诊断用；不产 pass/fail 裁决）。
.EXAMPLE
    Invoke-Frame -Action locate-batch -Symbols CallGovernor,Resolve-CallAdmissibility,Write-CallOutcome
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string[]]$Symbols,
    [string[]]$PathSpec = @('*.cs', '*.json', '*.jsonc', '*.md', '*.ps1', '*.psm1', '*.ushar', '*.specs'),
    [string[]]$Repo = @('Frame', 'Projects'),
    [switch]$Untracked,
    [int]$MaxPerSymbol = 20,
    [switch]$Json,
    [switch]$FailOnMiss,
    # 正对照：检索面自证（0 命中时必须区分「符号不存在」与「检索面失效」）。
    [string]$PositiveControl = 'class '
)

# 检索核心单源（Find-GitMatch = git grep 唯一实现点）；只加载 Git 模块，避免全量加载器向 stdout 打印污染 JSON。
$gitModule = Join-Path $PSScriptRoot '..\..\Modules\Git\GitHelpers.psm1'
if (-not (Test-Path -LiteralPath $gitModule)) { Write-Error ("locate-batch: 检索模块缺失（{0}）" -f $gitModule); exit 2 }
Import-Module $gitModule -Force -DisableNameChecking

# 参数契约归一化（R2）：逗号/分号串按多值展开 + 去引号（pwsh -File 会把 'A','B' 连同引号整体传入）。
$Symbols = @($Symbols |
    ForEach-Object { [string]$_ -split '[,;]' } |
    ForEach-Object { $_.Trim().Trim('"').Trim("'") } |
    Where-Object { $_ } |
    Select-Object -Unique)
if ($Symbols.Count -eq 0) {
    if ($Json) { '{"symbols":{},"miss":[],"totals":{"hits":0,"symbols":0}}'; $global:LASTEXITCODE = 2; return }
    Write-Host 'locate-batch: Symbols 为空（归一化后无有效符号）' -ForegroundColor Yellow
    exit 2
}

# 定位 Main 根（脚本在 Frame\PowerShellScript\Share\Search\，上溯 4 级到 Main）
$mainRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)))

$table = [ordered]@{}
foreach ($s in $Symbols) { $table[$s] = [System.Collections.Generic.List[string]]::new() }
$miss = [System.Collections.Generic.List[string]]::new()
$perRepo = [ordered]@{}
$totalHits = 0
$liveProbe = 0

foreach ($r in @($Repo)) {
    $repoPath = Join-Path $mainRoot $r
    if (-not (Test-Path -LiteralPath $repoPath)) { continue }

    # 恰 1 次调用：git grep 多 -e（OR）⇒ 全符号一次遍历。
    $hits = @(Find-GitMatch -RepoRoot $repoPath -Pattern @($Symbols) -PathSpec $PathSpec `
            -Untracked:$Untracked -IgnoreCase -FixedStrings)
    $perRepo[$r] = @($hits).Count
    $totalHits += @($hits).Count

    foreach ($line in $hits) {
        $m = [regex]::Match([string]$line, '^(?<f>.+?):(?<n>\d+):(?<t>.*)$')
        if (-not $m.Success) { continue }
        $where = ('{0}:{1}' -f $r, $m.Groups['f'].Value) + ':' + $m.Groups['n'].Value
        $text = $m.Groups['t'].Value
        foreach ($s in $Symbols) {
            if ($text.IndexOf($s, [StringComparison]::OrdinalIgnoreCase) -lt 0) { continue }
            if ($table[$s].Count -ge $MaxPerSymbol) { continue }
            if (-not $table[$s].Contains($where)) { $table[$s].Add($where) }
        }
    }
}

foreach ($s in $Symbols) { if ($table[$s].Count -eq 0) { $miss.Add($s) } }

# 正对照（P5 出口完备）：0 命中不得直接读作「不存在」——先自证检索面可用。
if ($totalHits -eq 0) {
    $probeRepo = @($Repo | Where-Object { Test-Path -LiteralPath (Join-Path $mainRoot $_) } | Select-Object -First 1)
    if ($probeRepo.Count -gt 0) {
        $alive = @(Find-GitMatch -RepoRoot (Join-Path $mainRoot $probeRepo[0]) -Pattern @($PositiveControl) -PathSpec $PathSpec `
                -Untracked:$Untracked -IgnoreCase -FixedStrings)
        $liveProbe = @($alive).Count
    }
}

if ($Json) {
    $doc = [ordered]@{
        schema  = 'locate-batch-v1'
        symbols = [ordered]@{}
        miss    = @($miss)
        tried   = [ordered]@{ repos = @($Repo); pathspec = @($PathSpec); untracked = [bool]$Untracked }
        totals  = [ordered]@{
            hits = $totalHits; symbols = $Symbols.Count; miss = $miss.Count
            perRepo = $perRepo; positiveControl = $liveProbe
        }
    }
    foreach ($s in $Symbols) { $doc.symbols[$s] = @($table[$s]) }
    $doc | ConvertTo-Json -Depth 6
    $global:LASTEXITCODE = if ($FailOnMiss -and $miss.Count -gt 0) { 1 } else { 0 }
    return
}

Write-Host ("[locate-batch] 1 次遍历：符号 {0} / 命中 {1}" -f $Symbols.Count, $totalHits) -ForegroundColor Cyan
foreach ($s in $Symbols) {
    if ($table[$s].Count -eq 0) { Write-Host ("  未命中：{0}" -f $s) -ForegroundColor Yellow; continue }
    Write-Host ("  {0}（{1}）" -f $s, $table[$s].Count) -ForegroundColor White
    foreach ($w in $table[$s]) { Write-Host ("    - {0}" -f $w) -ForegroundColor Gray }
}
Write-Host ("  合计命中：{0}｜未命中 {1}" -f $totalHits, $miss.Count) -ForegroundColor Gray
if ($miss.Count -gt 0) {
    $tried = ("repos={0}; pathspec={1}; untracked={2}" -f (@($Repo) -join ','), (@($PathSpec) -join ','), [bool]$Untracked)
    Write-Host ("  verdict=undetermined（≠不存在）：{0}｜已试：{1}" -f (@($miss) -join ', '), $tried) -ForegroundColor Yellow
    if ($totalHits -eq 0) {
        if ($liveProbe -eq 0) { Write-Host "  [search-face-dead] 正对照 '$PositiveControl' 亦 0 命中 ⇒ 检索面失效（禁止写「不存在」）" -ForegroundColor Red }
        else { Write-Host "  [search-face-ok] 正对照 $liveProbe 命中 ⇒ 检索面可用；0 命中不得解释为「不存在」" -ForegroundColor Yellow }
    }
}
if ($FailOnMiss -and $miss.Count -gt 0) { exit 1 }
exit 0
