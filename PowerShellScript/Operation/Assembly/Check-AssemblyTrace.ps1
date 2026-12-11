#requires -Version 7.0
<#
.SYNOPSIS
    装配单元 trace 覆盖率门禁（B0 判据载体：毫秒账必须覆盖 100% 声明单元）。

.DESCRIPTION
    输入 = `AgentComposition_unit_trace` artifact（由 Agent.Launcher 的 AssemblyTelemetry 落盘）。
    判据（结构事实，可复算）：
      ① D 段 17 步、会话 14 步、节点域 13 项、装配段 8 项、相位步骤 5 项各自计数 = 声明值；
      ② 单元 id 无重复（duplicates=0）；
      ③ artifact 存在（缺失 ⇒ 不可判定，退出码 2，不得当通过）。
    负对照（-SelfTest）：缺一条 D 步必须判红；完整样本必须判绿。

.EXAMPLE
    Frame\PowerShellScript\Operation\Assembly\Check-AssemblyTrace.ps1 -Check
#>
[CmdletBinding()]
param(
    [string]$Path = '',
    [switch]$Check,
    [switch]$SelfTest,
    [int]$ExpectD = 17,
    [int]$ExpectConv = 14,
    [int]$ExpectNode = 13,
    [int]$ExpectSegment = 8,
    [int]$ExpectPhase = 5
)

$ErrorActionPreference = 'Stop'

$segmentIds = @(
    'FrameworkSegmentA', 'FrameworkSegmentB', 'FrameworkSegmentC', 'FrameworkSegmentD',
    'FrameworkSegmentD.Operations', 'FrameworkSegmentE', 'FrameworkSegmentF', 'FrameworkSegmentG'
)
$phaseIds = @('Boot', 'Bind', 'Assemble.Wiring', 'Assemble.FromAssembly', 'Publish')

function Get-TraceFacts {
    param([string[]]$Lines)

    $ids = [System.Collections.Generic.List[string]]::new()
    $declaredDuplicates = 0
    foreach ($line in $Lines) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        if ($line.StartsWith('#')) {
            if ($line -match 'duplicates=(\d+)') { $declaredDuplicates = [int]$Matches[1] }
            continue
        }
        $parts = $line.Split('|')
        if ($parts.Count -lt 5) { continue }
        $ids.Add($parts[0])
    }

    $unique = @($ids | Sort-Object -Unique)
    return [pscustomobject]@{
        UniqueIds          = $unique
        DuplicateIdCount   = ($ids.Count - $unique.Count)
        DeclaredDuplicates = $declaredDuplicates
        D                  = @($unique | Where-Object { $_ -like 'step_d_*' }).Count
        Conv               = @($unique | Where-Object { $_ -like 'conv/*' }).Count
        Node               = @($unique | Where-Object { $_ -like 'node-domain:*' }).Count
        Segment            = @($unique | Where-Object { $segmentIds -contains $_ }).Count
        Phase              = @($unique | Where-Object { $phaseIds -contains $_ }).Count
    }
}

