#requires -Version 7.0
<#
.SYNOPSIS
    安装会话级 shell 转录守卫（把 ShellGuardProfile.ps1 接入宿主 PowerShell profile）。

.DESCRIPTION
    为什么需要独立安装件：ShellGuardProfile 只在宿主 profile 加载时生效；仓内无任何加载点时，
    「会话转录」是空洞机制（Check-CallGovernance 的 G17 转录判据恒绿）。本件是唯一接线入口。

    受控写：只改用户级 $PROFILE，不改仓库文件；幂等（marker 块重复执行无副作用）。
    -WhatIf 只打印目标，不写盘。

.PARAMETER ProfilePath
    目标 profile（缺省 = $PROFILE.CurrentUserAllHosts，不可用时回退 $PROFILE）。
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param([string]$ProfilePath = '')

$ErrorActionPreference = 'Stop'

$repo = $PSScriptRoot
while ($repo -and -not ((Test-Path -LiteralPath (Join-Path $repo 'Frame')) -and (Test-Path -LiteralPath (Join-Path $repo 'Projects')))) {
    $repo = Split-Path -Parent $repo
}
if (-not $repo) { Write-Error '仓库根定位失败（未命中同时含 Frame\ 与 Projects\ 的目录）'; exit 2 }

$guard = Join-Path $repo 'Frame\PowerShellScript\Share\Shell\ShellGuardProfile.ps1'
if (-not (Test-Path -LiteralPath $guard)) { Write-Error "守卫件缺失：$guard"; exit 2 }

if ([string]::IsNullOrWhiteSpace($ProfilePath)) {
    $ProfilePath = if (-not [string]::IsNullOrWhiteSpace([string]$PROFILE.CurrentUserAllHosts)) { [string]$PROFILE.CurrentUserAllHosts } else { [string]$PROFILE }
}
$profileDir = Split-Path -Parent $ProfilePath
$beginMarker = '# >>> workflow shell-guard >>>'
$endMarker = '# <<< workflow shell-guard <<<'
$block = @($beginMarker, (". '{0}'" -f $guard), $endMarker) -join "`r`n"

$existing = if (Test-Path -LiteralPath $ProfilePath) { [System.IO.File]::ReadAllText($ProfilePath) } else { '' }
$utf8NoBom = New-Object System.Text.UTF8Encoding $false

if ($existing -match [regex]::Escape($beginMarker)) {
    # 幂等：已接入则只对齐块内路径（守卫件搬迁后重跑即自愈），内容无变化不写盘。
    $pattern = '(?s)' + [regex]::Escape($beginMarker) + '.*?' + [regex]::Escape($endMarker)
    $updated = [regex]::Replace($existing, $pattern, { param($m) $block })
    if ($updated -ceq $existing) {
        Write-Host '[shell-guard] profile 已接入（无变化）' -ForegroundColor Green
        exit 0
    }
    if ($PSCmdlet.ShouldProcess($ProfilePath, '更新 shell-guard 接线块')) {
        [System.IO.File]::WriteAllText($ProfilePath, $updated, $utf8NoBom)
        Write-Host ("[shell-guard] 已更新接线：{0}（新开 shell 生效）" -f $ProfilePath) -ForegroundColor Green
    }
    exit 0
}

$content = if ([string]::IsNullOrWhiteSpace($existing)) { $block } else { $existing.TrimEnd() + "`r`n`r`n" + $block }
if ($PSCmdlet.ShouldProcess($ProfilePath, '追加 shell-guard 接线块')) {
    if (-not (Test-Path -LiteralPath $profileDir)) { New-Item -ItemType Directory -Path $profileDir -Force | Out-Null }
    [System.IO.File]::WriteAllText($ProfilePath, $content, $utf8NoBom)
    Write-Host ("[shell-guard] 已接入：{0}（新开 shell 生效）" -f $ProfilePath) -ForegroundColor Green
}
exit 0
