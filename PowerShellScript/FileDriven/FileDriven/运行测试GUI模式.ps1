<#
.SYNOPSIS
    FileDriven GUI 模式测试运行器

.DESCRIPTION
    使用 --show-gui 强制 GUI 模式执行测试脚本，显示真实 WinForms 窗口，操作真实控件。
    不传参进入分层交互选择界面（文件夹 → 用例），输入 mode 可切换自动/手动模式。
    详细文档见: FileDriven\Docs\ 目录

.PARAMETER ScriptName
    要运行的测试脚本文件名，或路径式编号（2 / 2-3 / 2-* / run 2）：
      2            进入文件夹 2（只列出其下用例，不运行）
      2-3          定位并运行该用例
      2-* / run 2  批量运行文件夹 2 下全部用例
    不传参进入分层交互选择界面。

.PARAMETER List
    列出可用脚本。

.PARAMETER Info
    显示配置信息。

.PARAMETER Show
    显示指定脚本内容，后跟文件名。

.PARAMETER Dirs
    显示目录结构。

.PARAMETER Help
    显示帮助。

.EXAMPLE
    .\运行测试GUI模式.ps1 test_math_workflow.json
    .\运行测试GUI模式.ps1 --list
    .\运行测试GUI模式.ps1 --show test_math_operations.json
    .\运行测试GUI模式.ps1 --info
#>

param(
    [Parameter(Position=0)]
    [string]$ScriptName = "",

    [switch]$List,
    [switch]$Info,
    [string]$Show = "",
    [switch]$Dirs,
    [switch]$Help,

    # 日志查看模式
    # 不带参数：进入分层交互式日志查看器
    # 带参数：直接执行 log 命令，如 --log "level ERROR"
    [string]$Log = "",

    # 无头模式：不传 --show-gui，Launcher 以 CLI 模式（虚拟控件）执行，不弹出真实窗口。
    # 适用脚本/即时指令执行（结果经命名管道回读）；GUI 渲染/布局检查等功能不适用。
    [switch]$Headless,

    # Agent 请求体显式通道（有值命名参数）：不依赖 PowerShell 位置绑定。
    # 禁止 -Headless "<path>" 形态——无值 switch 后的路径会落到 Position=0 的 $ScriptName，被当作测试脚本执行。
    # 与位置参数 $ScriptName 互斥（同时给出即通道歧义，显式报错）。
    [string]$RequestFile = "",

    # 剩余位置参数：用于承载 `run 2` 这类被 bat 按空格拆开的指令（其余参数忽略）
    [Parameter(ValueFromRemainingArguments=$true)]
    [string[]]$RemainingArgs = @()
)

# ============================================
#  行级诊断日志（管道模式卡死可观测性）
#  日志文件: %TEMP%\fileDriven_launcher.log
#  所有关键步骤（Raw-Body 识别 / 合成脚本 / Launcher 启动 / 管道连接 / 超时）均落盘，
#  即使进程卡死也有最后轨迹可定位。
# ============================================

$script:LauncherLogPath = Join-Path $env:TEMP "fileDriven_launcher.log"

function Write-LauncherLog {
    <#
    .SYNOPSIS
        追加一行诊断日志到 %TEMP%\fileDriven_launcher.log（带时间戳）
    #>
    param([string]$Message)
    $stamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss.fff"
    try {
        ("[$stamp] $Message") | Add-Content -Path $script:LauncherLogPath -Encoding UTF8
    } catch {
        # 日志写入失败不阻断主流程
    }
}

function Resolve-InstantRequestBody {
    <#
    .SYNOPSIS
        即时指令请求体来源解析（唯一实现）：-RequestFile 显式命名参数 > 位置参数 $ScriptName > 环境变量 FILEDRIVEN_INSTANT_BODY。
    .DESCRIPTION
        显式通道（-RequestFile / 环境变量）不经 PowerShell 位置绑定；$ScriptName 只承载脚本名。
        -RequestFile 与 $ScriptName 互斥（同时给出即通道歧义，显式报错）。
        Agent 临时请求脚本（agent_tool_*）经位置参数传入 ⇒ 拒绝（禁止落回「当测试脚本执行」的旧歧义路径）。
        返回 @{ Body; Source; Error }（Source ∈ request-file|positional|env|none）。
    #>
    param([string]$RequestFile = "", [string]$EnvBody = "", [string]$ScriptName = "")

    if (-not [string]::IsNullOrWhiteSpace($RequestFile)) {
        if (-not [string]::IsNullOrWhiteSpace($ScriptName)) {
            return @{ Body = $null; Source = 'request-file'; Error = "同时给出脚本名（$ScriptName）与 -RequestFile，请求通道歧义；请二选一。" }
        }
        if (-not (Test-Path -LiteralPath $RequestFile)) {
            return @{ Body = $null; Source = 'request-file'; Error = "请求文件不存在：$RequestFile" }
        }
        try {
            $text = Get-Content -LiteralPath $RequestFile -Raw -Encoding UTF8
        }
        catch {
            return @{ Body = $null; Source = 'request-file'; Error = "请求文件读取失败：$($_.Exception.Message)" }
        }
        if ([string]::IsNullOrWhiteSpace($text)) {
            return @{ Body = $null; Source = 'request-file'; Error = "请求文件为空：$RequestFile" }
        }
        $parsedRequest = $null
        try { $parsedRequest = $text | ConvertFrom-Json } catch { $parsedRequest = $null }
        if ($null -ne $parsedRequest) {
            $props = @($parsedRequest.PSObject.Properties.Name)
            # FileDriven 脚本（含 commands 数组）⇒ 以绝对路径交给运行器；即时指令（含 action）⇒ 以 JSON 文本交给 Raw-Body 合成。
            if ($props -contains 'commands') {
                return @{ Body = (Resolve-Path -LiteralPath $RequestFile).Path; Source = 'request-file-script'; Error = $null }
            }
            if ($props -contains 'action') {
                return @{ Body = $text; Source = 'request-file'; Error = $null }
            }
        }
        return @{ Body = $null; Source = 'request-file'; Error = "请求文件既非 FileDriven 脚本（commands）也非即时指令（action）：$RequestFile" }
    }

    if (-not [string]::IsNullOrWhiteSpace($ScriptName)) {
        $probe = $ScriptName.Trim()
        if ([System.IO.Path]::GetFileName($probe) -like 'agent_tool_*') {
            return @{ Body = $null; Source = 'positional'; Error = "检测到 Agent 临时请求脚本经位置参数传入（$ScriptName）；请改用 -RequestFile <path> 显式通道。" }
        }
        return @{ Body = $ScriptName; Source = 'positional'; Error = $null }
    }

    if (-not [string]::IsNullOrWhiteSpace($EnvBody)) {
        return @{ Body = $EnvBody; Source = 'env'; Error = $null }
    }

    return @{ Body = $null; Source = 'none'; Error = $null }
}

function Wait-InteractivePause {
    <#
    .SYNOPSIS
        交互暂停的唯一实现（自动化出口）。
    .DESCRIPTION
        管道/重定向输入（Test-PipeMode）下**不等待**：无人值守通道必须立即返回并由调用方
        以契约退出码结束，禁以 Read-Host 挂起（2026-11-15 实测 300s+ 停住）。
        批量运行中同样不等待（原有语义）。手工 TTY 场景行为不变。
    #>
    param([string]$Prompt = '按回车键退出')

    if (Test-PipeMode) { return }
    if ($script:BatchRunning) { return }
    Read-Host $Prompt | Out-Null
}

