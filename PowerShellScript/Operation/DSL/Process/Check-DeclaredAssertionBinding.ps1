#requires -Version 5.1
<#
.SYNOPSIS
    断言目标 ↔ UI 声明 绑定门禁（DeclaredAssertionBinding）。

.DESCRIPTION
    判据载体 = 声明结构事实（不含执行者叙述）：
      A1 `assert container <name> ...` 的 <name> 必须在同一脚本装载的 UI 声明里可解析；
      A2 `assert event-bound <name>` 的 <name> 必须在该声明里可解析；
      A3 `validate-mount <X> parent=<Y>` 的 X/Y 同样必须可解析。
    脚本 → 声明 的映射取脚本内 configPath（`load-config-show.configPath` 或 `target` 串里的 configPath=）。
    未声明目标 = 结构性假红/假绿（缺陷 A-7：声明迁走后断言仍指旧父）。

    模式：默认报告；-Check 仅对「基线之外的新问题」判红；-WriteBaseline 写当前问题集（只降不升）。
    基线：Frame\PowerShellScript\Baselines\Process\DeclaredAssertionBinding.psd1

    权威：axioms:SEP.JudgmentCarrierStructural · formula:Gate.ClaimWellFormedness
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check,
    [switch]$WriteBaseline,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..\..')).Path
}

$baselineRel = 'Frame\PowerShellScript\Baselines\Process\DeclaredAssertionBinding.psd1'
$baselinePath = Join-Path $Root $baselineRel
$excludeRx = '\\(obj|bin|BuildOutput|_deprecated|Runtime|node_modules)\\'

function Get-DeclaredNames {
    param([string]$Path)

    $names = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    if (-not (Test-Path -LiteralPath $Path)) { return , $names }

    try { $json = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json } catch { return , $names }

    $stack = New-Object System.Collections.Stack
    $stack.Push($json)
    while ($stack.Count -gt 0) {
        $node = $stack.Pop()
        if ($null -eq $node) { continue }
        if ($node -is [System.Management.Automation.PSCustomObject]) {
            foreach ($p in $node.PSObject.Properties) {
                if ($p.Name -eq 'name' -and $p.Value -is [string] -and -not [string]::IsNullOrWhiteSpace($p.Value)) {
                    [void]$names.Add($p.Value)
                }
                elseif ($p.Value -is [System.Management.Automation.PSCustomObject] -or $p.Value -is [System.Array]) {
                    $stack.Push($p.Value)
                }
            }
        }
        elseif ($node -is [System.Array]) {
            foreach ($item in $node) { $stack.Push($item) }
        }
    }

    return , $names
}

function Resolve-ConfigPath {
    param([string]$ConfigRoot, [string]$Declared)

    if ([string]::IsNullOrWhiteSpace($Declared)) { return $null }
    if ([System.IO.Path]::IsPathRooted($Declared)) { return $Declared }
    return (Join-Path $ConfigRoot $Declared)
}


function Get-Issues {
    param([string]$BasePath)

    $issues = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    $scriptRoot = Join-Path $BasePath 'Projects\Information\DrivenConfig\Scripts'
    $configRoot = Join-Path $BasePath 'Projects\Information\DrivenConfig\JsonConfig'
    $scriptCount = 0
    $boundCount = 0

    if (-not (Test-Path -LiteralPath $scriptRoot)) {
        return [pscustomobject]@{ ScriptCount = 0; BoundCount = 0; Issues = @() }
    }

    $files = @(Get-ChildItem -LiteralPath $scriptRoot -Filter '*.json' -File -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch $excludeRx })

    foreach ($file in $files) {
        $scriptCount++
        $rel = $file.FullName.Substring($BasePath.Length).TrimStart('\') -replace '\\', '/'
        try { $json = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json } catch { continue }
        if ($null -eq $json.commands) { continue }

        $declaredConfig = $null
        foreach ($cmd in @($json.commands)) {
            if ($cmd.PSObject.Properties['configPath'] -and $cmd.configPath) { $declaredConfig = [string]$cmd.configPath }
            if ($cmd.PSObject.Properties['target'] -and ([string]$cmd.target) -match 'configPath=(?<p>[^\s]+)') {
                $declaredConfig = $Matches['p']
            }
        }

        $configPath = Resolve-ConfigPath -ConfigRoot $configRoot -Declared $declaredConfig
        if (-not $declaredConfig -or -not (Test-Path -LiteralPath $configPath)) { continue }

        $boundCount++
        $names = Get-DeclaredNames -Path $configPath

        foreach ($cmd in @($json.commands)) {
            $action = [string]$cmd.action
            $target = [string]$cmd.target
            if ($action -eq 'assert' -and $target -match '^container\s+(?<n>\S+)\s+') {
                $n = $Matches['n']
                if (-not $names.Contains($n)) { [void]$issues.Add("unresolved:${rel}:container:${n}") }
            }
            elseif ($action -eq 'assert' -and $target -match '^event-bound\s+(?<n>\S+)\s*$') {
                $n = $Matches['n']
                if (-not $names.Contains($n)) { [void]$issues.Add("unresolved:${rel}:event-bound:${n}") }
            }
            elseif ($action -eq 'validate-mount') {
                $subject = [string]$cmd.target
                if (-not [string]::IsNullOrWhiteSpace($subject) -and -not $names.Contains($subject)) {
                    [void]$issues.Add("unresolved:${rel}:mount-subject:${subject}")
                }
                if (([string]$cmd.value) -match 'parent=(?<p>\S+)') {
                    $p = $Matches['p']
                    if (-not $names.Contains($p)) { [void]$issues.Add("unresolved:${rel}:mount-parent:${p}") }
                }
            }
        }
    }

    return [pscustomobject]@{
        ScriptCount = $scriptCount
        BoundCount  = $boundCount
        Issues      = @($issues | Sort-Object)
    }
}

