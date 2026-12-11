#requires -Version 7.0
<#
.SYNOPSIS
    裸 shell 命令串预检（唯一裁决 = CallGovernor.Test-CallShellCommand）。

.DESCRIPTION
    宿主侧「拒绝全仓扫描」的执行体：任何 shell 命令在**执行前**必须经本件。
    判据载体 = 命令原文 ∩ 声明面拒绝表（Frame\PowerShellScript\Baselines\CallGovernance.psd1:ShellDeny），
    不读执行者叙述。命中 ⇒ 退出码 3（与 CallGovernance enforce 出口码一致），不执行。

    为什么需要：拒绝表早已存在，但只在 `Invoke-Frame -Action call-shell` 通道生效；
    宿主直连 shell（不经入口）时无任何判定点 ⇒ 全仓递归扫描可绕过。本件把判定点做成可被宿主前置调用的单一入口。

.PARAMETER Command
    待执行的命令原文。

.PARAMETER Phase
    相位（diagnose/edit/verify）；edit 相位额外施加 EditPhaseShellDeny（R6）。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Command,
    [ValidateSet('', 'diagnose', 'edit', 'verify')][string]$Phase = ''
)

$ErrorActionPreference = 'Stop'

$repo = $PSScriptRoot
while ($repo -and -not ((Test-Path -LiteralPath (Join-Path $repo 'Frame')) -and (Test-Path -LiteralPath (Join-Path $repo 'Projects')))) {
    $repo = Split-Path -Parent $repo
}
if (-not $repo) { Write-Host '[shell-guard] 仓库根定位失败（判定不可得 ⇒ fail-closed）' -ForegroundColor Red; exit 3 }

Import-Module (Join-Path $repo 'Frame\PowerShellScript\Baselines\CallGovernor.psm1') -Force -DisableNameChecking
$policy = Import-CallGovernance -RepoRoot $repo
$verdict = Test-CallShellCommand -Policy $policy -Command $Command -Phase $Phase

if (-not $verdict.Allowed) {
    Write-Host ("[shell-guard] 拒绝（R:{0}）{1}" -f $verdict.ReasonCode, $verdict.Message) -ForegroundColor Red
    # 不打印正则原文（ERR-2）：该文本会进入会话转录，而 G17 用同一拒绝表扫描转录 ⇒ 必然命中自己的拒绝输出。
    Write-Host '[shell-guard] 提示：改用 search-repo / locate-batch / build + invoke-regression（拒绝表见 Baselines\CallGovernance.psd1:ShellDeny）' -ForegroundColor DarkYellow
    exit 3
}

Write-Host '[shell-guard] 放行' -ForegroundColor Green
exit 0
