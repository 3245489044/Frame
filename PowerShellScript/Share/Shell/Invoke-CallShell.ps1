<#
.SYNOPSIS
    call-shell —— 裸 shell 的唯一合规形态（记账 + 命令串拒绝 + 子进程执行）。
.DESCRIPTION
    为什么：`run_commands` 直呼不经过 Invoke-Frame ⇒ 账本无条目 ⇒ ANTI-SHELL-LOCATE 无判据载体
    （规则退化为君子协定）。本件把「执行 shell」变成一条**可记账、可拒绝、可复算**的入口动作：
      ① 调用治理（票据/相位/分账预算/零增益）→ 拒绝 exit 3，拒绝亦入账；
      ② 命令串拒绝表（ShellDeny ⇒ R10 / EditPhaseShellDeny ⇒ R6）→ 拒绝 exit 3，不执行；
      ③ 子进程执行（锁生命周期 = 进程生命周期；禁在常驻宿主里持有仓库级句柄）；
      ④ 执行结局入账（exitCode 可复算）。
    判据载体 = 账本条目 + 命令原文 ∩ 声明面正则表（结构事实），不读执行者叙述。
    策略单源 = Frame\PowerShellScript\Baselines\CallGovernance.psd1；裁决原语单源 = CallGovernor.psm1。
.PARAMETER Command
    命令原文（PowerShell 语法）。命中 ShellDeny/EditPhaseShellDeny ⇒ 拒绝且不执行。
.PARAMETER DryRun
    只裁决不执行（诊断相位取证用）：打印裁决与命中模式，退出码 0，不入账。
.EXAMPLE
    Invoke-Frame -Action call-shell -Command 'git status --porcelain' -Batch b1 -Phase diagnose `
        -Ticket 'purpose=取改动面;expected=文件清单;reuse=true(§1.9);cost=low' -Discriminates 'A=>有用例|B=>无'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Command,
    [string]$Batch = '',
    [ValidateSet('diagnose', 'edit', 'verify')][string]$Phase = '',
    [string]$Ticket = '',
    [string]$Discriminates = '',
    [string]$Purpose = '',
    [string]$ExpectedOutcome = '',
    [int]$TimeoutSec = 300,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

# 本件位于 Frame\PowerShellScript\Share\Shell\ ⇒ 上溯 4 级 = 仓库根。
$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..\..')).Path
$governorPath = Join-Path $repoRoot 'Frame\PowerShellScript\Baselines\CallGovernor.psm1'
Import-Module $governorPath -Force -DisableNameChecking

$policy = Import-CallGovernance -RepoRoot $repoRoot
$ledger = Open-CallLedger -Policy $policy -RepoRoot $repoRoot -Batch $Batch -Phase $Phase

function Deny-And-Exit([string]$ReasonCode, [string]$Message) {
    Write-Host ("[CallShell][{0}] {1}" -f $ReasonCode, $Message) -ForegroundColor Yellow
    Get-CallLedgerReport -Ledger $ledger | ForEach-Object { Write-Host $_ }
    # 拒绝亦入账（唯一写入口；保证「试过什么」可复算）
    Write-CallOutcome -Ledger $ledger -Action 'call-shell' -ReasonCode $ReasonCode -Discriminates $Discriminates `
        -Phase $Phase -ExitCode 3 -Admitted $false -Note ('rejected:' + $Message) | Out-Null
    exit 3
}

# ① 调用治理（票据/相位/预算/零增益）：与其它动作同一表驱动裁决
$admission = Resolve-CallAdmissibility -Policy $policy -Ledger $ledger -Action 'call-shell' -Phase $Phase `
    -Ticket $Ticket -Discriminates $Discriminates
if (-not $admission.Allowed) { Deny-And-Exit $admission.ReasonCode $admission.Message }

# ② 命令串拒绝表（结构事实；无需人工判断）
$shellVerdict = Test-CallShellCommand -Policy $policy -Command $Command -Phase $Phase
if (-not $shellVerdict.Allowed) { Deny-And-Exit $shellVerdict.ReasonCode $shellVerdict.Message }

if ($DryRun) {
    Write-Host ("[CallShell] admitted（DryRun 不执行）phase={0} command={1}" -f $Phase, $Command) -ForegroundColor DarkGray
    exit 0
}

# ③ 子进程执行：命令落临时脚本（免多引号转义），进程隔离 ⇒ 中断不留仓库级占用。
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('call-shell-' + [guid]::NewGuid().ToString('N') + '.ps1')
$outFile = "$tmp.out.txt"
$errFile = "$tmp.err.txt"
$rc = 2
try {
    [IO.File]::WriteAllText($tmp, $Command, [Text.UTF8Encoding]::new($false))
    $pwshExe = (Get-Process -Id $PID).Path
    $proc = Start-Process -FilePath $pwshExe -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $tmp) `
        -NoNewWindow -PassThru -RedirectStandardOutput $outFile -RedirectStandardError $errFile
    if (-not $proc.WaitForExit([Math]::Max(1, $TimeoutSec) * 1000)) {
        try { $proc.Kill($true) } catch { }
        $rc = 2
        Write-Host ("[CallShell][timeout] 超过 {0}s 已终止：{1}" -f $TimeoutSec, $Command) -ForegroundColor Red
    }
    else {
        $rc = [int]$proc.ExitCode
    }
    if (Test-Path -LiteralPath $outFile) { Get-Content -LiteralPath $outFile -ErrorAction SilentlyContinue | ForEach-Object { Write-Host $_ } }
    if (Test-Path -LiteralPath $errFile) { Get-Content -LiteralPath $errFile -ErrorAction SilentlyContinue | ForEach-Object { Write-Host $_ -ForegroundColor DarkGray } }
}
catch {
    $rc = 2
    Write-Host ("[CallShell][error] {0}" -f $_.Exception.Message) -ForegroundColor Red
}
finally {
    Remove-Item -LiteralPath $tmp, $outFile, $errFile -Force -ErrorAction SilentlyContinue
}

# ④ 结局入账（与退出码同拍）
Write-CallOutcome -Ledger $ledger -Action 'call-shell' -ReasonCode $admission.ReasonCode -Discriminates $Discriminates `
    -Phase $Phase -ExitCode $rc -Admitted $true -Note 'executed' | Out-Null
exit $rc
