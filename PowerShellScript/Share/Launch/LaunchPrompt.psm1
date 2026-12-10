#requires -Version 7.0
<#
.SYNOPSIS
    启动面「陈旧确认」交互原语（唯一实现）。

.DESCRIPTION
    2026-11-15 的 300s 挂起是本件的负对照：无 TTY 时 Read-Host 行为未定义，
    对自动化等价于无限等待。因此本件只认「stdin 未重定向 + ConsoleHost」，
    不可交互时恒返回 Continue（零等待）。
    决定词受控（Rebuild | Continue），由调用方落 trace。
#>

$ErrorActionPreference = 'Stop'

function Test-LaunchPromptAvailable {
    [CmdletBinding()]
    param()

    try {
        if ([Console]::IsInputRedirected) { return $false }
    }
    catch { return $false }
    return ($Host.Name -eq 'ConsoleHost')
}

function Read-LaunchStaleDecision {
    <#
    .SYNOPSIS
        陈旧确认决定（Rebuild | Continue）；不可交互 / 读取失败 ⇒ Continue。
    #>
    [CmdletBinding()]
    param(
        [string]$PromptText = '  是否按上述清单重建并重试一次？[y/N]',
        [scriptblock]$AnswerProvider = $null
    )

    if ($null -eq $AnswerProvider) {
        if (-not (Test-LaunchPromptAvailable)) { return 'Continue' }
        $AnswerProvider = { param($text) Read-Host $text }
    }
    $answer = ''
    try { $answer = [string](& $AnswerProvider $PromptText) } catch { return 'Continue' }
    if ($answer.Trim() -match '^(?i)y(es)?$') { return 'Rebuild' }
    return 'Continue'
}

function Read-LaunchStaleGenerationDecision {
    <#
    .SYNOPSIS
        跨代处置决定（Build | Skip）—— 「是否编译」由人选择，脚本不自选。
    .DESCRIPTION
        不可交互（stdin 重定向 / 非 ConsoleHost）或读取失败 ⇒ 'Skip'（零等待；禁挂起自动化）。
        决定词受控，由调用方落 trace；答案只认 y/yes 与 n/no/空。
    #>
    [CmdletBinding()]
    param(
        [string]$PromptText = '  是否按票据闭包重建（编译）？[y/N]',
        [scriptblock]$AnswerProvider = $null
    )

    if ($null -eq $AnswerProvider) {
        if (-not (Test-LaunchPromptAvailable)) { return 'Skip' }
        $AnswerProvider = { param($text) Read-Host $text }
    }
    $answer = ''
    try { $answer = [string](& $AnswerProvider $PromptText) } catch { return 'Skip' }
    if ($answer.Trim() -match '^(?i)y(es)?$') { return 'Build' }
    return 'Skip'
}

function Resolve-LaunchBuildConfirm {
    <#
    .SYNOPSIS
        「是否编译」的唯一决策原语（跨代 / git 变更共用）—— 只回答 Build|Skip，不写账、不落盘。
    .DESCRIPTION
        顺序（表驱动，禁调用点各自拼分支）：
          显式意图（--build-only / Accept）⇒ Build（source=intent）
          Policy=build|skip              ⇒ 对应结论（source=policy）
          不可交互                        ⇒ NonInteractiveDefault（source=non-interactive）
          可交互                          ⇒ 询问；y⇒Build / 其余⇒Skip（source=user）
        答案原语复用 Read-LaunchStaleGenerationDecision（y/yes 与 n/no/空 的判定只有一处）。
    .OUTPUTS
        { Build(bool); Source('intent'|'policy'|'non-interactive'|'user') }
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][ValidateSet('Build', 'Skip')][string]$GateDecision,
        [ValidateSet('prompt', 'build', 'skip')][string]$Policy = 'prompt',
        [ValidateSet('Build', 'Skip')][string]$NonInteractiveDefault = 'Build',
        [switch]$ExplicitIntent,
        [string]$PromptText = '  是否编译？[y/N]',
        [scriptblock]$AnswerProvider = $null
    )

    if ($ExplicitIntent) { return [pscustomobject]@{ Build = $true; Source = 'intent' } }
    if ($Policy -eq 'build') { return [pscustomobject]@{ Build = $true; Source = 'policy' } }
    if ($Policy -eq 'skip') { return [pscustomobject]@{ Build = $false; Source = 'policy' } }
    if ($null -eq $AnswerProvider -and -not (Test-LaunchPromptAvailable)) {
        return [pscustomobject]@{ Build = ($NonInteractiveDefault -eq 'Build'); Source = 'non-interactive' }
    }
    $choice = Read-LaunchStaleGenerationDecision -PromptText $PromptText -AnswerProvider $AnswerProvider
    return [pscustomobject]@{ Build = ($choice -eq 'Build'); Source = 'user' }
}

function Test-LaunchStaleCause {
    <#
    .SYNOPSIS
        失败原因是否属于陈旧类（判据 = 词表 StalePatterns，禁在调用点另写正则）。
    #>
    [CmdletBinding()]
    param(
        [AllowEmptyCollection()][string[]]$Lines = @(),
        [AllowEmptyCollection()][string[]]$Patterns = @()
    )

    foreach ($line in @($Lines)) {
        $candidate = [string]$line
        foreach ($pattern in @($Patterns)) {
            if ($candidate -match $pattern) { return $true }
        }
    }
    return $false
}

function Read-LaunchStaleReport {
    <#
    .SYNOPSIS
        读取本次构建期间新写的陈旧证据（bake-stale-v1）；缺件/过期 ⇒ $null。
    .DESCRIPTION
        NotBeforeUtc 用于排除上一轮遗留证据（判据 = 文件写入时刻，不读报告内自述）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [datetime]$NotBeforeUtc = [datetime]::MinValue
    )

    $dir = Join-Path $RepoRoot 'BuildOutput\.build-gate'
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) { return $null }
    $files = @(Get-ChildItem -LiteralPath $dir -Filter 'bake-stale-*.json' -File -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTimeUtc -ge $NotBeforeUtc } |
        Sort-Object -Property LastWriteTimeUtc -Descending)
    if ($files.Count -eq 0) { return $null }
    try { return (Get-Content -LiteralPath $files[0].FullName -Raw -Encoding UTF8 | ConvertFrom-Json) }
    catch { return $null }
}

Export-ModuleMember -Function Test-LaunchPromptAvailable, Read-LaunchStaleDecision, Read-LaunchStaleGenerationDecision, Resolve-LaunchBuildConfirm, Test-LaunchStaleCause, Read-LaunchStaleReport