# ============================================
#  结果契约（供 CI/自动化判定；不得只看 Launcher 自身退出码）
#    分类唯一真源 = Frame 的 ExecutionVerdictClassifier（完成行 verdict / exitCode / errored 字段）。
#    本脚本不再按 success/completed/errorMessage 二次分类：只搬运 token 与计数。
#    五类互斥（部分通过不被整体压成 Error）：
#      Pass         = 拿到了结论，全部通过（命令级 passed>0，failed=errored=0）
#      Fail         = 拿到了结论，存在断言/命令失败（passed/failed/errored/skipped 计数一并保留）
#      Error        = 有证据表明运行管线自身失败（管线级失败 / 预算超时截断）
#      Skip         = 拿到了结论，但没有任何用例被执行（全部跳过）
#      Inconclusive = 连可用结论都拿不到且无管线失败证据（无完成行 / 中途终止）
#                     —— 「没跑出结论」不得与「断言失败」共码（2026-11-15 跨代缺陷 D6）
#    退出码由分类结果单一派生（唯一映射表 = $script:VerdictExitCode）：
#      0 = Pass / 1 = Fail / 2 = Error / 3 = Skip / 4 = Inconclusive
#  格式: pass=<n> fail=<n> error=<n> skip=<n> inconclusive=<n>（用例级）+ 命令账 passed/failed/errored/skipped
# ============================================
$script:VerdictExitCode = [ordered]@{ Pass = 0; Fail = 1; Error = 2; Skip = 3; Inconclusive = 4 }
$script:RunStats = @{ Pass = 0; Fail = 0; Error = 0; Skip = 0; Inconclusive = 0 }
# 命令级总账：逐用例从完成行原样累加，只做搬运，不重算（19 通过 + 1 失败不再消失）
$script:CommandLedger = @{ Passed = 0; Failed = 0; Errored = 0; Skipped = 0 }
$script:RunRequested = $false

# 完成行（GUI / CLI 共用）唯一解析契约：字段名寻址，不按位置。
# 旧实现是一条位置正则（verdict 后必须紧跟 exitCode）；分类器新增 verdictReason 字段后整行不再匹配，
# 完成行明明存在却被记成「无结论」⇒ Inconclusive + 命令账 0/0/0/0。字段名寻址使增删字段不再破坏解析。
$script:CompletionMarker = '模式脚本执行完成:'
$script:CompletionUnparsedToken = '<unparsed>'
$script:CompletionFields = [ordered]@{
    success     = 'success=(?<v>true|false)'
    completed   = 'completed=(?<v>true|false)'
    verdict     = 'verdict=(?<v>[A-Za-z]+)'
    exitCode    = 'exitCode=(?<v>\d+)'
    errored     = 'errored=(?<v>\d+)'
    termination = 'termination=(?<v>[\w-]+)'
    declared    = 'declaredCommands=(?<v>\d+)'
    planned     = 'plannedCommands=(?<v>\d+|unknown)'
    settled     = 'settledCommands=(?<v>\d+)'
    unexecuted  = 'unexecutedCommands=(?<v>\d+|unknown)'
    buildResult = 'buildResult=(?<v>[\w-]+)'
    executed    = 'executedCommands=(?<v>\d+)'
    passed      = 'successCount=(?<v>\d+)'
    failed      = 'failCount=(?<v>\d+)'
    skipped     = 'skipped=(?<v>\d+)'
}

function Read-CompletionLine {
    <#
    .SYNOPSIS
        完成行唯一解析器：$null = 不是完成行；哈希表 = 命中完成行（缺失字段即不出现该键）。
    .DESCRIPTION
        命中标记但缺 verdict ⇒ 返回不含 verdict 的表，调用方以 CompletionUnparsedToken 入账（契约漂移 ⇒ Error），
        不得静默降级为 Inconclusive。
    #>
    param([string]$Line)

    if ([string]::IsNullOrEmpty($Line) -or -not $Line.Contains($script:CompletionMarker)) { return $null }

    $fields = @{}
    foreach ($key in $script:CompletionFields.Keys) {
        if ($Line -match $script:CompletionFields[$key]) { $fields[$key] = $matches['v'] }
    }
    return $fields
}

function Add-RunStat {
    param([ValidateSet('Pass', 'Fail', 'Error', 'Skip', 'Inconclusive')][string]$Kind)
    $script:RunStats[$Kind]++
}

function Get-RunExitCode {
    <#
        多例聚合：优先级 Error > Inconclusive > Fail > Pass > Skip，码值只来自 $script:VerdictExitCode（不另写数字）。
        「未定性」排在 Fail 之前：拿不到结论比断言失败更缺信息，不得被 Fail 掩盖。
    #>
    foreach ($kind in @('Error', 'Inconclusive', 'Fail', 'Pass')) {
        if ($script:RunStats[$kind] -gt 0) { return $script:VerdictExitCode[$kind] }
    }
    return $script:VerdictExitCode['Skip']
}

