#requires -Version 7.0
<#
.SYNOPSIS
    UI 声明门禁「平铺路径 → 分区感知路径」迁移（切根 P3-4d 的前置收敛）。

.DESCRIPTION
    背景：Card 侧声明按 D-D 分区（ui/{view,loc,theme,templates,surface}），而门禁多处以
    `Join-Path $uiDeclArtifactRoot '<平铺名>'` 读取；`Active=card` 时这些读点会落到不存在的
    平铺路径（假红）。本工具把读点统一改为 `Get-UiDeclarationPath -Kind Source|Artifact -Name <文件> -AllowMissing`
    （该函数按 view/loc/theme/templates/surface 候选命中，未命中返回规范位置以保留缺件判定）。

    幂等：已改写的行不再命中（表达式不含 Join-Path）。
    -Check 只报告；-Apply 写盘（唯一允许的写模式）。禁改判据/阈值。

.PARAMETER Check
    只报告待迁移点（退出码 1 = 仍有待迁移）。
.PARAMETER Apply
    写盘。
#>
[CmdletBinding(DefaultParameterSetName = 'Check')]
param(
    [Parameter(ParameterSetName = 'Check')][switch]$Check,
    [Parameter(ParameterSetName = 'Apply')][switch]$Apply,
    [string]$RepoRoot = ''
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))
}
$gateDir = Join-Path $RepoRoot 'Environment\CentralTest\Tools\Gate'
if (-not (Test-Path -LiteralPath $gateDir)) { Write-Error "门禁目录缺失：$gateDir"; exit 2 }

# 只匹配「根变量 + 平铺文件名」形态；已迁移行不含 Join-Path。
$pattern = [regex]"Join-Path \`$uiDecl(?:ArtifactRoot|SourceRoot|CsRoot)? '([^']+)'"

function Get-DeclarationKind([string]$name) {
    if ($name -match '\.(generated|source-index)\.json$') { return 'Artifact' }
    if ($name -eq 'ui-view-facets.json') { return 'Artifact' }
    return 'Source'
}

$pending = [System.Collections.Generic.List[string]]::new()
$changedFiles = [System.Collections.Generic.List[string]]::new()

foreach ($file in @(Get-ChildItem -LiteralPath $gateDir -Recurse -Filter 'Check-*.ps1' -File)) {
    $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
    $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $text = [System.IO.File]::ReadAllText($file.FullName)
    $matches = $pattern.Matches($text)
    if ($matches.Count -eq 0) { continue }

    $updated = $pattern.Replace($text, {
        param($m)
        $name = $m.Groups[1].Value
        $kind = Get-DeclarationKind $name
        return ("(Get-UiDeclarationPath -Kind {0} -Name '{1}' -AllowMissing)" -f $kind, $name)
    })

    if ($updated -eq $text) { continue }
    $changedFiles.Add($file.FullName)
    $line = 0
    foreach ($raw in ($text -split "`r?`n")) {
        $line++
        if ($pattern.IsMatch($raw)) { $pending.Add(("{0}:{1} :: {2}" -f $file.Name, $line, $raw.Trim())) }
    }

    if ($Apply) {
        $encoding = if ($hasBom) { New-Object System.Text.UTF8Encoding $true } else { New-Object System.Text.UTF8Encoding $false }
        [System.IO.File]::WriteAllText($file.FullName, $updated, $encoding)
    }
}

if ($Apply) {
    Write-Host ("[OK] 已迁移 {0} 个门禁文件（{1} 个平铺读点）" -f $changedFiles.Count, $pending.Count) -ForegroundColor Green
    exit 0
}

if ($pending.Count -gt 0) {
    Write-Host ("[PENDING] {0} 个平铺读点待迁移：" -f $pending.Count) -ForegroundColor Yellow
    foreach ($p in $pending) { Write-Host ("  " + $p) }
    exit 1
}

Write-Host '[OK] 无平铺读点残留（分区感知已就绪）' -ForegroundColor Green
exit 0
