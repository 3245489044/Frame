#requires -Version 7.0
<#
.SYNOPSIS
    把门禁里硬编码的 UI 声明路径（Projects\Plug\Agent\Config\ui\...）收敛到单源。

.DESCRIPTION
    现状：35 个门禁脚本直接拼 `Join-Path <root> 'Projects\Plug\Agent\Config\ui[\<file>]'`。
    目标：改读 `Get-UiDeclarationRoots` 的 ArtifactRoot（SourceRoot 与 ArtifactRoot 同目录，
    见 Baselines\Ui\UiDeclarationRoots.psd1），使 P3-4d 切根只改表一行。

    本脚本只替换 **Join-Path 表达式**（不碰文档注释 / 诊断消息 / 负对照样本字符串），
    并在 `$repoRoot = & (... Initialize-GateModule.ps1)` 后插入模块导入与 `$uiDeclArtifactRoot` 定义。
    Active=agent 时新表达式与旧字面量指向同一绝对路径 ⇒ 门禁行为不变（逐门 -Check 前后应一致）。

.PARAMETER Check
    只报告将改动的文件，不写盘。

.PARAMETER GateRoot
    门禁脚本根（缺省 = Environment\CentralTest\Tools\Gate）。
#>
[CmdletBinding()]
param(
    [switch]$Check,
    [string]$GateRoot = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
while ($repoRoot -and -not (Test-Path -LiteralPath (Join-Path $repoRoot 'Environment'))) {
    $parent = Split-Path -Parent $repoRoot
    if ($parent -eq $repoRoot) { break }
    $repoRoot = $parent
}
if (-not $repoRoot) { throw '仓库根定位失败' }
if (-not $GateRoot) { $GateRoot = Join-Path $repoRoot 'Environment\CentralTest\Tools\Gate' }

$anchorPattern = '\$(repoRoot|__repoRoot) = & \(Join-Path .*?Initialize-GateModule\.ps1''\)'
# 路径形态：Join-Path <根变量> 'Projects\Plug\Agent\Config\ui[\<file>]'
# 注意：PS 单引号里反斜杠不转义 ⇒ 正则中「一个反斜杠」要写两个反斜杠字符。
$pathPattern = 'Join-Path \$([A-Za-z_][\w.]*) ''Projects\\Plug\\Agent\\Config\\ui(?:\\([^'']*))?'''
# 插入块必须使用被命中文件里**实际存在的**根变量（repoRoot / __repoRoot），
# 否则变量为空 ⇒ Join-Path 绑定 null（历史事故：Check-UiOwnership 用 __repoRoot）。
$insertTemplate = @"

Import-Module (Join-Path `$__ROOTVAR__ 'Frame\PowerShellScript\Baselines\UiDeclarationRoots.psm1') -Force -DisableNameChecking
# UI 声明根单源（P3-4d）：路径一律来自 Baselines\Ui\UiDeclarationRoots.psd1，禁再写字面量。
`$uiDeclArtifactRoot = (Get-UiDeclarationRoots -RepoRoot `$__ROOTVAR__).ArtifactRoot
"@

$changed = New-Object System.Collections.Generic.List[string]
$skipped = New-Object System.Collections.Generic.List[string]

foreach ($file in Get-ChildItem -LiteralPath $GateRoot -Recurse -Filter *.ps1) {
    $raw = [System.IO.File]::ReadAllText($file.FullName)
    if ($raw -notmatch 'Plug\\Agent\\Config\\ui') { continue }

    # 幂等：已插入过根变量时只做路径替换（禁二次插入）；未插入且缺统一前导 ⇒ 跳过并报告。
    if ($raw -match 'UiDeclarationRoots\.psm1') {
        $updated = [regex]::Replace($raw, $pathPattern, {
                param($m)
                $tail = $m.Groups[2].Value
                if ([string]::IsNullOrEmpty($tail)) { return '$uiDeclArtifactRoot' }
                return "Join-Path `$uiDeclArtifactRoot '$tail'"
            })
        if ($updated -eq $raw) { $skipped.Add("$($file.Name)（已插入，无待替路径）"); continue }
        if ($Check) { $changed.Add($file.Name); continue }
        [System.IO.File]::WriteAllText($file.FullName, $updated, (New-Object System.Text.UTF8Encoding $false))
        $changed.Add($file.Name)
        continue
    }

    $anchor = [regex]::Match($raw, $anchorPattern)
    if (-not $anchor.Success) { $skipped.Add("$($file.Name)（无统一前导）"); continue }

    $updated = $raw.Insert($anchor.Index + $anchor.Length, $insertTemplate.Replace('__ROOTVAR__', $anchor.Groups[1].Value))
    $updated = [regex]::Replace($updated, $pathPattern, {
            param($m)
            $tail = $m.Groups[2].Value
            if ([string]::IsNullOrEmpty($tail)) { return '$uiDeclArtifactRoot' }
            return "Join-Path `$uiDeclArtifactRoot '$tail'"
        })

    if ($Check) {
        $changed.Add($file.Name)
        continue
    }

    [System.IO.File]::WriteAllText($file.FullName, $updated, (New-Object System.Text.UTF8Encoding $false))
    $changed.Add($file.Name)
}

Write-Host ("[ui-roots] 改动 {0} 个，跳过 {1} 个（Check={2}）" -f $changed.Count, $skipped.Count, [bool]$Check) -ForegroundColor Green
foreach ($c in $changed) { Write-Host "  ~ $c" -ForegroundColor DarkGray }
foreach ($s in $skipped) { Write-Host "  = $s" -ForegroundColor DarkYellow }
exit 0