function Format-RunStats {
    return ("pass={0} fail={1} error={2} skip={3} inconclusive={4}" -f `
        $script:RunStats.Pass, $script:RunStats.Fail, $script:RunStats.Error, $script:RunStats.Skip, $script:RunStats.Inconclusive)
}

function Format-CommandLedger {
    param([int]$Passed = 0, [int]$Failed = 0, [int]$Errored = 0, [int]$Skipped = 0, [switch]$Run)
    if ($Run) {
        $Passed = $script:CommandLedger.Passed
        $Failed = $script:CommandLedger.Failed
        $Errored = $script:CommandLedger.Errored
        $Skipped = $script:CommandLedger.Skipped
    }
    return ("passed={0} failed={1} errored={2} skipped={3}" -f $Passed, $Failed, $Errored, $Skipped)
}

function Add-CaseVerdict {
    <#
        唯一用例入账点（替代旧的三分支判定函数）：
          - 分类不在本脚本：由 Frame ExecutionVerdictClassifier 产出（完成行 verdict / exitCode）。
          - 本函数只做：token 合法性校验、计数搬运、一行判定日志。
          - 无 token（完成行缺失）⇒ 分类器的 result-unavailable 行 ⇒ Error；这不是第二次分类，
            而是「没有分类结果」这一事实的唯一投影。
    #>
    param(
        [string]$Case = "",
        [string]$VerdictToken = "",
        [int]$Passed = 0,
        [int]$Failed = 0,
        [int]$Errored = 0,
        [int]$Skipped = 0,
        [int]$ClassifierExitCode = -1,
        [switch]$WithLedger,
        [string]$Source = "",
        # 内部执行账根因（ExecutionResultFailureRoot/Summary 原样搬运；只作字段，不参与分类）
        [string]$RootCause = ""
    )

    $hasToken = -not [string]::IsNullOrWhiteSpace($VerdictToken)
    # 无 token = 连分类结果都没有 ⇒ Inconclusive（未定性）；非空但非法 = 契约漂移 ⇒ Error
    $verdict = if (-not $hasToken) { 'Inconclusive' }
               elseif ($script:VerdictExitCode.Contains($VerdictToken)) { $VerdictToken }
               else { 'Error' }
    if ($hasToken -and -not $script:VerdictExitCode.Contains($VerdictToken)) {
        # 非空但非法 = 契约漂移（分类器新增了 token），显式报冲突而不是静默归并
        Write-Host ("  [契约冲突] 未识别的 verdict token: '{0}'（来源 {1}）→ 按 Error 入账" -f `
            $VerdictToken, $Source) -ForegroundColor Red
    }
    if ($ClassifierExitCode -ge 0 -and $ClassifierExitCode -ne $script:VerdictExitCode[$verdict]) {
        # 单例退出码由分类器给出；与本地契约表不一致即漂移，显式报冲突（两处打脸变为可观测）
        Write-Host ("  [契约冲突] verdict={0} 分类器 exitCode={1} ≠ 契约表 {2}" -f `
            $verdict, $ClassifierExitCode, $script:VerdictExitCode[$verdict]) -ForegroundColor Red
    }

    Add-RunStat $verdict
    if ($WithLedger) {
        $script:CommandLedger.Passed += $Passed
        $script:CommandLedger.Failed += $Failed
        $script:CommandLedger.Errored += $Errored
        $script:CommandLedger.Skipped += $Skipped
        $ledgerText = Format-CommandLedger -Passed $Passed -Failed $Failed -Errored $Errored -Skipped $Skipped
    } else {
        $ledgerText = "passed=0 failed=0 errored=0 skipped=0（无结果）"
    }

    $line = ("  [判定] {0} → {1}（命令 {2}；用例 {3}；退出码 {4}{5}）" -f `
        $Case, $verdict, $ledgerText, (Format-RunStats), (Get-RunExitCode),
        $(if ([string]::IsNullOrWhiteSpace($RootCause)) { '' } else { "；根因 $RootCause" }))
    Write-Host $line
    Write-LauncherLog (("[判定] {0} => {1} | 命令 {2} | 用例 {3} | exit={4} | 来源={5}{6}") -f `
        $Case, $verdict, $ledgerText, (Format-RunStats), (Get-RunExitCode), $Source,
        $(if ([string]::IsNullOrWhiteSpace($RootCause)) { '' } else { " | 根因=$RootCause" }))
}

function Write-HangDiagnostics {
    <#
    .SYNOPSIS
        卡死诊断：在管道空闲超时（判定测试卡死）强制终止前，向终端打印详细现场。
        现场 = 停滞位置（最后回读的脚本标题/结果行）+ Launcher 轨迹日志尾部 + 取证建议。
        说明：驱动侧只能拿到"停在哪一步"；锁归属/托管栈需进程侧看门狗或离线 dump（见设计稿）。
    #>
    param(
        [string]$ScriptPath,
        [int]$LauncherPid,
        [double]$StallSeconds,
        [string[]]$RecentOutput,
        [string]$LauncherLogPath,
        [int]$LauncherLogTail = 30
    )
    $stamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss.fff"
    Write-Host ""
    Write-Host ("=" * 70) -ForegroundColor Red
    Write-Host "  [卡死诊断] 测试无输出 $([int]$StallSeconds) 秒，判定卡死（PID=$LauncherPid 仍存活）" -ForegroundColor Red
    Write-Host "  时间: $stamp" -ForegroundColor Gray
    Write-Host "  脚本: $ScriptPath" -ForegroundColor Gray
    Write-Host ("-" * 70)
    Write-Host "  停滞位置（最后回读的 $($RecentOutput.Count) 行，倒序 = 最近最先）:" -ForegroundColor Cyan
    if ($RecentOutput.Count -gt 0) {
        $idx = $RecentOutput.Count - 1
        $shown = 0
        while ($idx -ge 0 -and $shown -lt 10) {
            $t = ($RecentOutput[$idx] | Out-String).TrimEnd("`r","`n")
            if ($t) { Write-Host "    $t" -ForegroundColor Gray; $shown++ }
            $idx--
        }
    } else {
        Write-Host "    （无任何回读输出——可能卡在启动/连接阶段，见下方 Launcher 轨迹）" -ForegroundColor Yellow
    }
    Write-Host ("-" * 70)
    Write-Host "  Launcher 轨迹日志尾部（$LauncherLogPath）:" -ForegroundColor Cyan
    try {
        $tailLines = @(Get-Content $LauncherLogPath -ErrorAction Stop | Select-Object -Last $LauncherLogTail)
        if ($tailLines.Count -gt 0) { foreach ($l in $tailLines) { Write-Host "    $l" -ForegroundColor Gray } }
        else { Write-Host "    （空）" -ForegroundColor Gray }
    } catch {
        Write-Host "    （读取失败: $($_.Exception.Message)）" -ForegroundColor Gray
    }
    Write-Host ("-" * 70)
    Write-Host "  取证建议:" -ForegroundColor Cyan
    Write-Host "    1) 若需锁归属/托管栈定性，请在卡死时尽快于另一终端抓全量 dump（本脚本打印后会自动终止进程）:" -ForegroundColor Gray
    $dumpPath = Join-Path $env:TEMP ("hang_" + $LauncherPid + ".dmp")
    $dumpCmd  = "dotnet-dump collect -p $LauncherPid -o `"$dumpPath`""
    Write-Host "         $dumpCmd" -ForegroundColor Gray
    Write-Host "    2) 命令级运行期遥测已接线(卡死 15s/30s 即时报 + 进程快照)；HangProbe 资源/持锁方级取证仍待 S3 接线。" -ForegroundColor Gray
    Write-Host ("=" * 70)
}

Write-LauncherLog "===== 运行测试GUI模式.ps1 启动 ====="
Write-LauncherLog "PSScriptRoot=$PSScriptRoot"

# ============================================
#  加载通用工具（从 PowerShellScript\Modules\ 加载）
# ============================================

$scriptModulesDir = Resolve-Path "$PSScriptRoot\..\..\..\PowerShellScript\Modules"

Write-LauncherLog "scriptModulesDir=$scriptModulesDir"

# ★ 使用 ProjectPaths 模块统一管理路径
Import-Module (Join-Path $scriptModulesDir "Core\ProjectPaths.psm1") -Force -DisableNameChecking

# ★ 同时点引入 ReadProjectConfig.ps1 到全局作用域
#   ProjectPaths.psm1 内部点引入了 ReadProjectConfig.ps1，但函数在模块作用域内，
#   后续 FileDrivenTestUtils.ps1 等脚本在全局作用域调用 Get-FileDrivenDir 等函数时找不到。
#   因此需要在全局作用域也点引入一次。
. (Join-Path $scriptModulesDir "Core\ReadProjectConfig.ps1")

. "$scriptModulesDir\FileDriven\FileDrivenTestUtils.ps1"
. "$scriptModulesDir\FileDriven\ScriptRunner.ps1"
. "$scriptModulesDir\FileDriven\LogOptions.ps1"

# ============================================
#  获取配置
# ============================================

$config = Get-FileDrivenConfig -ScriptPath $MyInvocation.MyCommand.Path
$projectRoot    = $config.ProjectRoot
$fileDrivenDir  = $config.FileDrivenDir
$scriptsDir     = $config.ScriptsDir
$aliases        = $config.Aliases

Write-LauncherLog "配置加载完成: ProjectRoot=$projectRoot"
Write-LauncherLog "ScriptsDir=$scriptsDir"
Write-LauncherLog "管道模式(Test-PipeMode)=$(Test-PipeMode) | FILEDRIVEN_INSTANT_BODY=$(if ($env:FILEDRIVEN_INSTANT_BODY) { '<非空>' } else { '(空)' })"

# ============================================
#  定义运行逻辑
#  框架约定：$runAction 签名统一为 param([string]$Action, [string]$Arg = "")
#  - $Action = "run": 运行测试脚本，$Arg 为脚本文件名
#  - $Action = "log": 日志查看，$Arg 为日志命令参数（如 "level ERROR"）
#  - $Action = "analyze": 代码路径分析，$Arg 为分析路径（可选）
# ============================================

$runAction = {
    param([string]$Action, [string]$Arg = "")

    if ($Action -eq "log") {
        # ★ 日志查看器改为从 JSON 文件读取，不再需要 LauncherDir
        # ★ 不再启动 --pipe 额外进程，也不需要 Find-LauncherDir
        # 加载日志查看器
        . "$PSScriptRoot\LogViewer.ps1"

        if ($Arg) {
            # --log "level ERROR" 带参数：直接执行单条 log 命令
            Write-Host ""
            Write-Host ("=" * 60)
            Write-Host "  执行日志命令: log $Arg"
            Write-Host ("=" * 60)
            Write-Host ""

            # ★ 优化：从 JSON 文件读取日志，不再通过管道进程
            Show-LogViewer -ProjectRoot $projectRoot -ExecCommand $Arg
        } else {
            # --log 不带参数：进入分层交互式日志查看器
            Show-LogViewer -ProjectRoot $projectRoot
        }
        return
    }

    # ★ Docker 容器管理分支 — 调用 Invoke-DockerReset.ps1
    if ($Action -eq "docker") {
        Write-Host ""
        Write-Host ("=" * 60)
        Write-Host "  Docker 容器管理"
        Write-Host ("=" * 60)
        Write-Host ""

        $dockerResetScript = Join-Path $projectRoot "PowerShellScript\Build\Invoke-DockerReset.ps1"
        if (-not (Test-Path $dockerResetScript)) {
            Write-Host "  [错误] 找不到 Docker 重置脚本: $dockerResetScript" -ForegroundColor Red
            Read-Host "  按回车键继续"
            return
        }

        # 显示 Docker 容器状态
        Write-Host "  正在检查 Docker 容器状态..."
        Write-Host ""

        # 检查 docker 是否可用
        $dockerOk = Get-Command "docker" -ErrorAction SilentlyContinue
        if (-not $dockerOk) {
            Write-Host "  [错误] Docker 不可用，请先安装 Docker Desktop" -ForegroundColor Red
            Read-Host "  按回车键继续"
            return
        }

        # 显示容器状态
        $containerName = "workflow-mcp-env"
        $state = docker inspect --format "{{.State.Status}}" $containerName 2>&1
        if ($LASTEXITCODE -eq 0) {
            $uptime = docker inspect --format "{{.State.StartedAt}}" $containerName 2>&1
            $mem = docker stats $containerName --no-stream --format "{{.MemUsage}}" 2>&1
            Write-Host "  容器: $containerName" -ForegroundColor White
            Write-Host "  状态: $(switch ($state) { 'running' { '✅ 运行中' } 'exited' { '⏹️  已停止' } default { "❓ $state" } })"
            if ($state -eq "running") {
                Write-Host "  内存: $mem"
            }
        } else {
            Write-Host "  容器: $containerName" -ForegroundColor White
            Write-Host "  状态: ❌ 不存在"
        }

        Write-Host ""
        Write-Host "  请选择操作:"
        Write-Host "    [1] L1 软重启（docker restart，释放内存）"
        Write-Host "    [2] L2 标准重置（docker compose down + up，保留数据）"
        Write-Host "    [3] L3 深度重置（docker compose down -v + up，清除所有数据）"
        Write-Host "    [0] 返回"
        Write-Host ""

        $choice = Read-Host "  请输入选择 (0-3)"
        switch ($choice) {
            "1" {
                Write-Host ""
                Write-Host "  执行 L1 软重启..."
                & $dockerResetScript -Level L1 -Force
            }
            "2" {
                Write-Host ""
                Write-Host "  执行 L2 标准重置..."
                & $dockerResetScript -Level L2 -Force
            }
            "3" {
                Write-Host ""
                Write-Host "  执行 L3 深度重置..."
                $backupChoice = Read-Host "  是否备份命名卷？(y/n, 默认 n)"
                if ($backupChoice -eq "y") {
                    $backupPath = Join-Path $projectRoot "Storage\DockerBackup"
                    & $dockerResetScript -Level L3 -Force -BackupPath $backupPath
                } else {
                    & $dockerResetScript -Level L3 -Force
                }
            }
            default {
                Write-Host "  已取消"
            }
        }

        Write-Host ""
        Read-Host "  按回车键继续"
        return
    }

    # ★ 新增：analyze 分支 — 运行 CodePathExplorer 代码路径分析
    if ($Action -eq "analyze") {

        Write-Host ""
        Write-Host ("=" * 60)
        Write-Host "  CodePathExplorer 代码路径分析"
        Write-Host ("=" * 60)
        Write-Host ""

        # 确定分析路径
        $analyzePath = if ($Arg) { $Arg } else { $projectRoot }

        # 生成批次 ID
        $timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
        $batchId = "CodePathAnalysis_$timestamp"

        # 日志输出目录
        $logDir = Join-Path $projectRoot "logs"

        Write-Host "  分析路径: $analyzePath"
        Write-Host "  日志目录: $logDir"
        Write-Host "  批次 ID : $batchId"
        Write-Host ""

        # ★ 批次注册由 C# 端 BatchLoggerBridge.RegisterBatch() 在程序启动时完成
        # ★ 不再通过环境变量传递批次信息（新日志模块使用 C# 内部 API）
        # 批次 ID 通过 --batch-id 命令行参数传递给 CodePathExplorer

        # 构建 CodePathExplorer 项目路径
        $cpeProject = Join-Path $projectRoot "Utilitys\CodePathExplorer\CodePathExplorer.csproj"

        if (-not (Test-Path $cpeProject)) {
            Write-Host "  [错误] 找不到 CodePathExplorer 项目: $cpeProject" -ForegroundColor Red
            Read-Host "  按回车键继续"
            return
        }

        Write-Host "  正在启动 CodePathExplorer 分析..."
        Write-Host ""

        # 调用 dotnet run 执行分析
        # --no-interactive 非交互模式（不等待按键）
        # --log-output 指定日志输出目录
        # --batch-id 指定批次 ID
        $process = Start-Process -FilePath "dotnet" -ArgumentList "run --project `"$cpeProject`" -- `"$analyzePath`" --no-interactive --log-output `"$logDir`" --batch-id `"$batchId`"" -Wait -PassThru -NoNewWindow

        if ($process.ExitCode -ne 0) {
            Write-Host ""
            Write-Host "  [错误] CodePathExplorer 分析失败，错误码: $($process.ExitCode)" -ForegroundColor Red
        } else {
            Write-Host ""
            Write-Host "  ============================================"
            Write-Host "   分析完成！"
            Write-Host "   分析结果已记录到日志系统"
            Write-Host "   可通过 'log' 命令查看分析详情"
            Write-Host "  ============================================"
        }

        Write-Host ""
        Read-Host "  按回车键继续"
        return
    }


    # ★ 批量运行分支（run-dir）：复用下面已有的 run 分支逐个执行，不另造 runner。
    #   $Arg 为相对 ScriptsDir 的文件夹路径（空串表示根目录）。
    if ($Action -eq "run-dir") {
        $script:RunRequested = $true
        $displayDir = if ([string]::IsNullOrWhiteSpace($Arg)) { "（根目录）" } else { $Arg }
        $batchFiles = @(Get-ScriptBatchFiles -ScriptsDir $scriptsDir -RelativeDir $Arg)
        if ($batchFiles.Count -eq 0) {
            # 空文件夹：提示即可，不抛错误、不中断调用方；按契约归入"全部跳过"（退出码 3）
            Write-Host "  [提示] 该文件夹无可用用例: $displayDir" -ForegroundColor Yellow
            Write-Host ("  汇总: {0}（已入账 0 个用例）→ 退出码 {1}（全部跳过）" -f `
                (Format-RunStats), (Get-RunExitCode)) -ForegroundColor Yellow
            return
        }

        Write-Host ""
        Write-Host ("=" * 60)
        Write-Host "  批量运行: $displayDir"
        Write-Host "  用例数量: $($batchFiles.Count)"
        Write-Host ("=" * 60)

        $script:BatchRunning = $true
        $batchWatch = [System.Diagnostics.Stopwatch]::StartNew()
        try {
            $batchIndex = 0
            foreach ($batchFile in $batchFiles) {
                $batchIndex++
                Write-Host ""
                Write-Host ("-" * 60)
                Write-Host ("  [批量 {0}/{1}] {2}  ({3})" -f $batchIndex, $batchFiles.Count, $batchFile.RelativePath, (Get-Date -Format "HH:mm:ss"))
                Write-Host ("-" * 60)
                $caseWatch = [System.Diagnostics.Stopwatch]::StartNew()
                & $runAction "run" $batchFile.RelativePath
                $caseWatch.Stop()
                Write-Host ("  [批量 {0}/{1}] 完成，耗时 {2:N1}s" -f $batchIndex, $batchFiles.Count, $caseWatch.Elapsed.TotalSeconds)
            }
        }
        finally {
            $script:BatchRunning = $false
        }
        $batchWatch.Stop()

        Write-Host ""
        Write-Host ("=" * 60)
        Write-Host ("  批量运行结束: {0}（共 {1} 个用例，总墙钟 {2:N1}s）" -f $displayDir, $batchFiles.Count, $batchWatch.Elapsed.TotalSeconds)
        Write-Host ("  汇总: {0}（已入账 {1} 个用例；命令 {2}）" -f `
            (Format-RunStats), ($script:RunStats.Pass + $script:RunStats.Fail + $script:RunStats.Error + $script:RunStats.Skip + $script:RunStats.Inconclusive), (Format-CommandLedger -Run))
        Write-Host ("  退出码: {0}" -f (Get-RunExitCode))
        Write-Host ("=" * 60)
        return
    }

    # ★ 以下代码仅 run 分支需要，log 分支不经过此处

    # ★ 运行意图在此唯一置位：早退（启动器目录缺失/脚本不存在/请求体解析失败）同样是「发起过运行」，
    #   否则这些 Error 不会进入汇总，脚本最终以 0 退出（契约漏账）。
    $script:RunRequested = $true

    # 查找启动器目录
    $findScript = Join-Path $scriptModulesDir "FileDriven\FindLauncherDir.ps1"
    $launcherDir = Find-LauncherDir -FindScriptPath $findScript -FileDrivenDir $fileDrivenDir
    if (-not $launcherDir) {
        Write-Host "[ERROR] 无法获取启动器目录" -ForegroundColor Red
        Add-CaseVerdict -Case $Arg -Source 'launcher-dir-missing'
        Wait-InteractivePause -Prompt '按回车键退出'
        return
    }

    # 设置路径别名环境变量
    Set-AliasEnvironment -Aliases $aliases -Overrides @{ "Output" = $launcherDir }

    # ★ 无头模式判定：-Headless 开关 → CLI 模式（虚拟控件，不弹窗）。
    #   仅脚本/即时指令执行适用；依赖 GUI 渲染/布局检查的功能不适用。
    $headlessRun = $Headless
    Write-LauncherLog "无头模式(headlessRun)=$headlessRun"

    # ★ 即时指令（Raw-Body）支持：
    #   当 $Arg 不是脚本文件路径，而是 JSON 请求体（含 "action" 且无 "commands"）时，
    #   视为即时指令——合成单命令脚本（exec AgentUi_RunJson requestJson=<body>）执行，
    #   复用既有 Launcher/管道/结果读回管线。使 LLM/脚本可经管道或参数直接投喂请求体，
    #   无需编写脚本文件。
    $synthesizedTemp = $null
    $isRawBody = $false
    $bodyParseError = $null
    $bodyLooksLikeJson = $false
    if (-not [string]::IsNullOrWhiteSpace($Arg)) {
        $trimmedArg = $Arg.TrimStart()
        $bodyLooksLikeJson = $trimmedArg.StartsWith("{") -or $trimmedArg.StartsWith("[")
        $parsedBody = $null
        try { $parsedBody = $Arg | ConvertFrom-Json } catch { $parsedBody = $null; $bodyParseError = $_.Exception.Message }
        if ($null -ne $parsedBody) {
            $propNames = @($parsedBody.PSObject.Properties.Name)
            if (($propNames -contains "action") -and ($propNames -notcontains "commands")) {
                $isRawBody = $true
            }
        }
    }

    Write-LauncherLog "Raw-Body 判别: isRawBody=$isRawBody bodyLooksLikeJson=$bodyLooksLikeJson bodyParseError=$bodyParseError"

    if ($isRawBody) {
        $bodyJson = $parsedBody | ConvertTo-Json -Depth 20 -Compress
        Write-Host "  [即时指令] 检测到 JSON 请求体，作为即时指令执行（不经脚本文件）" -ForegroundColor Cyan
        Write-Host "            请求体: $bodyJson" -ForegroundColor Gray
        # 可选 timeoutSec（顶层或 execution.timeoutSec）→ 命令级 timeout（毫秒）。
        # 长轮次（Cline/Claude 多分钟）不得被默认函数预算掐断。
        $timeoutSec = 0
        $topTimeout = $parsedBody.PSObject.Properties['timeoutSec']
        if ($null -ne $topTimeout) { [void][int]::TryParse([string]$topTimeout.Value, [ref]$timeoutSec) }
        if ($timeoutSec -le 0) {
            $execProp = $parsedBody.PSObject.Properties['execution']
            if ($null -ne $execProp -and $null -ne $execProp.Value) {
                $nested = $execProp.Value.PSObject.Properties['timeoutSec']
                if ($null -ne $nested) { [void][int]::TryParse([string]$nested.Value, [ref]$timeoutSec) }
            }
        }
        $timeoutMs = if ($timeoutSec -gt 0) { $timeoutSec * 1000 } else { 0 }
        $synthesizedTemp = Join-Path $env:TEMP "fileDriven_instant_$([System.Guid]::NewGuid().ToString('N')).json"
        Write-LauncherLog "[即时指令] 合成临时脚本: $synthesizedTemp (timeoutMs=$timeoutMs)"
        # 结构化参数协议（F-12）：requestJson 以 UTF-8 Base64 承载，KeyValueArguments 识别 b64: 前缀解码；
        # 与 C# FileDrivenArgumentCodec 同口径，不再依赖引号/撇号转义。
        $bodyBase64 = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($bodyJson))
        $command = [ordered]@{
            action = "exec"
            target = "AgentUi_RunJson"
            value  = "requestJson=b64:$bodyBase64"
            output = "resultTextBox"
        }
        if ($timeoutMs -gt 0) { $command['timeout'] = $timeoutMs }
        $scriptObj = [ordered]@{
            description = "即时指令（Raw-Body 合成脚本）"
            script      = "instant_command"
            commands    = @($command)
        }
        $scriptObj | ConvertTo-Json -Depth 20 | Set-Content -Path $synthesizedTemp -Encoding UTF8
        $Arg = $synthesizedTemp
    } elseif ($bodyLooksLikeJson) {
        # 形似 JSON 请求体（以 {/[ 开头）但解析失败 → 给出解析诊断，而非"脚本不存在"
        Write-Host "[错误] JSON 请求体解析失败（可能是转义或引号问题）:" -ForegroundColor Red
        Write-Host "  $bodyParseError" -ForegroundColor Red
        Write-Host "  请确认为合法 JSON（路径反斜杠需写为 \\）后重试。" -ForegroundColor Yellow
        Add-CaseVerdict -Case "即时指令(Raw-Body)" -Source 'raw-body-parse-failed'
        Wait-InteractivePause -Prompt '按回车键退出'
        return
    }

    # 运行测试脚本（即时指令时直接使用合成临时脚本绝对路径）
    $testPath = if ($isRawBody) {
        $synthesizedTemp
    } elseif ([System.IO.Path]::IsPathRooted($Arg)) {
        $Arg
    } else {
        Join-Path $scriptsDir $Arg
    }

    if (-not (Test-Path $testPath)) {
        Write-Host "[错误] 测试脚本不存在: $testPath"
        Write-Host ""
        Write-Host "可用的测试脚本:"
        $scripts = Get-ScriptFiles -ScriptsDir $scriptsDir
        $scripts | ForEach-Object { Write-Host "  $($_.Name)" }
        Add-CaseVerdict -Case $Arg -Source 'script-not-found'
        Wait-InteractivePause -Prompt '按回车键退出'
        return
    }

    $launcherExe = "$launcherDir\FileDriven.Launcher.exe"

    # S4·部署单轨校验：launcher 目录内关键 DLL 须不早于 CsharpPrj\BuildOutput 根布局（MainProj.sln 输出）最新构建。
    # 若 launcher 侧 DLL 早于 MainProj 输出 → 运行将加载旧 DLL（部署双轨风险），黄色告警提示重建 FileDriven.sln。
    # 注：固定比较根路径（不递归）——CsharpPrj\BuildOutput\Debug\ 等次级布局含测试构建产物，递归会命中错误基准。
    $deploymentCsharpRoot = Join-Path $projectRoot "CsharpPrj\BuildOutput"
    foreach ($deploymentKey in @("FrontEndDriven.dll", "Share.LayoutAnalysis.dll")) {
        $deployedPath = Join-Path $launcherDir $deploymentKey
        if (-not (Test-Path $deployedPath)) { continue }
        $canonicalPath = Join-Path $deploymentCsharpRoot $deploymentKey
        if (-not (Test-Path $canonicalPath)) { continue }
        $deployedTime = (Get-Item $deployedPath).LastWriteTime
        $canonicalTime = (Get-Item $canonicalPath).LastWriteTime
        if ($deployedTime -lt $canonicalTime) {
            Write-Host "[警告] 部署双轨风险: $deploymentKey 时间戳早于 CsharpPrj\BuildOutput 最新构建" -ForegroundColor Yellow
            Write-Host "        launcher=$deployedTime  CsharpPrj=$canonicalTime" -ForegroundColor Yellow
            Write-Host "        请重新构建 FileDriven.sln（MainProj.sln 先于 FileDriven.sln）以确保部署单轨" -ForegroundColor Yellow
        }
    }

    Write-Header "FileDriven GUI 模式测试运行器"
    Write-Host ""
    Write-Info "启动器" $launcherExe
    Write-Info "测试脚本" $testPath
    Write-Info "运行模式" $(if ($headlessRun) { "CLI (--headless，无窗口)" } else { "GUI (--show-gui)" })
    Write-Host ""
    if ($headlessRun) {
        Write-Host "  说明: 无头模式（CLI 虚拟控件），不弹出窗口"
        Write-Host "        结果经日志/命名管道回显"
    } else {
        Write-Host "  说明: 将显示真实 WinForms 窗口"
        Write-Host "        脚本中的 set/get 操作真实控件"
        Write-Host "        请勿在纯命令行环境中运行"
    }
    Write-Host ""
    Write-Header ""

    # 切换回项目根目录执行
    # ★ 单例结果状态：分类结论与四类计数均由完成行回读（分类发生在 Frame 分类器），缺行按 Error 计
    $caseSawCompletion = $false
    $caseVerdictToken = ""
    $caseExitCode = -1
    $casePassed = 0
    $caseFailed = 0
    $caseErrored = 0
    $caseSkipped = 0
    # 内部执行账（与命令账不同源）：缺完成行时它是「失败到哪一步」的唯一证据，原样搬运到判定行
    $caseFailureRoot = ""
    $caseFailureSummary = ""
    $caseStatRecorded = $false

    Push-Location $projectRoot

    try {
        # ★ 生成唯一管道名称，用于 PowerShell 与 Launcher 进程间通信
        # ★ Launcher 连接后，所有 Console.WriteLine 输出通过管道传回 PowerShell
        $pipeName = "FileDrivenPipe_$([System.Guid]::NewGuid().ToString("N"))"

        # ★ 创建命名管道服务器（在 PowerShell 端）
        # ★ Launcher 作为客户端连接，把 Console.Out 重定向到管道
        # ★ 使用 WaitForConnectionAsync 替代轮询 IsConnected，避免 .NET 版本兼容性问题
        $pipeServer = New-Object System.IO.Pipes.NamedPipeServerStream($pipeName, [System.IO.Pipes.PipeDirection]::In)
        $pipeReader = $null

        try {
            # 执行启动器（GUI 应用程序会自动打开新窗口；无头模式为 CLI 虚拟控件）
            if ($headlessRun) {
                Write-Host "  正在无头模式执行（CLI 虚拟控件，不弹窗）..."
            } else {
                Write-Host "  正在启动测试窗口..."
            }

            # ★ 读取日志输出模式环境变量（由 bat 脚本设置）
            # ★ Console 模式：日志直接打印到控制台，不写入数据库
            # ★ Database 模式（默认）：日志写入内存仓库，Shutdown 时刷入 SQLite
            $logOutputMode = [System.Environment]::GetEnvironmentVariable("LOG_OUTPUT_MODE")
            if ([string]::IsNullOrEmpty($logOutputMode)) {
                $logOutputMode = "database"
            }

            # ★ 读取 UI 排布打印选项（由 bat 脚本通过 FILEDRIVEN_LOG_OPTION 环境变量设置）
            # ★ 通过 LogOptions.ps1 模块转换为 --log 参数值
            $logCategories = Get-LogCategoriesFromOption

            # ★ 构建带管道名称的参数
            if ($headlessRun) {
                $baseArgs = "--pipe-name `"$pipeName`" --file `"$testPath`" --log-mode $logOutputMode"
            } else {
                $baseArgs = "--show-gui --pipe-name `"$pipeName`" --file `"$testPath`" --log-mode $logOutputMode"
            }
            if ($logCategories) {
                $baseArgs += " --log `"$logCategories`""
            }
            $runMode = Get-RunMode
            # ★ 时限单源（D2）：命令预算由本脚本决定并写入子进程环境，框架只读 FILEDRIVEN_COMMAND_TIMEOUT_MS。
            #   命令预算 = 空闲判死上限 - 5s：两者不再各持一套阈值（旧实现框架 300s / 测试 120s 互不知情）。
            $envIdle = 0
            if ([int]::TryParse($env:FILEDRIVEN_IDLE_TIMEOUT_MS, [ref]$envIdle) -and $envIdle -gt 0) {
                $idleTimeoutMs = $envIdle
            } else {
                # 管道模式同样承担宿主冷启动（Agent 自装配 30–70s），默认空闲阈值不得短于启动预算。
                $idleTimeoutMs = if (Test-PipeMode) { 120000 } else { 120000 }
            }
            $env:FILEDRIVEN_COMMAND_TIMEOUT_MS = [string][Math]::Max(1000, $idleTimeoutMs - 5000)
            if ($runMode -eq "manual") {
                # 手动模式：不自动关闭
                $process = Start-Process -FilePath $launcherExe -ArgumentList $baseArgs -PassThru `
                    -WorkingDirectory $projectRoot
            } else {
                # 自动模式：使用 --auto-close 让启动器自动关闭
                if ($headlessRun) {
                    Write-Host "  [自动模式] 无头执行（--auto-close），等待测试完成..."
                } else {
                    Write-Host "  [自动模式] 启动测试窗口（--auto-close），等待测试完成..."
                }
                $process = Start-Process -FilePath $launcherExe -ArgumentList "$baseArgs --auto-close" -PassThru `
                    -WorkingDirectory $projectRoot
            }

            # ★ 等待 Launcher 连接管道（带超时保护）
            # ★ 使用 WaitForConnectionAsync + Task.WaitAny 实现可超时的异步等待
            # ★ 替代旧的轮询 IsConnected 方式，避免 .NET 版本兼容性问题
            Write-Host "  等待 Launcher 连接..."
            $pipeConnected = $false
            $connectMaxWaitMs = 15000  # 15 秒连接超时

            # ★ 启动异步等待连接
            $connectTask = $pipeServer.WaitForConnectionAsync()
            $timeoutTask = [System.Threading.Tasks.Task]::Delay($connectMaxWaitMs)
            $completedIndex = [System.Threading.Tasks.Task]::WaitAny($connectTask, $timeoutTask)

            if ($completedIndex -eq 0) {
                # 连接成功（connectTask 完成）
                $pipeConnected = $true
                $pipeReader = New-Object System.IO.StreamReader($pipeServer)
                Write-Host "  Launcher 已连接，开始接收输出..."
                Write-Host ""
            } else {
                # 超时（timeoutTask 完成）
                Write-Host ""
                Write-Host "[超时] Launcher 在 $connectMaxWaitMs ms 内未连接管道" -ForegroundColor Yellow

                # ★ 检查 Launcher 进程是否已退出
                if ($process.HasExited) {
                    Write-Host "[错误] Launcher 进程已退出，未能连接管道" -ForegroundColor Red
                    Write-Host "[错误] 请检查 Launcher 初始化是否成功" -ForegroundColor Red
                } else {
                    Write-Host "[超时] 正在强制终止 Launcher..." -ForegroundColor Yellow
                    $process.Kill()
                }

                # ★ 检查 Fallback 日志文件（Launcher 端管道连接失败时写入）
                # ★ 用于诊断管道连接失败的原因
                $fallbackLogs = Get-ChildItem "$env:TEMP\FileDriven_PipeFallback_*.log" `
                    | Sort-Object LastWriteTime -Descending `
                    | Select-Object -First 3
                if ($fallbackLogs) {
                    Write-Host ""
                    Write-Host "[诊断] 发现 Launcher Fallback 日志文件:" -ForegroundColor Cyan
                    foreach ($log in $fallbackLogs) {
                        Write-Host "  $($log.FullName)" -ForegroundColor Cyan
                        $logContent = Get-Content $log.FullName
                        foreach ($line in $logContent) {
                            Write-Host "    $line" -ForegroundColor Gray
                        }
                        Write-Host ""
                    }
                }
            }

            # ★ 实时读取管道数据，原样显示
            # ★ Launcher 的所有 Console.WriteLine 输出都会通过管道传过来
            # ★ 采用"空闲超时"而非"总墙钟超时"：只要测试持续产出输出就绝不强制中断，
            #   仅当连续 N 秒无任何输出时才判定为卡死（落实"正常运行不中断"原则）。
            # ★ 使用异步读取（ReadLineAsync），使空闲超时检查能够真正触发
            #   （阻塞式 ReadLine() 卡在等待时到不了超时检查点，会导致迟到的假超时误杀）。
            # ★ 强制终止前守卫：进程已正常退出时不再打印"[超时]"。
            # ★ 若管道未连接（$pipeConnected = $false），跳过读取循环
            if ($pipeConnected) {
                # ★ 管道模式（Test-PipeMode）空闲超时收紧为 30s——管道输入无 TTY，
                #   用户无法手动干预，长时间无输出按卡死处理比长时间等待更可诊断
                # ★ 例外：显式设置 FILEDRIVEN_IDLE_TIMEOUT_MS 时以其为准（覆盖两种默认）——
                #   用于「等待外部服务冷启动/长任务」的脚本（如 Produce env.start 冷启动 ComfyUI），
                #   此类阶段本就不产生日志，30s 阈值会把正常等待误判为卡死。
                # ★ 时限单源：$idleTimeoutMs 已在启动前由 FILEDRIVEN_IDLE_TIMEOUT_MS 决定，
                #   命令预算同步写入 FILEDRIVEN_COMMAND_TIMEOUT_MS（见启动段），此处不再重算第二套阈值。
                $idleCheckMs   = 500     # 空闲检查间隔（毫秒）
                $idle = [System.Diagnostics.Stopwatch]::StartNew()
                # ★ 卡死诊断缓冲：保留最近 N 条回读输出，供空闲超时（判定卡死）时定位停滞步骤
                $recentOutput = [System.Collections.Generic.List[string]]::new()
                $recentOutputCap = 20
                $readTask = $null
                Write-LauncherLog "开始管道读取循环 | idleTimeoutMs=$idleTimeoutMs | 管道模式=$(Test-PipeMode)"

                while ($true) {
                    # ★ 复用/启动异步读取任务（同一 StreamReader 同时仅允许一个挂起读）
                    if ($null -eq $readTask -or $readTask.IsCompleted) {
                        if ($null -ne $readTask -and $readTask.IsCompleted) { $readTask.Dispose() }
                        $readTask = $pipeReader.ReadLineAsync()
                    }

                    # ★ 等待读完成或到达空闲检查点（不阻塞，可被超时中断）
                    $delayTask = [System.Threading.Tasks.Task]::Delay($idleCheckMs)
                    $idx = [System.Threading.Tasks.Task]::WaitAny($readTask, $delayTask)

                    # 读任务完成
                    if ($idx -eq 0 -and $readTask.IsCompleted) {
                        $line = $null
                        try {
                            $line = $readTask.GetAwaiter().GetResult()
                        } catch {
                            break  # 管道读取异常，视为已关闭
                        }
                        if ($null -ne $line) {
                            Write-Host $line
                            # ★ 捕获最终结果行（唯一的判定依据；Launcher 自身退出码在 EOF 时尚未可靠落定）
                            #   分类结论（verdict/exitCode）与四类计数均来自这一行，脚本不再二次分类。
                            #   解析按字段名寻址：分类器新增字段不会让整行失配（旧位置正则的死因）。
                            $completion = Read-CompletionLine $line
                            if ($null -ne $completion) {
                                $caseSawCompletion = $true
                                # 命中完成行但缺 verdict = 字段契约漂移 ⇒ 非法 token 走 Error，
                                # 不再静默落入「无结论」分支（否则 17 通过 + 1 失败会从账面消失）。
                                $caseVerdictToken = if ($completion.ContainsKey('verdict')) {
                                    $completion['verdict']
                                } else {
                                    $script:CompletionUnparsedToken
                                }
                                if ($completion.ContainsKey('exitCode')) { $caseExitCode = [int]$completion['exitCode'] }
                                if ($completion.ContainsKey('errored')) { $caseErrored = [int]$completion['errored'] }
                                if ($completion.ContainsKey('passed')) { $casePassed = [int]$completion['passed'] }
                                if ($completion.ContainsKey('failed')) { $caseFailed = [int]$completion['failed'] }
                                if ($completion.ContainsKey('skipped')) { $caseSkipped = [int]$completion['skipped'] }
                            }
                            # ★ 内部执行账根因行（每根因一条）：缺完成行时证明「已经跑到断言层」，
                            #   与命令账 0/0/0/0 并存时不再各说一套（只搬运文本，不改分类）。
                            if ($line -match 'ExecutionResultFailureRoot\s+root=(?<root>.+?)\s*$') {
                                $caseFailureRoot = $matches['root'].Trim()
                            }
                            if ($line -match 'ExecutionResultFailureSummary\s+(?<sum>.+?)\s*$') {
                                $caseFailureSummary = $matches['sum'].Trim()
                            }
                            # ★ 维护卡死诊断缓冲（保序、只留最近 N 条，天然去掉空行噪声可选——保留全部便于定位）
                            $recentOutput.Add($line)
                            if ($recentOutput.Count -gt $recentOutputCap) {
                                $recentOutput.RemoveAt(0)
                            }
                            $idle.Restart()  # 有输出 → 重置空闲计时
                            continue
                        }
                        # ReadLineAsync 返回 null → 管道已关闭（EOF），测试结束
                        break
                    }

                    # 空闲超时检查：仅当进程仍在运行（确实卡死）才打印详细诊断并强制终止
                    if ($idle.ElapsedMilliseconds -gt $idleTimeoutMs) {
                        if ($process.HasExited) {
                            break  # 进程已退出但管道未关闭 → 正常结束，避免误报
                        }
                        $stallSeconds = [math]::Round($idle.ElapsedMilliseconds / 1000.0, 1)
                        # ★ 打印详细卡死诊断（停滞步骤/脚本/PID/轨迹日志尾部/取证建议），再强制终止
                        Write-HangDiagnostics `
                            -ScriptPath $testPath `
                            -LauncherPid $process.Id `
                            -StallSeconds $stallSeconds `
                            -RecentOutput $recentOutput `
                            -LauncherLogPath $script:LauncherLogPath
                        Write-Host ""
                        Write-Host "[超时] 连续 $([int]($idleTimeoutMs / 1000)) 秒无输出，判定测试卡死，正在强制终止..." -ForegroundColor Yellow
                        Write-LauncherLog "[卡死] 连续 $([int]($idleTimeoutMs / 1000)) 秒无输出，强制终止 Launcher PID=$($process.Id)"
                        if (-not $process.HasExited) { $process.Kill() }
                        break
                    }

                    # 进程已退出且管道已关闭 → 正常结束
                    if ($process.HasExited -and (-not $pipeServer.IsConnected -or $pipeServer.CanRead -eq $false)) {
                        break
                    }
                }
                if ($null -ne $readTask -and $readTask.IsCompleted) { $readTask.Dispose() }
            } else {
                # ★ 管道未连接，等待 Launcher 进程退出
                Write-Host "[警告] 管道未连接，等待 Launcher 进程退出..." -ForegroundColor Yellow
                $process.WaitForExit()
            }

            # 显示退出状态
            # ★ EOF 后 Launcher 可能尚未完全退出：短暂等待再读 ExitCode，避免打印空错误码。
            # ★ Launcher 进程退出码 ≠ 判定契约退出码（前者只表示进程自身状态）。两者共用数字空间
            #   正是「日志说 1、契约说 2」的来源，故此处显式改名，契约码只在 [判定] 行给出。
            Write-Host ""
            $launcherExit = $null
            try {
                if (-not $process.HasExited) { $null = $process.WaitForExit(3000) }
                $process.Refresh()
                if ($process.HasExited) { $launcherExit = $process.ExitCode }
            } catch { }
            Write-LauncherLog "Launcher 进程退出码（不参与判定）: $(if ($null -ne $launcherExit) { $launcherExit } else { '(未取得)' })"
            if ($null -ne $launcherExit) {
                Write-Host ("[完成] 测试执行结束（Launcher 进程退出码: {0}，不参与判定；契约退出码见下方 [判定] 行）" -f $launcherExit)
            } else {
                Write-Host "[完成] 测试执行结束（Launcher 进程退出码: 未取得，不参与判定；契约退出码见下方 [判定] 行）"
            }

            if ($runMode -eq "manual" -and -not (Test-PipeMode) -and -not $script:BatchRunning) {
                Write-Host ""
                Wait-InteractivePause -Prompt '按回车键继续'
            }
        }
        finally {
            if ($pipeReader) { $pipeReader.Dispose() }
            if ($pipeServer) { $pipeServer.Dispose() }
        }

        # ★ 单例入账（唯一入口）：完成行带 verdict ⇒ 原样采用；缺行 ⇒ 未定性(Inconclusive, exit 4)。
        #   四类命令计数随判定一起入账，19 通过 + 1 失败不会再从账面消失。
        # ★ 唯一例外（进程成功早退）：完成行缺失，但 Launcher 退出码 = 0 且没有采集到失败根因。
        #   FileDriven.Launcher/Program.cs 对 result.Success=false 与异常一律置 1，因此 0 是
        #   「执行体完整跑完且无失败」的可靠进程事实；此时缺行属于管道收尾竞态，不应把绿用例降成 Inconclusive。
        $exit0Fallback = (-not $caseSawCompletion) -and ($null -ne $launcherExit) -and ($launcherExit -eq 0) `
            -and ($caseFailed -eq 0) -and ($caseErrored -eq 0) -and (-not $caseFailureRoot)
        if ($exit0Fallback) { $caseVerdictToken = 'Pass'; $caseExitCode = 0 }

        $rootCauseText = if ($caseFailureRoot -and $caseFailureSummary) { "$caseFailureRoot / $caseFailureSummary" }
                         elseif ($caseFailureRoot) { $caseFailureRoot }
                         else { $caseFailureSummary }
        Add-CaseVerdict -Case $Arg -VerdictToken $caseVerdictToken `
            -Passed $casePassed -Failed $caseFailed -Errored $caseErrored -Skipped $caseSkipped `
            -ClassifierExitCode $caseExitCode -WithLedger -RootCause $rootCauseText `
            -Source $(if ($exit0Fallback) { 'completion-line-missing-exit0' }
                        elseif (-not $caseSawCompletion) { 'completion-line-missing' }
                        elseif ($caseVerdictToken -eq $script:CompletionUnparsedToken) { 'completion-line-drift' }
                        else { 'completion-line' })
        $caseStatRecorded = $true
    }
    finally {
        # 即时指令合成的临时脚本清理
        if ($synthesizedTemp -and (Test-Path $synthesizedTemp)) {
            Remove-Item $synthesizedTemp -Force
        }
        Pop-Location
        # ★ 异常路径兜底：未入账的 run 一律按 error 计，避免静默漏计（仍走唯一入账点）
        if (-not $caseStatRecorded -and $script:RunRequested) {
            Add-CaseVerdict -Case $Arg -Source 'aborted-before-completion'
            $caseStatRecorded = $true
        }
    }
}