function Test-Artifact {
    param([string]$Text, [switch]$Quiet)

    $facts = Get-TraceFacts -Lines ($Text -split "`r?`n")
    $checks = @(
        @{ Name = 'd';       Actual = $facts.D;       Expect = $ExpectD }
        @{ Name = 'conv';    Actual = $facts.Conv;    Expect = $ExpectConv }
        @{ Name = 'node';    Actual = $facts.Node;    Expect = $ExpectNode }
        @{ Name = 'segment'; Actual = $facts.Segment; Expect = $ExpectSegment }
        @{ Name = 'phase';   Actual = $facts.Phase;   Expect = $ExpectPhase }
    )

    $bad = @()
    foreach ($c in $checks) {
        if ($c.Actual -ne $c.Expect) { $bad += "$($c.Name)=$($c.Actual)/$($c.Expect)" }
    }
    if ($facts.DuplicateIdCount -gt 0) { $bad += "duplicateIds=$($facts.DuplicateIdCount)" }
    if ($facts.DeclaredDuplicates -gt 0) { $bad += "declaredDuplicates=$($facts.DeclaredDuplicates)" }

    if (-not $Quiet) {
        Write-Host ("[assembly-trace] units={0} d={1}/{2} conv={3}/{4} node={5}/{6} segment={7}/{8} phase={9}/{10} duplicates={11}" -f `
                $facts.UniqueIds.Count, $facts.D, $ExpectD, $facts.Conv, $ExpectConv, $facts.Node, $ExpectNode, `
                $facts.Segment, $ExpectSegment, $facts.Phase, $ExpectPhase, $facts.DuplicateIdCount)
        foreach ($line in @(($Text -split "`r?`n") | Where-Object { $_ -match '^# \d+\. ' } | Select-Object -First 5)) {
            Write-Host ("[assembly-trace] " + $line)
        }
        if ($bad.Count -gt 0) {
            Write-Host ("[assembly-trace] FAIL: " + ($bad -join '; ')) -ForegroundColor Red
        }
    }

    return ($bad.Count -eq 0)
}

if ($SelfTest) {
    $good = [System.Collections.Generic.List[string]]::new()
    $good.Add('# AgentComposition_unit_trace generation=0 units=0 duplicates=0')
    foreach ($id in $phaseIds) { $good.Add("$id|Required|Eager|1|ok|0|0|1500|0||") }
    foreach ($id in $segmentIds) { $good.Add("$id|Required|Eager|1|ok|0|0|1000|0||") }
    1..17 | ForEach-Object { $good.Add("step_d_x$_|Required|Eager|1|ok|0|0|300|0||") }
    1..14 | ForEach-Object { $good.Add("conv/x$_|Required|Eager|1|ok|0|0|300|0||") }
    1..13 | ForEach-Object { $good.Add("node-domain:x$_|Required|Eager|1|ok|0|0|800|0||") }

    $goodText = ($good -join "`n")
    # 负对照：删掉首条 D 步（其余不变）
    $badText = (($good | Where-Object { $_ -notlike 'step_d_x1|*' }) -join "`n")

    $goodOk = Test-Artifact -Text $goodText -Quiet
    $badOk = -not (Test-Artifact -Text $badText -Quiet)

    if ($goodOk -and $badOk) {
        Write-Host '[assembly-trace] self-test PASS（完整样本绿 / 缺一条判红）' -ForegroundColor Green
        exit 0
    }

    Write-Host ("[assembly-trace] self-test FAIL（good={0} badRejected={1}）" -f $goodOk, $badOk) -ForegroundColor Red
    exit 1
}

if ([string]::IsNullOrWhiteSpace($Path)) {
    $repoRoot = Split-Path (Split-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) -Parent) -Parent
    $artifactRoot = Join-Path $repoRoot 'Data\Logs\artifacts'
    if (-not (Test-Path -LiteralPath $artifactRoot)) {
        Write-Host "[assembly-trace] 不可判定：artifact 根不存在（$artifactRoot）" -ForegroundColor Yellow
        exit 2
    }

    $latest = Get-ChildItem -LiteralPath $artifactRoot -Recurse -File -Filter '*AgentComposition_unit_trace*' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ($null -eq $latest) {
        Write-Host '[assembly-trace] 不可判定：未找到 AgentComposition_unit_trace artifact（ASSEMBLY_TRACE=off？）' -ForegroundColor Yellow
        exit 2
    }
    $Path = $latest.FullName
}

if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
    Write-Host "[assembly-trace] 不可判定：artifact 不存在（$Path）" -ForegroundColor Yellow
    exit 2
}

$text = Get-Content -LiteralPath $Path -Raw
Write-Host "[assembly-trace] artifact=$Path"
if (Test-Artifact -Text $text) {
    Write-Host '[assembly-trace] PASS' -ForegroundColor Green
    exit 0
}

Write-Host '[assembly-trace] FAIL（trace 覆盖不足 ⇒ ANTI-INERT-CALLSITE 同族：接线存在但未落账）' -ForegroundColor Red
exit 1

