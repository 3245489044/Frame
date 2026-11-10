<#
.SYNOPSIS
    启动契约门禁（Gate=LaunchContract）—— 契约完备：每产品恰一份契约，字段合格，入口双向覆盖。

.DESCRIPTION
    判据载体 = 契约表项 + 文件存在性（结构事实）：
      G1 契约数 ≥ 基线（正对照；防扫描面坍缩）
      G2 执行体在位（契约有消费者，禁孤儿声明）
      G3 每份契约经 Test-LaunchContract 判定合格（字段完备 / Entries 双向映射 / 禁 BuildOutput 字面）
         违规文本沿用契约自身编号（K0–K12；入口覆盖 = K7），本件**不得**改写编号
      G4 前置实现件在位（assembly-closure → 门禁落点单源 / binary-contract → 契约 Preflight.Script）
    入口根只从契约 EntryRoot 读取（门禁不自选扫描根：扫描根有第二个出处，就等于给「不在名单里」开后门）。
    退出码：0 无违规 / 1 违规 / 2 前置缺失。
#>
[CmdletBinding()]
param([switch]$Check)

$ErrorActionPreference = 'Stop'

$repoRoot = & (Join-Path ([regex]::Match($PSScriptRoot, '^(.+?)\\(?:Frame|Projects|Environment)\\').Groups[1].Value) 'Frame\PowerShellScript\Baselines\Initialize-GateModule.ps1')
Import-Module (Join-Path $PSScriptRoot '..\..\..\Baselines\GateBaseline.psm1') -Force
Import-Module (Join-Path $PSScriptRoot '..\..\..\Share\Launch\LaunchContract.psm1') -Force -DisableNameChecking

$baseline = Import-GateBaseline -Name LaunchContract

Write-Host ''
Write-Host '============================================================' -ForegroundColor Cyan
Write-Host '  启动契约守卫（LaunchContract / 契约完备）' -ForegroundColor Cyan
Write-Host '============================================================' -ForegroundColor Cyan

$violations = [System.Collections.Generic.List[string]]::new()

$contractDir = Join-Path $repoRoot ([string]$baseline.ContractDirRelative.Value)
if (-not (Test-Path -LiteralPath $contractDir)) {
    Write-Host ("  [FAIL] 契约目录缺失: {0}" -f $contractDir) -ForegroundColor Red
    exit 2
}

$contracts = @(Get-ChildItem -LiteralPath $contractDir -Filter ([string]$baseline.ContractFilter.Value) -File -ErrorAction SilentlyContinue | Sort-Object Name)
$minContracts = [int]$baseline.MinContracts.Value
Write-Host ("  契约: {0} 份（正对照下限 {1}）" -f $contracts.Count, $minContracts) -ForegroundColor Gray
if ($contracts.Count -lt $minContracts) {
    $violations.Add(("[G1] 契约数 {0} < 基线 {1}（禁判绿）" -f $contracts.Count, $minContracts))
}

$executor = Join-Path $repoRoot ([string]$baseline.RequiredExecutor.Value)
if (-not (Test-Path -LiteralPath $executor)) {
    $violations.Add(("[G2] 执行体不在位：{0}（契约有声明无消费者）" -f [string]$baseline.RequiredExecutor.Value))
}

foreach ($file in $contracts) {
    $contract = Import-LaunchContract -Path $file.FullName
    # 原样透传契约编号：此前统一改写成 [K1]，同一规则因此在 K1/K2/K7 三个编号下并存。
    foreach ($x in @(Test-LaunchContract -Contract $contract -ContractPath $file.FullName -RepoRoot $repoRoot)) {
        $violations.Add(("[契约] {0}: {1}" -f $file.Name, $x))
    }
    # G4 前置实现件在位：assembly-closure 走门禁落点单源；binary-contract 走契约声明的 preflight 脚本。
    # 动机：启动体在 S5 才发现缺件（exit 2）属晚失败，前置实现件缺失须在门禁期判红（判据载 = 文件存在性）。
    foreach ($p in @($contract['Preconditions'])) {
        switch ([string]$p) {
            'none' { }
            'assembly-closure' {
                $impl = ''
                try { $impl = [string](Find-GateScript -Name 'AssemblyClosure' -Domain 'Meta') } catch { $impl = '' }
                if ([string]::IsNullOrWhiteSpace($impl) -or -not (Test-Path -LiteralPath $impl)) {
                    $violations.Add(("[G4] {0}: 前置 assembly-closure 实现件不可解析（门禁落点 AssemblyClosure@Meta）" -f $file.Name))
                }
            }
            'binary-contract' {
                $rel = [string]$contract['ContractPreflight']['Script']
                if ([string]::IsNullOrWhiteSpace($rel) -or -not (Test-Path -LiteralPath (Join-Path $repoRoot $rel))) {
                    $violations.Add(("[G4] {0}: 前置 binary-contract 实现件缺失（{1}）" -f $file.Name, $rel))
                }
            }
        }
    }
}

Write-Host ''
if ($violations.Count -gt 0) {
    Write-Host ("  [FAIL] 违规 {0} 项" -f $violations.Count) -ForegroundColor Red
    foreach ($v in $violations) { Write-Host ("         {0}" -f $v) -ForegroundColor DarkRed }
    if ($Check) { exit 1 }
    exit 0
}
Write-Host '  [OK] 启动契约完备（字段完备 + 入口双向覆盖 + 零装载面路径）' -ForegroundColor Green
exit 0