# ============================================
#  即时指令支持：请求体可由 -RequestFile（显式有值命名参数）、环境变量 FILEDRIVEN_INSTANT_BODY
#  或位置参数 $ScriptName（兼容形态）传入；run 分支自动识别为即时指令（Raw-Body），不经文件解析。
#  优先级：-RequestFile > 位置参数 $ScriptName > FILEDRIVEN_INSTANT_BODY（来源解析唯一实现 = Resolve-InstantRequestBody）。
# ============================================
$envInstantBody = [System.Environment]::GetEnvironmentVariable("FILEDRIVEN_INSTANT_BODY")
$instantRequestBody = Resolve-InstantRequestBody -RequestFile $RequestFile -EnvBody $envInstantBody -ScriptName $ScriptName
if (-not [string]::IsNullOrWhiteSpace($instantRequestBody.Error)) {
    Write-Host "[错误] $($instantRequestBody.Error)" -ForegroundColor Red
    exit 1
}
if ($instantRequestBody.Source -in @('request-file', 'request-file-script', 'env')) {
    $ScriptName = $instantRequestBody.Body
}

# ★ 兼容双横线写法（bat 文档中的 --list/--info/--dirs/--help/--show）：
#   powershell -File 只把单横线识别为参数名，--list 会作为位置参数落到 $ScriptName。
switch ($ScriptName.ToLower()) {
    '--list' { $List = $true;  $ScriptName = "" }
    '--info' { $Info = $true;  $ScriptName = "" }
    '--dirs' { $Dirs = $true;  $ScriptName = "" }
    '--help' { $Help = $true;  $ScriptName = "" }
    '--show' {
        if ($RemainingArgs.Count -gt 0) { $Show = $RemainingArgs[0] }
        $ScriptName = ""
    }
    '--log' {
        if ($RemainingArgs.Count -gt 0) {
            # --log "level ERROR"：与 -Log 等价，交给 LogViewer 执行单条命令
            $Log = ($RemainingArgs -join ' ')
            $ScriptName = ""
        } else {
            # --log 不带参数：直接进入分层交互式日志查看器
            & $runAction "log" ""
            exit 0
        }
    }
}

