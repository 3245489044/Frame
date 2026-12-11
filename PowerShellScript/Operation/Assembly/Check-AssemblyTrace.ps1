#requires -Version 7.0
<#
.SYNOPSIS
    装配单元 trace 覆盖率门禁（判据 = 声明集 vs trace 集的身份比对）。

.DESCRIPTION
    输入 = `AgentComposition_unit_trace` artifact（由 Agent.Launcher 的 AssemblyTelemetry 落盘）。
    artifact 自带声明集（`#decl|<id>` / `#declf|<prefix>`），**门禁不再内置任何清单或计数**：
      ① 声明集中每个单元都必须在 trace 中出现（缺失 ⇒ 判红）；
      ② trace 中不得出现未声明单元（缺省只告警：家族运行时实例/跨代残留；-Check 严格模式下判红）；
      ③ 同一单元不得重复落账（duplicates=0）。
    artifact 无声明集（旧格式/ASSEMBLY_TRACE=off）⇒ 不可判定，退出码 2（不得当通过）。

.EXAMPLE
    Frame\PowerShellScript\Operation\Assembly\Check-AssemblyTrace.ps1 -Check
#>
[CmdletBinding()]
param(
    [string]$Path = '',
    [switch]$Check,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'

function Get-TraceFacts {
    param([string[]]$Lines)

    $declared = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $families = [System.Collections.Generic.List[string]]::new()
    $traced = [System.Collections.Generic.List[string]]::new()
    $declaredDuplicates = 0
    $hasDeclarations = $false

    foreach ($line in $Lines) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        if ($line.StartsWith('#')) {
            if ($line -match 'duplicates=(\d+)') { $declaredDuplicates = [int]$Matches[1] }
            if ($line.StartsWith('#decl|')) {
                $hasDeclarations = $true
                [void]$declared.Add($line.Substring(6).Trim())
            }
            elseif ($line.StartsWith('#declf|')) {
                $hasDeclarations = $true
                $families.Add($line.Substring(7).Trim())
            }
            continue
        }

        $parts = $line.Split('|')
        if ($parts.Count -lt 5) { continue }
        $traced.Add($parts[0])
    }

    $uniqueTraced = @($traced | Sort-Object -Unique)
    $tracedSet = [System.Collections.Generic.HashSet[string]]::new([string[]]$uniqueTraced, [System.StringComparer]::Ordinal)

    $missing = @($declared | Where-Object { -not $tracedSet.Contains($_) } | Sort-Object)
    $extra = @($uniqueTraced | Where-Object {
            $id = $_
            if ($declared.Contains($id)) { return $false }
            foreach ($prefix in $families) { if ($id.StartsWith($prefix, [System.StringComparison]::Ordinal)) { return $false } }
            return $true
        })

    return [pscustomobject]@{
        HasDeclarations    = $hasDeclarations
        Declared           = @($declared)
        Families           = @($families)
        UniqueIds          = $uniqueTraced
        DuplicateIdCount   = ($traced.Count - $uniqueTraced.Count)
        DeclaredDuplicates = $declaredDuplicates
        Missing            = $missing
        Extra              = $extra
    }
}

function Test-Artifact {
    param([string]$Text, [switch]$Quiet, [switch]$Strict)

    $facts = Get-TraceFacts -Lines ($Text -split "`r?`n")
    if (-not $facts.HasDeclarations) {
        if (-not $Quiet) {
            Write-Host '[assembly-trace] 不可判定：artifact 未携带声明集（旧格式或 ASSEMBLY_TRACE=off）' -ForegroundColor Yellow
        }
        return $false
    }

    $bad = @()
    if ($facts.Missing.Count -gt 0) { $bad += "missing=$($facts.Missing -join ',')" }
    if ($facts.DuplicateIdCount -gt 0) { $bad += "duplicateIds=$($facts.DuplicateIdCount)" }
    if ($facts.DeclaredDuplicates -gt 0) { $bad += "declaredDuplicates=$($facts.DeclaredDuplicates)" }
    if ($Strict -and $facts.Extra.Count -gt 0) { $bad += "undeclared=$($facts.Extra -join ',')" }

    if (-not $Quiet) {
        Write-Host ("[assembly-trace] declared={0} families={1} traced={2} duplicates={3}" -f `
                $facts.Declared.Count, $facts.Families.Count, $facts.UniqueIds.Count, $facts.DuplicateIdCount)
        if ($facts.Extra.Count -gt 0 -and -not $Strict) {
            Write-Host ("[assembly-trace] WARN 未声明单元（家族实例/残留）: " + ($facts.Extra -join ',')) -ForegroundColor Yellow
        }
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
    # 样本自带声明集（与真实 artifact 同形），负对照 = 删一条声明单元 / 加一条未声明单元。
    $good = [System.Collections.Generic.List[string]]::new()
    $good.Add('# AgentComposition_unit_trace generation=0 units=0 duplicates=0')
    $good.Add('# declared=4 families=1')
    $good.Add('#decl|Boot')
    $good.Add('#decl|FrameworkSegmentA')
    $good.Add('#decl|step_d_x1')
    $good.Add('#decl|conv/x1')
    $good.Add('#declf|node-domain:')
    $good.Add('Boot|Required|Eager|1|ok|1500|0||')
    $good.Add('FrameworkSegmentA|Required|Eager|1|ok|3000|0||')
    $good.Add('step_d_x1|Required|Eager|1|ok|800|0||')
    $good.Add('conv/x1|Required|Eager|1|ok|3000|0||')
    $good.Add('node-domain:db|Required|Eager|1|ok|800|0||')

    $goodText = $good -join "`n"
    $missingText = (($good | Where-Object { $_ -ne 'step_d_x1|Required|Eager|1|ok|800|0||' }) -join "`n")
    $extraText = (($good + 'ghost/unit|Required|Eager|1|ok|800|0||') -join "`n")

    $goodOk = Test-Artifact -Text $goodText -Quiet
    $missingOk = -not (Test-Artifact -Text $missingText -Quiet)
    $extraLenientOk = Test-Artifact -Text $extraText -Quiet
    $extraStrictOk = -not (Test-Artifact -Text $extraText -Quiet -Strict)

    if ($goodOk -and $missingOk -and $extraLenientOk -and $extraStrictOk) {
        Write-Host '[assembly-trace] self-test PASS（完整样本绿 / 缺单元红 / 多余单元仅严格模式红）' -ForegroundColor Green
        exit 0
    }

    Write-Host ("[assembly-trace] self-test FAIL（good={0} missingRejected={1} extraLenient={2} extraStrict={3}）" -f `
            $goodOk, $missingOk, $extraLenientOk, $extraStrictOk) -ForegroundColor Red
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
if (Test-Artifact -Text $text -Strict:$Check) {
    Write-Host '[assembly-trace] PASS' -ForegroundColor Green
    exit 0
}

Write-Host '[assembly-trace] FAIL（trace 覆盖不足 ⇒ ANTI-INERT-CALLSITE 同族：接线存在但未落账）' -ForegroundColor Red
exit 1