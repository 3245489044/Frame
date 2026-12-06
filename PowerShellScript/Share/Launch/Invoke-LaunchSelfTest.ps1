<#
.SYNOPSIS
    启动面自测（干跑，不启 GUI）—— 契约 / 参数 / 退出码 / trace / 产品无关性。

.DESCRIPTION
    把「只能人工双击」变成可复算：全部判据 = 文件结构 + 表项比对（结构事实，不读执行者叙述）。
      T1 契约在位且 Schema 匹配
      T2 契约合格性（Test-LaunchContract：字段完备 / 入口双向映射 / 禁 BuildOutput 字面）
      T3 执行体退出码：常量退出码 ⊆ 契约 ExitCodes，契约 ExitCodes\{0} ⊆ 执行体常量退出码（0 只来自进程）
         判据单源 = Test-LaunchExitCodeContract（与门禁 Check-LaunchExitCodes 共用同一实现）
      T4 参数白名单 ⇔ 执行体开关分支（双向）
      T5 trace：契约 Trace 表 + 执行体锚点
         判据单源 = Test-LaunchTraceContract（与门禁 Check-LaunchTrace 共用同一实现）
      T6 产品无关性：执行体不含产品名字面（filedriven / FileDriven / Launcher.exe / 运行测试GUI模式）

    退出码：0 pass / 1 fail / 2 前置缺失。
#>
[CmdletBinding()]
param(
    [string]$Product = 'filedriven',
    [switch]$Json
)

$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'LaunchContract.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot '..\..\Baselines\GateBaseline.psm1') -Force -DisableNameChecking

$exitCodeBaseline = Import-GateBaseline -Name LaunchExitCodes
$traceBaseline = Import-GateBaseline -Name LaunchTrace

$repoRoot = Get-LaunchRepoRoot -StartPath $PSScriptRoot
$executor = Join-Path $PSScriptRoot 'Invoke-LaunchEntry.ps1'

$results = [System.Collections.Generic.List[object]]::new()
function Add-Result([string]$Id, [bool]$Ok, [string]$Detail) {
    $results.Add([pscustomobject]@{ Id = $Id; Ok = $Ok; Detail = $Detail })
}

if ([string]::IsNullOrWhiteSpace($repoRoot)) {
    Add-Result 'T0' $false '仓库根定位失败'
}
else {
    $contractPath = Get-LaunchContractPath -RepoRoot $repoRoot -Product $Product
    if (-not (Test-Path -LiteralPath $contractPath)) {
        Add-Result 'T1' $false ("契约缺失 {0}" -f $contractPath)
    }
    elseif (-not (Test-Path -LiteralPath $executor)) {
        Add-Result 'T1' $false ("执行体缺失 {0}" -f $executor)
    }
    else {
        $contract = Import-LaunchContract -Path $contractPath
        Add-Result 'T1' ([string]$contract['Schema'] -eq 'launch-contract-v1') ("Schema={0}" -f [string]$contract['Schema'])

        $violations = @(Test-LaunchContract -Contract $contract -ContractPath $contractPath -RepoRoot $repoRoot)
        Add-Result 'T2' ($violations.Count -eq 0) ($(if ($violations.Count -eq 0) { '契约合格' } else { $violations -join ' | ' }))

        $text = [System.IO.File]::ReadAllText($executor)
        $declared = @($contract['ExitCodes'].Keys | ForEach-Object { [int]$_ })
        $v3 = @(Test-LaunchExitCodeContract -ExecutorText $text -DeclaredExitCodes $declared -Baseline $exitCodeBaseline)
        Add-Result 'T3' ($v3.Count -eq 0) ($(if ($v3.Count -eq 0) { '退出码可证（契约 ⇔ 常量退出点）' } else { $v3 -join ' | ' }))

        $whitelist = @($contract['Parameters'].Keys)
        $switchCases = @([regex]::Matches($text, "(?m)^\s*'(--[A-Za-z0-9\-]+)'\s*\{") | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        $missingInImpl = @($whitelist | Where-Object { $switchCases -notcontains $_ })
        $extraInImpl = @($switchCases | Where-Object { $whitelist -notcontains $_ })
        Add-Result 'T4' (($missingInImpl.Count -eq 0) -and ($extraInImpl.Count -eq 0)) ("whitelist={0} impl={1} missing={2} extra={3}" -f $whitelist.Count, $switchCases.Count, ($missingInImpl -join ','), ($extraInImpl -join ','))

        $v5 = @(Test-LaunchTraceContract -ExecutorText $text -Contract $contract -Baseline $traceBaseline -ContractFileName $Product)
        Add-Result 'T5' ($v5.Count -eq 0) ($(if ($v5.Count -eq 0) { 'trace 可复算' } else { $v5 -join ' | ' }))

        $forbidden = @('filedriven', 'FileDriven', 'Launcher.exe', '运行测试GUI模式')
        $hits = @($forbidden | Where-Object { $text.Contains($_) })
        Add-Result 'T6' ($hits.Count -eq 0) ($(if ($hits.Count -eq 0) { '执行体零产品字面' } else { '命中：' + ($hits -join ', ') }))

        # T7 跨代处置选择原语：决定词受控（y⇒Build / n⇒Skip / 读取失败⇒Skip），禁挂起由 Test-LaunchPromptAvailable 保证。
        $promptModule = Join-Path $PSScriptRoot 'LaunchPrompt.psm1'
        if (-not (Test-Path -LiteralPath $promptModule)) {
            Add-Result 'T7' $false 'LaunchPrompt.psm1 缺失'
        }
        else {
            Import-Module $promptModule -Force -DisableNameChecking
            $answerYes = Read-LaunchStaleGenerationDecision -PromptText 'x' -AnswerProvider { param($t) 'y' }
            $answerNo = Read-LaunchStaleGenerationDecision -PromptText 'x' -AnswerProvider { param($t) 'n' }
            $answerErr = Read-LaunchStaleGenerationDecision -PromptText 'x' -AnswerProvider { param($t) throw 'read-failure' }
            $ok7 = ($answerYes -eq 'Build') -and ($answerNo -eq 'Skip') -and ($answerErr -eq 'Skip')
            Add-Result 'T7' $ok7 ("yes={0} no={1} err={2}（期望 Build/Skip/Skip）" -f $answerYes, $answerNo, $answerErr)
        }
    }
}

$failed = @($results | Where-Object { -not $_.Ok })

if ($Json) {
    [pscustomobject]@{ schema = 'launch-selftest-v1'; product = $Product; ok = ($failed.Count -eq 0); checks = @($results) } |
        ConvertTo-Json -Depth 5
}
else {
    Write-Host ''
    Write-Host '============================================================' -ForegroundColor Cyan
    Write-Host ("  启动面自测（干跑）产品={0}" -f $Product) -ForegroundColor Cyan
    Write-Host '============================================================' -ForegroundColor Cyan
    foreach ($r in $results) {
        $tag = if ($r.Ok) { '[PASS]' } else { '[FAIL]' }
        $color = if ($r.Ok) { 'Green' } else { 'Red' }
        Write-Host ("  {0} {1} — {2}" -f $tag, $r.Id, $r.Detail) -ForegroundColor $color
    }
    Write-Host ''
    if ($failed.Count -eq 0) { Write-Host '  [OK] 启动面自测通过（未启 GUI）' -ForegroundColor Green }
    else { Write-Host ("  [FAIL] {0} 项不合格" -f $failed.Count) -ForegroundColor Red }
}

if ($failed.Count -gt 0) { exit 1 }
exit 0
