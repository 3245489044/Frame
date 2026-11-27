#requires -Version 7.0
<#
.SYNOPSIS
    会话级 shell 转录守卫（供宿主 PowerShell profile 加载；不改命令语义）。

.DESCRIPTION
    目的：为「宿主直连 shell」留下可复算的结构事实（transcript），使裸调全仓扫描事后可归因。
    本件**不冒充事前拒绝**（事前拒绝 = Share\Shell\Test-ShellCommand.ps1 / Invoke-Frame -Action call-shell）；
    它只做一件事：把本次会话的命令与输出转录到 Data\Tests\shell-transcript\<batch>.log。

    批次来源：WF_SHELL_BATCH（缺省 adhoc-<yyyyMMdd>）；落点可由 WF_SHELL_TRANSCRIPT_DIR 覆盖。
    幂等：同一进程只启动一次转录。判据 = 转录状态（Get-Transcript，可用时）+ 本进程哨兵文件；
    脚本级标记只作快路径（跨作用域 dot-source 时不可共享，不能单独作为「只启动一次」的保证）。
    失败：除警告外落 guard-failed.json（可判结构事实，供 Check-CallGovernance G17 判红）。
#>

if ($script:__wfShellGuardStarted) { return }

$guardStarted = $false
if (Get-Command Get-Transcript -ErrorAction SilentlyContinue) {
    try { $guardStarted = ($null -ne (Get-Transcript -ErrorAction Stop)) } catch { $guardStarted = $false }
}
if ($guardStarted) { $script:__wfShellGuardStarted = $true; return }

$guardRepo = $env:WF_REPO_ROOT
if ([string]::IsNullOrWhiteSpace($guardRepo)) {
    $guardRepo = $PSScriptRoot
    while ($guardRepo -and -not ((Test-Path -LiteralPath (Join-Path $guardRepo 'Frame')) -and (Test-Path -LiteralPath (Join-Path $guardRepo 'Projects')))) {
        $guardRepo = Split-Path -Parent $guardRepo
    }
}
if ([string]::IsNullOrWhiteSpace($guardRepo)) { return }

$transcriptDir = $env:WF_SHELL_TRANSCRIPT_DIR
if ([string]::IsNullOrWhiteSpace($transcriptDir)) {
    $transcriptDir = Join-Path $guardRepo 'Data\Tests\shell-transcript'
}
$stateDir = Join-Path $transcriptDir '.state'
$pidSentinel = Join-Path $stateDir ('transcribing-' + $PID + '.json')
$batch = $env:WF_SHELL_BATCH
if ([string]::IsNullOrWhiteSpace($batch)) { $batch = 'adhoc-' + (Get-Date -Format 'yyyyMMdd') }

try {
    if (-not (Test-Path -LiteralPath $transcriptDir)) {
        New-Item -ItemType Directory -Path $transcriptDir -Force | Out-Null
    }
    if (-not (Test-Path -LiteralPath $stateDir)) {
        New-Item -ItemType Directory -Path $stateDir -Force | Out-Null
    }
    # 同一进程重复加载（无论作用域）⇒ 不再启动第二次（重复 Start-Transcript 会抛）。
    if (Test-Path -LiteralPath $pidSentinel) {
        $script:__wfShellGuardStarted = $true
        return
    }
    Start-Transcript -Path (Join-Path $transcriptDir ($batch + '.log')) -Append -Force | Out-Null
    Set-Content -LiteralPath $pidSentinel -Encoding UTF8 -Value (@{
            schema = 'shell-guard-pid-v1'
            pid    = $PID
            batch  = $batch
            at     = (Get-Date).ToString('o')
        } | ConvertTo-Json -Compress)
    $script:__wfShellGuardStarted = $true
}
catch {
    Write-Warning ('[shell-guard] transcript 未启用：' + $_.Exception.Message)
    try {
        @{
            schema = 'shell-guard-failed-v1'
            at     = (Get-Date).ToString('o')
            batch  = $batch
            reason = $_.Exception.Message
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $transcriptDir 'guard-failed.json') -Encoding UTF8
    }
    catch { Write-Warning ('[shell-guard] 失败留痕不可写：' + $_.Exception.Message) }
}