if ($SelfTest) {
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("dab-selftest-" + [guid]::NewGuid().ToString('N'))
    $cfgDir = Join-Path $tmp 'Projects\Information\DrivenConfig\JsonConfig'
    $scrDir = Join-Path $tmp 'Projects\Information\DrivenConfig\Scripts'
    New-Item -ItemType Directory -Path $cfgDir -Force | Out-Null
    New-Item -ItemType Directory -Path $scrDir -Force | Out-Null

    Set-Content -LiteralPath (Join-Path $cfgDir 'Fixture.json') -Encoding UTF8 -Value @'
{ "views": [ { "type": "tabpage", "name": "pageA", "controls": [ { "type": "panel", "name": "panelA" } ] } ] }
'@

    # 负对照：断言目标不在声明 ⇒ 必须判红
    Set-Content -LiteralPath (Join-Path $scrDir 'bad_test.json') -Encoding UTF8 -Value @'
{ "commands": [
  { "template": "load-config-show", "configPath": "Fixture.json" },
  { "action": "assert", "target": "container panelGhost count>=1" } ] }
'@
    $bad = Get-Issues -BasePath $tmp
    $badDetected = @($bad.Issues).Count -eq 1

    # 正对照：断言目标在声明 ⇒ 不得判红
    Set-Content -LiteralPath (Join-Path $scrDir 'bad_test.json') -Encoding UTF8 -Value @'
{ "commands": [
  { "template": "load-config-show", "configPath": "Fixture.json" },
  { "action": "assert", "target": "container panelA count>=1" } ] }
'@
    $good = Get-Issues -BasePath $tmp
    $goodClean = @($good.Issues).Count -eq 0

    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue

    if ($badDetected -and $goodClean -and $good.BoundCount -ge 1) {
        Write-Host '[DeclaredAssertionBinding] SelfTest PASS（负对照 1 条 / 正对照 0 条 / 绑定面 >=1）'
        exit 0
    }

    Write-Host "[DeclaredAssertionBinding] SelfTest FAIL（负对照命中=$badDetected / 正对照干净=$goodClean / 绑定面=$($good.BoundCount)）"
    exit 1
}

$result = Get-Issues -BasePath $Root
$current = @($result.Issues)
$known = @()
if (Test-Path -LiteralPath $baselinePath) {
    try {
        $data = Import-PowerShellDataFile -LiteralPath $baselinePath
        if ($data.ContainsKey('KnownIssues')) { $known = @($data.KnownIssues) }
    } catch { }
}
$new = @($current | Where-Object { $known -notcontains $_ })

if ($WriteBaseline) {
    $dir = Split-Path -Parent $baselinePath
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $body = "@{`r`n    # 存量基线（只降不升）：新增问题不得写入此处，须修真因。`r`n    KnownIssues = @(`r`n"
    foreach ($i in $current) { $body += "        '" + ($i -replace "'", "''") + "'`r`n" }
    $body += "    )`r`n}`r`n"
    Set-Content -LiteralPath $baselinePath -Value $body -Encoding UTF8
    Write-Host "[DeclaredAssertionBinding] 基线已写入: $baselineRel（$($current.Count) 条）"
    exit 0
}

Write-Host "[DeclaredAssertionBinding] 脚本=$($result.ScriptCount) 已绑定=$($result.BoundCount) 当前问题=$($current.Count) 基线=$($known.Count) 新增=$($new.Count)"
if ($new.Count -eq 0) {
    Write-Host '[DeclaredAssertionBinding] 通过：无基线外新增问题'
    exit 0
}

foreach ($i in $new) { Write-Host "[DeclaredAssertionBinding] 新增: $i" }
if ($Check) { exit 1 }
exit 0