# ============================================
#  预处理：解析路径式编号参数（按文件夹分层）
#    2            只显示文件夹 2 的内容（不运行）
#    2-3 / 2-3-4  定位到用例并直接运行（末级必须是文件）
#    run 2 / 2-*  批量运行文件夹 2 下全部用例（含子文件夹）
#  路径编号始终从 ScriptsDir 根目录起算；非法编号给出提示并列出根目录。
# ============================================

if (-not [string]::IsNullOrWhiteSpace($ScriptName)) {
    $spec = $ScriptName.Trim()

    # bat 按空格拆分 `run 2` 时，把剩余参数拼回指令
    if ($spec -match '(?i)^run$' -and $RemainingArgs.Count -gt 0) {
        $spec = "run " + ($RemainingArgs -join ' ')
    }

    if ($spec -match '^(run|run:|\d|\*)') {
        $resolved = Resolve-ScriptCatalogSpec -ScriptsDir $scriptsDir -Spec $spec

        switch ($resolved.Kind) {
            'File' {
                if ($resolved.Batch) {
                    Write-Host "  [错误] '$spec' 指向单个文件，不能按文件夹批量运行" -ForegroundColor Red
                    exit 1
                }
                Write-Host "  [自动解析] $spec → $($resolved.RelativePath)" -ForegroundColor Cyan
                $ScriptName = $resolved.RelativePath
            }
            'Folder' {
                if ($resolved.Batch -or $spec -match '(?i)^run') {
                    & $runAction "run-dir" $resolved.RelativePath
                    exit (Get-RunExitCode)
                }
                # 未加 * / run：仅进入该文件夹查看内容
                Write-Host ""
                Write-Host ("=" * 44)
                Write-Host "  文件夹: $($resolved.RelativePath)"
                Write-Host ("=" * 44)
                Write-Host ""
                Show-ScriptTree -ScriptsDir $scriptsDir -RelativeDir $resolved.RelativePath
                Write-Host ""
                Write-Host "  提示: 批量运行请用 run $spec 或 $spec-*" -ForegroundColor Yellow
                Write-Host ""
                exit 0
            }
            default {
                Write-Host "  [错误] $($resolved.Message)" -ForegroundColor Red
                Write-Host ""
                Write-Host "  根目录分层:"
                Show-ScriptTree -ScriptsDir $scriptsDir
                Write-Host ""
                exit 1
            }
        }
    }
}

# ============================================
#  创建运行器并执行
#  所有操作（包括 --log）统一由 ScriptRunner.Invoke 分发，
#  框架统一管理调用约定（$runAction($Action, $Arg)），
#  不再在顶层拦截，确保框架暂停逻辑对所有操作生效。
# ============================================

$runner = New-ScriptRunner `
    -Config $config `
    -RunAction $runAction `
    -Title "FileDriven GUI 模式测试运行器" `
    -ScriptName (Split-Path -Leaf $MyInvocation.MyCommand.Path) `
    -ExtraCommands @{
        "log" = "查看日志（分层交互式日志查看器）"
        "analyze" = "代码路径分析（CodePathExplorer）"
        "docker" = "Docker 容器管理（重启/重置）"
    }

$runner.Invoke($ScriptName, $List, $Info, $Show, $Dirs, $Help, $Log)

# ============================================
#  退出码：只有真正发起过运行才按契约返回；--list/--info/--help 等非运行操作仍为 0
# ============================================
if ($script:RunRequested) {
    Write-Host ""
    Write-Host ("  汇总: {0}（已入账 {1} 个用例；命令 {2}）→ 退出码 {3}" -f `
        (Format-RunStats), ($script:RunStats.Pass + $script:RunStats.Fail + $script:RunStats.Error + $script:RunStats.Skip + $script:RunStats.Inconclusive), (Format-CommandLedger -Run), (Get-RunExitCode))
    exit (Get-RunExitCode)
}
exit 0


