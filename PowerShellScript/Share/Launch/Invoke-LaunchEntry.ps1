<#
.SYNOPSIS
    通用启动执行体（产品无关）—— 契约驱动 + S0–S7 阶段表 + LaunchTrace。

.DESCRIPTION
    唯一实现：判定（Test-BuildGate）→ 按需构建（Build-Effective）→ 前置断言（装配闭包/二进制契约）
    → 生命周期（ProcessStartInfo + WaitForExit，唯一所有者）→ 收尾（窗口保持/退出码映射）。
    产品差异全部来自契约：Share\Launch\Launchers\<product>.launch.psd1。本脚本禁出现任何产品路径拼接。

    形参只有三件：-Product（契约标识）/ -Entry（入口 id，缺省取契约 DefaultEntry）/ -RawArgs（原样命令行）。
    任何失败都必须留下 trace（Data\Tests\launch\<product>\<ts>.log），可由日志独立复算根因。

    退出码（契约 ExitCodes）：0=ok / 2=precondition / 3=closure / 4=build / 5=busy / 6=smoke / 7=stale-generation
   7 = 构建判定为 Refuse（本仓产物跨代 ∧ 工作树脏 ⇒ 不自动编译且拒绝启动）。
    0 只由 S6 的进程结构事实（ExitCode）产生；命令模式（gate-only/diagnose/build-only）用完成码常量，不产生常量 0。

    两个「代」事实分离（禁混用同一措辞）：
      · stale-generation（S3.5）：本仓产物与上游烘焙产物不同代 ⇒ 只决定「能否继续编译」；
      · load-group-drift（S5 装配闭包）：同名程序集跨组不同版 ⇒ TypeLoad 风险，默认阻断。
        阻断范围 = 本次启动宿主组 + 其 upstream 链（assembly-closure.json）；范围外组的漂移只可见化，
        禁以「未装载组的不一致」拒绝本次启动（门禁权力边界 = 实际装载面）。

    fail-open（契约 Build.FailOpen）：凡「目标是运行产品」的启动（含 --fast/--no-build），
    构建失败、产物陈旧、跨代拒编、二进制契约不通过一律降级为可见警告并继续启动（以现有产物运行）；
    例外（封闭枚举）：装配闭包未通过（load-group-drift/缺件）默认阻断（exit 3），只有显式授权
    WF_ALLOW_MIXED_GENERATION=1 才降级继续（仍把 acceptance 降为非绿）。
    只有 --build-only（无运行意图的纯构建命令）仍按构建结果返回非零。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Product,
    [string]$Entry = '',
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$RawArgs = @()
)

$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'LaunchContract.psm1') -Force -DisableNameChecking

# ---- 仓库根 / 契约装载（失败也要可见：先落最小 trace）----
$repoRoot = Get-LaunchRepoRoot -StartPath $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($repoRoot)) { Write-Host '[launch] 仓库根定位失败' -ForegroundColor Red; exit 2 }

$contractPath = Get-LaunchContractPath -RepoRoot $repoRoot -Product $Product
if (-not (Test-Path -LiteralPath $contractPath)) {
    Write-Host ("[launch] exit 2：启动契约缺失 {0}" -f $contractPath) -ForegroundColor Red
    Exit-Launch -Code 2
}
$contract = Import-LaunchContract -Path $contractPath

# 原生调用退出码归一单源（D-07）：空值语义只在 NativeExit 声明；启动面 Fallback=0 必须显式。
Import-Module (Join-Path $repoRoot 'Frame\PowerShellScript\Share\BuildGeneration\Exec\NativeExit.psm1') -Force -Global -DisableNameChecking
# 失败原因词表单源（Baselines\Build\LaunchFailureVocabulary.psd1）：生产方与消费方共用一份正则。
Import-Module (Join-Path $repoRoot 'Frame\PowerShellScript\Baselines\Build\LaunchFailureVocabulary.psm1') -Force -Global -DisableNameChecking
$failurePatterns = @(Get-LaunchFailurePatterns -RepoRoot $repoRoot)
$stalePatterns = @(Get-LaunchStalePatterns -RepoRoot $repoRoot)
# 陈旧确认交互（唯一实现 = LaunchPrompt.psm1；非交互恒 Continue，禁挂起）。
Import-Module (Join-Path $PSScriptRoot 'LaunchPrompt.psm1') -Force -DisableNameChecking
# 启动装载面推导（唯一实现 = LaunchLoadFace.psm1）：C2 判定域 = 本次实际装载面（与装配闭包 A5 同源）。
Import-Module (Join-Path $PSScriptRoot 'LaunchLoadFace.psm1') -Force -DisableNameChecking

# 构建派发唯一实现（首次与陈旧确认后的重试共用；禁止在调用点各写一份 try/catch 与输出收集）。
function Invoke-LaunchBuildOnce {
    param(
        [Parameter(Mandatory = $true)][string]$BuildEntry,
        [Parameter(Mandatory = $true)][hashtable]$BuildArgs
    )
    $output = [System.Collections.Generic.List[string]]::new()
    $faulted = $false
    $exception = ''
    try {
        # 6>&1：计划层的进度/失败行经 Write-Host（信息流）⇒ 必须并入才能提取原因；其余输出仍逐行流式。
        & $BuildEntry @BuildArgs 6>&1 | ForEach-Object {
            $line = if ($_ -is [System.Management.Automation.InformationRecord]) { [string]$_.MessageData } else { [string]$_ }
            $output.Add($line)
            $line
        } | Out-Host
        $rc = [int](Get-BuildNativeExitCode -Fallback 0)
    }
    catch {
        # 派发异常也属构建失败：契约码 4 + 全量落 trace（本件声明「任何失败都必须留下 trace」）。
        $rc = 4
        $faulted = $true
        $exception = ("构建异常：{0}（详见 trace）" -f $_.Exception.Message)
        Write-LaunchTrace 'ERROR' ("[S4] 构建：fail exception={0}：{1}" -f $_.Exception.GetType().FullName, $_.Exception.Message)
        foreach ($frame in @(([string]$_.ScriptStackTrace) -split "`r?`n")) {
            if (-not [string]::IsNullOrWhiteSpace($frame)) { Write-LaunchTrace 'ERROR' ('  at ' + $frame.Trim()) }
        }
    }
    return [pscustomobject]@{ Rc = $rc; Faulted = $faulted; Exception = $exception; Output = $output }
}

# 失败原因提取唯一实现（判据载体 = 构建输出的结构化行；[REASON] 只是进度信息，不作失败证据）。
function Get-LaunchBuildReasonLines {
    param(
        [AllowEmptyCollection()][string[]]$Lines = @(),
        [string]$Exception = '',
        [AllowEmptyCollection()][string[]]$Patterns = @()
    )
    $hits = @($Lines | Where-Object {
            $candidate = [string]$_
            $hit = $false
            foreach ($pattern in @($Patterns)) { if ($candidate -match $pattern) { $hit = $true; break } }
            $hit
        } | Select-Object -Unique)
    # 包装器异常是本次失败的真实原因，必须排在结构化行之前（它是唯一带调用栈的出口）。
    if (-not [string]::IsNullOrWhiteSpace($Exception)) { $hits = @($Exception) + @($hits) }
    if ($hits.Count -eq 0) { $hits = @($Lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Last 8) }
    return @($hits)
}

# 构建判据不可得时的安全复用判据：**源码与上次成功构建同代**（同 buildId、同 HEAD、工作区干净）。
# 只用结构事实（receipt/intent + git HEAD），不重跑判定（判定已超预算才走到这里）。
function Test-LaunchArtifactsMatchLastBuild {
    param([string]$RepoRoot, [string]$Configuration)

    $gateDir = Join-Path $RepoRoot 'BuildOutput\.build-gate'
    $receiptPath = Join-Path $gateDir 'receipt.json'
    $intentPath = Join-Path $gateDir 'intent.json'
    if (-not (Test-Path -LiteralPath $receiptPath) -or -not (Test-Path -LiteralPath $intentPath)) { return $false }

    try {
        $receipt = Get-Content -LiteralPath $receiptPath -Raw | ConvertFrom-Json
        $lastIntent = Get-Content -LiteralPath $intentPath -Raw | ConvertFrom-Json
    }
    catch { return $false }

    if ([string]$receipt.schema -ne 'build-receipt-v1') { return $false }
    if ([string]$lastIntent.configuration -ne $Configuration) { return $false }
    # 失败构建会先写 intent 再失败：receipt 与 intent 的 buildId 必须同时指向同一次成功构建。
    if ([string]::IsNullOrWhiteSpace([string]$receipt.buildId) -or
        [string]$receipt.buildId -ne [string]$lastIntent.buildId) { return $false }

    foreach ($repo in @('.', 'Frame', 'Projects')) {
        $recorded = $lastIntent.repos.$repo
        if ($null -eq $recorded -or [string]::IsNullOrWhiteSpace([string]$recorded.head)) { return $false }

        $repoPath = if ($repo -eq '.') { $RepoRoot } else { Join-Path $RepoRoot $repo }
        $currentHead = (& git -C $repoPath rev-parse HEAD 2>$null)
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace([string]$currentHead)) { return $false }
        if ([string]$currentHead.Trim() -ne [string]$recorded.head) { return $false }

        $dirty = (& git -C $repoPath status --porcelain --untracked-files=no 2>$null)
        if ($LASTEXITCODE -ne 0) { return $false }
        if (-not [string]::IsNullOrWhiteSpace((@($dirty) -join ''))) { return $false }
    }
    return $true
}

# 入口声明先行解析（S0 需要入口级 Environment delta；S1 再做契约合格性判定）。
# 解析失败**不得静默吞掉**：只记录原因，等 trace 就绪后走契约错误通道（exit 2 契约码）。
# 此前 catch{} 吞掉后未赋值，S0 已产生半套环境副作用、S1 再解析一次才抛异常，
# 外部看到的是 PowerShell 原生 exit 1（非契约码）。
$entryDef = $null
$entryError = ''
try { $entryDef = Get-LaunchContractEntry -Contract $contract -EntryId $Entry }
catch { $entryError = $_.Exception.Message }

# ---- LaunchTrace（全程 tee；头部可复算：契约哈希 + 归一 argv + 环境摘要）----
$script:TracePath = $null

function New-LaunchTrace {
    param($Contract, [string]$ContractPath, [string]$RepoRoot)

    $rel = [string]$Contract['Trace']['Dir']
    if ([string]::IsNullOrWhiteSpace($rel)) { $rel = 'Data\Tests\launch' }
    $productDir = Join-Path (Join-Path $RepoRoot $rel) ([string]$Contract['Product'])
    if (-not (Test-Path -LiteralPath $productDir)) { New-Item -ItemType Directory -Path $productDir -Force | Out-Null }

    $keepDays = [int]$Contract['Trace']['KeepDays']
    if ($keepDays -gt 0) {
        $cut = (Get-Date).AddDays(-$keepDays)
        $archive = Join-Path $productDir 'archive'
        foreach ($old in @(Get-ChildItem -LiteralPath $productDir -Filter '*.log' -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt $cut })) {
            if (-not (Test-Path -LiteralPath $archive)) { New-Item -ItemType Directory -Path $archive -Force | Out-Null }
            Move-Item -LiteralPath $old.FullName -Destination $archive -Force -ErrorAction SilentlyContinue
        }
    }

    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $path = Join-Path $productDir ($stamp + '.log')
    $n = 1
    while (Test-Path -LiteralPath $path) {
        $path = Join-Path $productDir ('{0}_{1}.log' -f $stamp, $n)
        $n++
    }
    return [pscustomobject]@{ Dir = $productDir; Path = $path }
}

function Write-LaunchTrace {
    param([string]$Level = 'INFO', [string]$Message = '')
    if ([string]::IsNullOrWhiteSpace($script:TracePath)) { return }
    $line = ('[{0}] [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff'), $Level, $Message)
    Add-Content -LiteralPath $script:TracePath -Value $line -Encoding UTF8
}

function Write-LaunchConsole {
    param([string]$Message = '', [string]$Color = 'Gray')
    Write-Host $Message -ForegroundColor $Color
}

# 判定行唯一格式化/发布点（D10）：trace、控制台、子进程日志（FILEDRIVEN_LAUNCH_DECISION）三处同字。
# 改判（如 Refuse ⇒ fail-open 跳过）后必须用同一函数重算（E3：先写 env 再改 decision 会留下两行矛盾事实）。
function Format-LaunchDecisionLine {
    param(
        [string]$Decision,
        [string]$Reason,
        [int]$TookMs,
        [Nullable[int]]$ChangedProjectCount = $null
    )
    # 受控裁决词（机器消费面；人读词不再是判据）：blocked 仅用于拒绝启动，其余一律 proceed。
    $verdict = if ($Decision -eq 'Refuse') { 'blocked' } else { 'proceed' }
    $line = "[S3] 判定：verdict={3} decision={0} reason={1} took_ms={2}" -f $Decision, $Reason, $TookMs, $verdict
    if ($null -ne $ChangedProjectCount) {
        $line += (' changedProjectCount={0}' -f [int]$ChangedProjectCount)
    }
    return $line
}

# 构建事实只在当前启动进程及其子进程可见；不写用户级/机器级环境变量。
# 仅 ok=passed、fail=failed；reused/skipped/未构建必须清空，避免继承到旧状态或冒充构建通过。
function Set-LaunchBuildResultEnvironment {
    param([AllowEmptyString()][string]$BuildResult = '')
    $value = switch ([string]$BuildResult) {
        'ok' { 'passed' }
        'fail' { 'failed' }
        default { $null }
    }
    [Environment]::SetEnvironmentVariable('FILEDRIVEN_BUILD_RESULT', $value, [EnvironmentVariableTarget]::Process)
}

function Publish-LaunchDecision {
    param([string]$Line, [string]$Decision = '', [string]$Reason = '')
    Write-LaunchTrace 'STEP' $Line
    Write-LaunchConsole ("  " + $Line) 'DarkGray'
    $env:FILEDRIVEN_LAUNCH_DECISION = $Line
    $script:LaunchVerdict.decisionLine = $Line
    if (-not [string]::IsNullOrWhiteSpace($Decision)) { $script:LaunchVerdict.decision = $Decision }
    if (-not [string]::IsNullOrWhiteSpace($Reason)) { $script:LaunchVerdict.reasonCode = $Reason }
}

function Set-LaunchDecisionOverride {
    <#
    .SYNOPSIS
        决策账改判（唯一实现）—— Stage B 的处置与 Stage A 判定不一致时，同步账本并留可追溯修订。
    .DESCRIPTION
        只改 decision（与可选 reasonCode），原始判定写入 decisionRevision；账本缺失/不可读 ⇒ 返回 $false（调用方可见化）。
        为什么需要：账写 Refuse/Skip 而实际派发 Build 属「同一事实两个结论」，事后无法归因。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Decision,
        [AllowEmptyString()][string]$ReasonCode = '',
        [Parameter(Mandatory = $true)][string]$Kind,
        [Parameter(Mandatory = $true)][string]$RevisionReason
    )

    $path = [string]$env:WF_BUILD_DECISION
    if ([string]::IsNullOrWhiteSpace($path) -or -not (Test-Path -LiteralPath $path -PathType Leaf)) { return $false }
    $doc = $null
    try { $doc = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json } catch { return $false }
    if ($null -eq $doc) { return $false }

    $beforeDecision = [string]$doc.decision
    $beforeReason = [string]$doc.reasonCode
    if ($beforeDecision -eq $Decision -and ([string]::IsNullOrWhiteSpace($ReasonCode) -or $beforeReason -eq $ReasonCode)) { return $true }

    $doc.decision = $Decision
    if (-not [string]::IsNullOrWhiteSpace($ReasonCode)) { $doc.reasonCode = $ReasonCode }
    $doc | Add-Member -NotePropertyName 'decisionRevision' -NotePropertyValue ([ordered]@{
            at = (Get-Date).ToString('o'); by = 'launch:S3.5'; kind = $Kind
            reason = $RevisionReason; gateDecision = $beforeDecision; gateReason = $beforeReason
        }) -Force
    try { $doc | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding UTF8 } catch { return $false }
    return $true
}

function Set-LaunchBuildDecisionState {
    <#
    .SYNOPSIS
        构建确认结果的唯一落地实现（账本改判 + 运行环境 + 判定行）—— S3.5/S3.6 禁各自拼。
    .DESCRIPTION
        Build：reason 统一为 'forced'（声明面 = BuildInputFacts.psd1:ForcedReasons，与 --fast 同源）
        ⇒ 计划层把构建面设为票据闭包并真正编译，避免「改判 Build 却被 no-compile-impact 跳过」。
        Skip：清 WF_BUILD_DECISION，禁账写 Build 而实际 Skip。
    #>
    param(
        [Parameter(Mandatory = $true)][ValidateSet('Build', 'Skip')][string]$Decision,
        [Parameter(Mandatory = $true)][string]$Reason,
        [Parameter(Mandatory = $true)][string]$Kind,
        [Parameter(Mandatory = $true)][string]$RevisionReason,
        [int]$TookMs = 0,
        $ChangedProjectCount = $null
    )

    if (-not (Set-LaunchDecisionOverride -Decision $Decision -ReasonCode $Reason -Kind $Kind -RevisionReason $RevisionReason)) {
        Write-LaunchTrace 'WARN' ('[S3] 决策账同步失败（{0}）：账本缺失或不可读' -f $Kind)
    }
    if ($Decision -eq 'Skip') { [Environment]::SetEnvironmentVariable('WF_BUILD_DECISION', $null) }
    $line = Format-LaunchDecisionLine -Decision $Decision -Reason $Reason -TookMs $TookMs -ChangedProjectCount $ChangedProjectCount
    Publish-LaunchDecision -Line $line -Decision $Decision -Reason $Reason
    return [pscustomobject]@{ Decision = $Decision; Reason = $Reason; Line = $line }
}

# ── 启动判定载体（I1：同一事实单出口）──────────────────────────────────────
# 为什么需要：S4/S5 原本各自拼措辞（「构建完成：exit=4」与「构建异常」同屏，「已记 unproven」与账本无关），
# 同一事实有多个出口 ⇒ 出现互相矛盾的结论。现在 S3/S4/S5 只写这张表，渲染只在 Write-LaunchVerdict 一处。
$script:LaunchVerdict = [ordered]@{
    decisionLine = ''
    decision     = ''
    reasonCode   = ''
    build        = $null   # { result; code; faulted; causes[] }
    closure      = $null   # { result; code }（漂移明细唯一来源 = closure-facts，不在此另存）
    acceptance   = 'unknown'
    failOpen     = $false
    intent       = 'Run'
    environment  = 'unknown'
}

function Get-LaunchAcceptanceState {
    <#
    .SYNOPSIS
        读回验收账真实值（不接受调用方自述）。返回值 = green|unproven|red|absent|unreadable。
    #>
    param([Parameter(Mandatory = $true)][string]$RepoRoot)
    $acceptancePath = Join-Path $RepoRoot 'BuildOutput\.build-gate\acceptance.json'
    if (-not (Test-Path -LiteralPath $acceptancePath)) { return 'absent' }
    $doc = $null
    try { $doc = Get-Content -LiteralPath $acceptancePath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { return 'unreadable' }
    if ($null -eq $doc) { return 'unreadable' }
    $state = [string]$doc.state
    if ([string]::IsNullOrWhiteSpace($state)) { return 'unknown' }
    return $state
}

function Write-LaunchVerdict {
    <#
    .SYNOPSIS
        判定结果唯一渲染点：一行结构化事实（trace）+ 三行控制台（判定 / 原因 / 验收）。
    .DESCRIPTION
        纪律：本函数只读 $script:LaunchVerdict 与验收账，不做新的判定、不写账。
    #>
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $v = $script:LaunchVerdict
    if ($v.acceptance -eq 'unknown') { $v.acceptance = Get-LaunchAcceptanceState -RepoRoot $RepoRoot }

    $buildText = if ($null -eq $v.build) { 'skipped' } else {
        'result={0} code={1} faulted={2} causes={3}' -f $v.build.result, $v.build.code, [string]$v.build.faulted, @($v.build.causes).Count
    }
    $closureText = if ($null -eq $v.closure) { 'skipped' } else {
        'result={0} code={1}' -f $v.closure.result, $v.closure.code
    }
    $healthy = ($v.acceptance -eq 'green') -and ($null -ne $v.build) -and ([string]$v.build.result -eq 'ok') -and (-not [bool]$v.build.faulted)
    # 环境裁决（单一计算）：healthy ∧ closure 不红 ⇒ green；否则 degraded（红的具体原因由 S5c 信封给出）。
    # closure 红 = fail/unavailable（与 S5c 信封同口径）；skipped 是「没判」而非红，不得独自把环境压成 degraded。
    $closureOk = ($null -eq $v.closure) -or (@('ok', 'skipped') -contains [string]$v.closure.result)
    $v.environment = if ($healthy -and $closureOk) { 'green' } else { 'degraded' }
    $line = '[V] 启动判定：intent={0} environment={1} decision={2} build={3} closure={4} acceptance={5}' -f $v.intent, $v.environment, $v.decision, $buildText, $closureText, $v.acceptance
    Write-LaunchTrace 'EVIDENCE' $line
    Write-LaunchConsole ('  ' + $line) $(if ($healthy) { 'Green' } else { 'Yellow' })
    if ([bool]$v.failOpen) {
        Write-LaunchConsole '  [fail-open] 构建失败后按运行意图继续（以现有产物启动；修复后重跑可获得新产物）。' 'Yellow'
    }

    if ($null -ne $v.build -and @($v.build.causes).Count -gt 0) {
        Write-LaunchConsole '  失败原因（唯一来源：构建结果结构体）：' 'Yellow'
        foreach ($c in @($v.build.causes | Select-Object -First 12)) { Write-LaunchConsole ('   - ' + ([string]$c).Trim()) 'Yellow' }
        if (@($v.build.causes).Count -gt 12) {
            Write-LaunchConsole ('   …（其余 {0} 条见 trace）' -f (@($v.build.causes).Count - 12)) 'DarkYellow'
        }
    }
    if (-not $healthy) {
        Write-LaunchConsole ('  验收：acceptance={0} ⇒ 本次不得宣称已生效/已就绪。' -f $v.acceptance) 'Yellow'
    }
}

# 验收降级修订（E4）：A5（S5）晚于计划验收（S4）执行；fail-open 继续启动时若不改账，
# acceptance 会与「A5 跨组漂移 = 混合代」并存 ⇒ 假绿。修订面只降不升（green → unproven），
# 且只改启动门读取的 gate 目录账本；不创建、不升级、不把红改绿。

# 失败/命令模式统一出口：先按契约 Window.HoldOnFailure 保持窗口，再退出。
# 判据载体 = 退出码（结构事实）；禁把「失败停窗」留给 bat（bat 已零逻辑）。
$script:NoPause = (@($RawArgs) -contains '--no-pause')
function Exit-Launch {
    param([int]$Code)
    Write-LaunchTrace 'STEP' ("[S7] 收尾：code={0} hold={1}" -f $Code, ($Code -ne 0 -and -not $script:NoPause))
    if ($Code -ne 0 -and -not $script:NoPause) {
        Write-LaunchConsole '' 'Gray'
        Write-LaunchConsole ("[launch] 失败（exit {0}）。按任意键关闭窗口…" -f $Code) 'Red'
        try { [void][Console]::ReadKey($true) } catch { }
    }
    exit $Code
}

$trace = New-LaunchTrace -Contract $contract -ContractPath $contractPath -RepoRoot $repoRoot
$script:TracePath = $trace.Path
$contractHash = Get-LaunchContractHash -Path $contractPath

Write-LaunchConsole ''
Write-LaunchConsole '============================================================' 'Cyan'
Write-LaunchConsole ("  启动（通用执行体）产品={0}" -f $Product) 'Cyan'
Write-LaunchConsole '============================================================' 'Cyan'
Write-LaunchConsole ("  trace: {0}" -f $trace.Path) 'DarkGray'

# 入口声明不合格 ⇒ 契约错误通道（红色 + trace + 契约退出码 2）；在任何环境写入之前终止。
if (-not [string]::IsNullOrWhiteSpace($entryError)) {
    Write-LaunchTrace 'ERROR' ("[S1] 入口解析：fail {0}" -f $entryError)
    Write-LaunchConsole ("  [契约] K7 Entry：{0}" -f $entryError) 'Red'
    Write-LaunchConsole '[launch] exit 2：入口声明不合格（见上）' 'Red'
    Exit-Launch -Code 2
}

# ---- S0 归一环境（契约 Environment，空值才写；控制台编码统一，替代 bat 的 chcp）----
Write-LaunchTrace 'STEP' '[S0] 归一环境：开始'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { Write-LaunchTrace 'WARN' ('[S0] 控制台编码设置失败：' + $_.Exception.Message) }
try { $OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$appliedEnv = [System.Collections.Generic.List[string]]::new()
foreach ($name in @($contract['Environment'].Keys)) {
    $value = [string]$contract['Environment'][$name]
    # 空值不构成注入（K8 判据已判不合格）：只计真实写入，applied 不得虚报。
    if ([string]::IsNullOrWhiteSpace($value)) { continue }
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) {
        Set-Item -Path ('Env:{0}' -f $name) -Value $value
        $appliedEnv.Add(('{0}={1}' -f $name, $value))
    }
}
if ($null -ne $entryDef) {
    foreach ($name in @($entryDef.Env.Keys)) {
        $value = [string]$entryDef.Env[$name]
        Set-Item -Path ('Env:{0}' -f $name) -Value $value
        $appliedEnv.Add(('{0}={1}(entry:{2})' -f $name, $value, $entryDef.Id))
    }
}
Write-LaunchTrace 'STEP' ("[S0] 归一环境：ok applied={0}" -f $appliedEnv.Count)

# ---- S1 契约校验（Schema / 字段完备 / 入口双向映射）----
$violations = Test-LaunchContract -Contract $contract -ContractPath $contractPath -RepoRoot $repoRoot
if (@($violations).Count -gt 0) {
    Write-LaunchTrace 'ERROR' ("[S1] 契约校验：fail count={0}" -f @($violations).Count)
    foreach ($x in @($violations)) { Write-LaunchConsole ("  [契约] {0}" -f $x) 'Red'; Write-LaunchTrace 'ERROR' ('  ' + $x) }
    Write-LaunchConsole '[launch] exit 2：启动契约不合格（见上）' 'Red'
    Exit-Launch -Code 2
}
if ([string]::IsNullOrWhiteSpace($Entry)) { $Entry = $entryDef.Id }
Write-LaunchConsole ("  入口: {0}（{1}）" -f $entryDef.Id, $entryDef.Script) 'Gray'
Write-LaunchTrace 'STEP' ("[S1] 契约校验：ok entry={0} script={1} sha256={2}" -f $entryDef.Id, $entryDef.Script, $contractHash)

Write-LaunchTrace 'HEADER' ("trace_version=1")
Write-LaunchTrace 'HEADER' ("contract={0}" -f $contractPath)
Write-LaunchTrace 'HEADER' ("contract_sha256={0}" -f $contractHash)
Write-LaunchTrace 'HEADER' ("product={0} entry={1}" -f $contract['Product'], $entryDef.Id)
Write-LaunchTrace 'HEADER' ("user={0} machine={1}" -f [Environment]::UserName, [Environment]::MachineName)
Write-LaunchTrace 'HEADER' ("env_applied={0}" -f ($appliedEnv -join '; '))

# ---- S2 参数解析（白名单 → 框架开关；Passthrough 前缀 → 转交；其余 ⇒ 退出 2，禁静默透传）----
$options = @{
    NoBuild           = $false
    ForceBuild        = $false
    BuildOnly         = $false
    GateOnly          = $false
    Diagnose          = $false
    KillHost          = $false
    KillAnyPath       = $false
    Smoke             = $false
    NoPause           = $false
    Interactive       = [bool]$entryDef.Interactive
    Collect           = $false
    Case              = ''
    ContractPreflight = [string]$contract['ContractPreflight']['Default']
    # 意图分道（D2）：缺省取契约 Intent.Default；无该块的产品 = ''（后续归一为 Run）。
    Intent            = [string]$contract['Intent']['Default']
    Log               = ''
    Configuration     = [string]$contract['Build']['Configuration']
}

$allArgs = @(@($entryDef.Args) + @($RawArgs) | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | ForEach-Object { [string]$_ })
$forward = [System.Collections.Generic.List[string]]::new()
$unknown = [System.Collections.Generic.List[string]]::new()
$paramDefs = $contract['Parameters']
$passthrough = @($contract['Passthrough'])

$i = 0
while ($i -lt $allArgs.Count) {
    $token = $allArgs[$i]
    $name = $token
    $inlineValue = ''
    $hasInline = $false
    if ($token -like '--*=*') {
        $eq = $token.IndexOf('=')
        $name = $token.Substring(0, $eq)
        $inlineValue = $token.Substring($eq + 1)
        $hasInline = $true
    }

    if ($paramDefs.ContainsKey($name)) {
        $kind = [string]$paramDefs[$name]
        if ($kind -eq 'flag') {
            if ($hasInline) { Write-LaunchTrace 'WARN' ("[S2] 开关不接受值（已忽略）：{0}" -f $token) }
            switch ($name) {
                '--no-build'     { $options.NoBuild = $true }
                '--fast'         { $options.ForceBuild = $true }
                # 全量入口已删除：--full 不再改变作用域（显式失败，禁静默忽略）。
                '--full'         { throw '[launch] 全量入口已删除（--full）：启动构建恒按改动归属收敛。' }
                '--build-only'   { $options.BuildOnly = $true }
                '--gate-only'    { $options.GateOnly = $true }
                '--diagnose'     { $options.Diagnose = $true }
                '--kill-host'    { $options.KillHost = $true }
                '--any-instance' { $options.KillHost = $true; $options.KillAnyPath = $true }
                '--smoke'        { $options.Smoke = $true }
                '--no-pause'     { $options.NoPause = $true }
                '--interactive'  { $options.Interactive = $true }
                '--collect-all'  { $options.Collect = $true }
            }
        }
        else {
            $value = $inlineValue
            if (-not $hasInline) {
                if ($i + 1 -lt $allArgs.Count -and -not ([string]$allArgs[$i + 1]).StartsWith('--')) {
                    $value = [string]$allArgs[$i + 1]
                    $i++
                }
                else {
                    $unknown.Add(('{0}(缺值)' -f $name))
                }
            }
            if (-not [string]::IsNullOrWhiteSpace($value)) {
                switch ($name) {
                    '--contract-preflight' {
                        if (@($contract['ContractPreflight']['Allowed']) -contains $value) { $options.ContractPreflight = $value }
                        else { $unknown.Add(('{0}={1}(取值非法)' -f $name, $value)) }
                    }
                    '--log' {
                        $options.Log = $value
                        $forward.Add('--log')
                        $forward.Add($value)
                    }
                    '--configuration' { $options.Configuration = $value }
                    '--launch-case' {
                        # 交互入口的用例直通货：运行器 $ScriptName 是位置参数，故只转交值本身。
                        if ($options.Interactive) {
                            $options.Case = $value
                            $forward.Add($value)
                        }
                        else { $unknown.Add(('--launch-case={0}(仅交互入口支持)' -f $value)) }
                    }
                    '--intent' {
                        if (@($contract['Intent']['Allowed']) -contains $value) { $options.Intent = $value }
                        else { $unknown.Add(('{0}={1}(取值非法)' -f $name, $value)) }
                    }
                }
            }
        }
    }
    elseif ($passthrough -contains $name) {
        $forward.Add($token)
        if (-not $hasInline -and $i + 1 -lt $allArgs.Count -and -not ([string]$allArgs[$i + 1]).StartsWith('--')) {
            $forward.Add([string]$allArgs[$i + 1])
            $i++
        }
    }
    else {
        $unknown.Add($token)
    }
    $i++
}

Write-LaunchTrace 'HEADER' ("argv={0}" -f ($allArgs -join ' '))
Write-LaunchTrace 'HEADER' ("forward={0}" -f ($forward -join ' '))

if ($unknown.Count -gt 0) {
    Write-LaunchTrace 'ERROR' ("[S2] 参数解析：fail unknown={0}" -f ($unknown -join ' '))
    Write-LaunchConsole ("  [参数] 不可识别：{0}" -f ($unknown -join ', ')) 'Red'
    Write-LaunchConsole ("  [参数] 框架开关白名单：{0}" -f ((@($paramDefs.Keys) | Sort-Object) -join ' ')) 'Yellow'
    Write-LaunchConsole ("  [参数] 透传前缀：{0}" -f ($passthrough -join ' ')) 'Yellow'
    Write-LaunchConsole '[launch] exit 2：参数不合法（禁静默透传）' 'Red'
    Exit-Launch -Code 2
}
Write-LaunchTrace 'STEP' ("[S2] 参数解析：ok switches=noBuild:{0},force:{1},gate-only:{2},diagnose:{3},build-only:{4},smoke:{5},interactive:{6},collect:{7},case:{8}" -f `
            [bool]$options.NoBuild, [bool]$options.ForceBuild, [bool]$options.GateOnly, [bool]$options.Diagnose, `
            [bool]$options.BuildOnly, [bool]$options.Smoke, [bool]$options.Interactive, [bool]$options.Collect, [string]$options.Case)
$script:NoPause = [bool]$options.NoPause

# 验收收集模式：断言失败不熔断，一次运行入账全部失败（Accept 意图恒开；Run 意图由 --collect 显式开启）。
if ($options.Collect -or [string]$options.Intent -eq 'Accept') {
    $env:FILEDRIVEN_HALT_ON_FAILURE = 'off'
    Write-LaunchTrace 'STEP' '[S2] 收集模式：FILEDRIVEN_HALT_ON_FAILURE=off（断言失败只入账，跑完整脚本）'
}

# ---- 意图分道（D2）：Accept 的强制项来自契约声明面（不接受调用方自述）----
# Invariant INV-B：intent=Accept ⇒ FailOpen=false ∧ ContractPreflight=load（+ closure/provenance 见 S5c）。
$intentMode = [string]$options.Intent
if ([string]::IsNullOrWhiteSpace($intentMode)) { $intentMode = 'Run' }
if (@($contract['Intent']['Allowed']) -notcontains $intentMode) {
    Write-LaunchTrace 'ERROR' (("[S2] 意图：fail 未在契约声明 '{0}'" -f $intentMode))
    Write-LaunchConsole (("[launch] exit 2：意图未在契约声明（{0}）" -f $intentMode)) 'Red'
    Exit-Launch -Code 2
}
$script:LaunchVerdict.intent = $intentMode
$acceptIntent = ($intentMode -eq 'Accept')
if ($acceptIntent) {
    $contract['Build']['FailOpen'] = $false
    $acceptPolicy = $contract['Intent']['Accept']
    if ($null -ne $acceptPolicy -and $acceptPolicy.Contains('ContractPreflight')) {
        $options.ContractPreflight = [string]$acceptPolicy['ContractPreflight']
    }
    else { $options.ContractPreflight = 'load' }
    Write-LaunchTrace 'STEP' (("[S2] 意图：Accept ⇒ FailOpen=false ∧ ContractPreflight={0}（契约声明面）" -f $options.ContractPreflight))
}
else {
    Write-LaunchTrace 'STEP' (("[S2] 意图：{0}（未强制验收策略）" -f $intentMode))
}

# fail-open（契约 Build.FailOpen）：运行意图的启动不因构建/陈旧失败而阻断；--build-only 例外（纯构建命令须返回构建结果）。
$failOpen = ([bool]$contract['Build']['FailOpen']) -and (-not $options.BuildOnly)
$skipReason = ''

# ---- C2 判定域（启动装载面）----
# 判定层与运行期必须同域：运行期只装载「启动组 + upstream 链」，故 C2 只判这些组的产物根下的消费方。
# 推导不可得 ⇒ 不缩域（回退全仓 + 可见化），禁把「推不出来」实现成「没有问题」。
$consumerScope = @()
try {
    $loadFace = Get-LaunchLoadFaceScope -RepoRoot $repoRoot -GroupId ([string]$contract['Host']['Group']) -Configuration $options.Configuration
    if ([bool]$loadFace.Ok) {
        $consumerScope = @($loadFace.ConsumerScopes)
        Write-LaunchTrace 'STEP' ("[S3] 判定域=启动装载面 groups={0} scopes={1}" -f (@($loadFace.Groups) -join ','), (@($consumerScope) -join ','))
    }
    else {
        Write-LaunchTrace 'WARN' ("[S3] 判定域推导不可得（{0}）⇒ 回退全仓（不缩小判定面）" -f [string]$loadFace.Reason)
    }
}
catch {
    Write-LaunchTrace 'WARN' ("[S3] 判定域推导异常（{0}）⇒ 回退全仓" -f $_.Exception.Message)
}

# 命令模式完成码（gate-only / diagnose / build-only）：0 = 命令完成，不是「进程存活」判定（后者仅 S6 产生）
$commandOkCode = 0

# ---- S3 构建判定（唯一判定件 Test-BuildGate，只消费其 JSON）----
# 每次启动先清除可能继承的旧值；只有 S4 实际得到 ok/fail 才重新发布。
Set-LaunchBuildResultEnvironment -BuildResult 'skipped'
$gateScript = Join-Path $repoRoot 'Frame\PowerShellScript\Share\Build\Test-BuildGate.ps1'
if (-not (Test-Path -LiteralPath $gateScript)) {
    Write-LaunchTrace 'ERROR' ("[S3] 判定：fail 缺失判定件 {0}" -f $gateScript)
    Write-LaunchConsole ("[launch] exit 2：构建判定件缺失 {0}" -f $gateScript) 'Red'
    Exit-Launch -Code 2
}

$sw = [System.Diagnostics.Stopwatch]::StartNew()
$decision = 'Build'
$reason = 'gate-unreadable'
$gateJson = $null
$changedProjectCount = $null
# --no-build：判定本身没有意义（不构建），直接短路 —— 省一次全仓扫描，且不再输出「判定 Build 后又 Skip」的自相矛盾。
if ($options.NoBuild) {
    $decision = 'Skip'
    $reason = 'no-build'
    # 不判定 ⇒ 不得把上一轮的决策账传给构建层（否则复用/归属会读到过期事实）。
    [Environment]::SetEnvironmentVariable('WF_BUILD_DECISION', $null)
}
else {
    $jsonText = & $gateScript -RepoRoot $repoRoot -Configuration $options.Configuration -Decide -ConsumerScope $consumerScope
    try {
        $gateJson = ($jsonText | Out-String) | ConvertFrom-Json
        if ($null -ne $gateJson) {
            $decision = [string]$gateJson.decision
            $reason = [string]$gateJson.reasonCode
            $countProperty = $gateJson.PSObject.Properties['changedProjectCount']
            if ($null -ne $countProperty -and $null -ne $countProperty.Value) {
                $changedProjectCount = [int]$countProperty.Value
            }
        }
    }
    catch {
        Write-LaunchTrace 'WARN' ("[S3] 判定输出不可解析（按需要构建）：{0}" -f $_.Exception.Message)
    }
    if ($options.ForceBuild) { $decision = 'Build'; $reason = 'forced' }
    # 决策账贯通（B1）：判定已落盘 BuildOutput\.build-gate\decision.json；计划层只读它（禁重跑 gate）。
    $decisionFile = Join-Path $repoRoot 'BuildOutput\.build-gate\decision.json'
    if (Test-Path -LiteralPath $decisionFile -PathType Leaf) { $env:WF_BUILD_DECISION = $decisionFile }
    else { [Environment]::SetEnvironmentVariable('WF_BUILD_DECISION', $null) }
    # 显式 --fast 覆盖判定时必须同步决策账：否则账写 Skip、实际派发 Build（同一事实两个结论）。
    if ($options.ForceBuild) {
        if (-not (Set-LaunchDecisionOverride -Decision 'Build' -ReasonCode 'forced' -Kind 'force-build' -RevisionReason '--fast 显式覆盖判定')) {
            Write-LaunchTrace 'WARN' '[S3] 决策账同步失败（--fast）：账本缺失或不可读'
        }
    }
}
$sw.Stop()

# 判定层只回答「是否构建」；作用域恒按改动归属收敛（全量入口与 scope_mode 均已删除）。

# 判定行的**单一格式化点**：trace 文件、控制台、子进程日志（经 FILEDRIVEN_LAUNCH_DECISION）三处同字。
$decisionLine = Format-LaunchDecisionLine -Decision $decision -Reason $reason -TookMs ([int]$sw.Elapsed.TotalMilliseconds) -ChangedProjectCount $changedProjectCount
# 交互入口不 tee 子进程输出（控制台句柄独占），trace 文件因此不与应用日志合并；
# 决策行必须同时进控制台，否则「本次为什么构建/跳过」在交互日志里不可见。
# 跨进程可见：应用侧日志窗口只收本进程日志，读该环境变量落一条同形行（见宿主日志初始化件）。
Publish-LaunchDecision -Line $decisionLine -Decision $decision -Reason $reason
if ($null -ne $gateJson) {
    Write-LaunchTrace 'EVIDENCE' ('[S3] gate=' + ($gateJson | ConvertTo-Json -Depth 6 -Compress))
    foreach ($p in @($gateJson.repos.PSObject.Properties)) {
        Write-LaunchConsole ("  判定 {0,-10} head={1} worktree={2} changed={3}" -f $p.Name, [string]$p.Value.head, [string]$p.Value.worktreeId, @($p.Value.changed).Count) 'DarkGray'
    }
    foreach ($m in @($gateJson.artifactsMissing)) {
        if ([string]::IsNullOrWhiteSpace([string]$m)) { continue }
        Write-LaunchConsole ("  缺产物: {0}" -f [string]$m) 'DarkRed'
    }
}

$decisionColor = if ($decision -eq 'Skip') { 'Green' } else { 'Yellow' }
Write-LaunchConsole ("  构建判定：{0}（{1}）" -f $decision, $reason) $decisionColor
if ($reason -like 'worktree-dirty:*') {
    Write-LaunchConsole '  工作区有构建相关改动 ⇒ 交互启动由人确认是否编译（S3.6）；不可交互时按判决表执行（build -Stage run）。' 'DarkGray'
}

# 命令模式：只出证据，不构建、不启动
if ($options.GateOnly -or $options.Diagnose) {
    if ($options.Diagnose) {
        $probe = Join-Path $repoRoot 'Frame\PowerShellScript\Share\Build\Stop-LauncherLocks.ps1'
        if (Test-Path -LiteralPath $probe) {
            $probeArgs = @{ RepoRoot = $repoRoot; ProcessName = [System.IO.Path]::GetFileNameWithoutExtension([string]$contract['Host']['Entry']); DryRun = $true }
            if ($options.KillAnyPath) { $probeArgs['AnyPath'] = $true }
            & $probe @probeArgs
            Write-LaunchTrace 'STEP' ("[S3] 占用/锁探测：ok dryrun exit={0}" -f $LASTEXITCODE)
        }
        else {
            Write-LaunchTrace 'WARN' ("[S3] 占用/锁探测件缺失 {0}" -f $probe)
        }
    }
    Write-LaunchTrace 'STEP' '[S7] 命令模式：完成（未构建、未启动）'
    Write-LaunchConsole '[launch] 命令模式完成（未构建、未启动）' 'DarkGray'
    exit $commandOkCode
}

# ---- S3.5 跨代处置（策略声明 = 契约 Build.StaleGeneration；本段只呈现选择，不自选）----
# 触发面 = 判定层已给出的跨代事实（不重跑判定）：
#   stale-generation（跨代 ∧ 工作树有改动，Refuse）· upstream-generation-newer（跨代 ∧ 干净，Build）
# 同名程序集跨组冲突属 S5 load-group-drift，禁与本段措辞混用。
$staleGenerationCross = ($reason -like 'stale-generation:*') -or ($reason -like 'upstream-generation-newer:*')
if ($staleGenerationCross) {
    $stalePolicy = $contract['Build']['StaleGeneration']
    $policyText = if ($null -ne $stalePolicy -and $stalePolicy.Contains('Policy')) { [string]$stalePolicy['Policy'] } else { 'skip' }
    $nonInteractiveText = if ($null -ne $stalePolicy -and $stalePolicy.Contains('NonInteractive')) { [string]$stalePolicy['NonInteractive'] } else { 'skip' }

    $choice = ''
    $choiceSource = 'policy'
    if ($options.BuildOnly -or $acceptIntent) {
        # 显式构建意图 / 验收：不询问。
        # 例外：Accept 下 stale-generation 是可修复态（计划层按反向引用补齐消费者后同批重建）；
        # 其它 Refuse（判据不可得/策略拒绝）仍 fail-closed，不得借验收意图绕过。
        $repairableCross = ($reason -like 'stale-generation:*')
        $choice = if ($decision -eq 'Refuse' -and -not ($acceptIntent -and $repairableCross)) { 'Refuse' } else { 'Build' }
        $choiceSource = 'intent'
    }
    elseif (-not (Test-LaunchPromptAvailable)) {
        $choice = if ($nonInteractiveText -eq 'refuse') { 'Refuse' } else { 'Skip' }
        $choiceSource = 'non-interactive'
    }
    elseif ($policyText -eq 'refuse') { $choice = 'Refuse'; $choiceSource = 'policy' }
    elseif ($policyText -eq 'skip') { $choice = 'Skip'; $choiceSource = 'policy' }
    else {
        $groupCount = @($gateJson.staleConsumers | Where-Object { $null -ne $_ } | ForEach-Object { [string]$_.name } | Select-Object -Unique).Count
        Write-LaunchConsole ("  检测到跨代：{0} 个消费工程与上游当前产物不同代（按启动装载面判定）。" -f $groupCount) 'Yellow'
        foreach ($s in @($gateJson.staleConsumers | Select-Object -First 8)) {
            if ($null -eq $s) { continue }
            Write-LaunchConsole ("  跨代仓: {0}（{1}）" -f [string]$s.name, [string]$s.reason) 'Yellow'
        }
        if ($groupCount -gt 8) { Write-LaunchConsole ("  …其余 {0} 项见 decision.json" -f ($groupCount - 8)) 'DarkGray' }
        Write-LaunchConsole '  选择 [y] = 按 launch 票据闭包重建（编译）；选择 [N] = 不编译，以现有产物启动。' 'DarkGray'
        $choice = Read-LaunchStaleGenerationDecision -PromptText '  是否按票据闭包重建（编译）？[y/N]'
        $choiceSource = 'user'
    }

    Write-LaunchTrace 'STEP' ("[S3.5] 跨代处置：decision={0} source={1} policy={2} reason={3}" -f $choice, $choiceSource, $policyText, $reason)
    switch ($choice) {
        'Refuse' {
            Write-LaunchTrace 'ERROR' ("[S3.5] 跨代拒绝启动：{0}" -f $reason)
            if ($reason -like 'stale-generation:*') {
                Write-LaunchConsole '[launch] exit 7：本仓产物与当前上游烘焙产物不同代（stale-generation），且工作树有构建相关改动。' 'Red'
            }
            else {
                Write-LaunchConsole '[launch] exit 7：本仓产物与当前上游烘焙产物不同代（stale-generation）。' 'Red'
            }
            foreach ($s in @($gateJson.staleConsumers)) {
                if ($null -eq $s) { continue }
                Write-LaunchConsole ("  跨代仓: {0}（{1}）" -f [string]$s.name, [string]$s.reason) 'Yellow'
            }
            Write-LaunchConsole '  处置：重跑构建编排（build -Stage run）；引擎按判决表 Remediation 自愈（bootstrap / re-measure），禁人工 flag。' 'Yellow'
            Exit-Launch -Code 7
        }
        'Build' {
            # 跨代处置 = 用户/意图确认重建：账实单一写点（原判 Refuse 时留 decisionRevision）。
            if ($decision -ne 'Build' -or $reason -like 'stale-generation:*') {
                $state = Set-LaunchBuildDecisionState -Decision 'Build' -Reason $reason -Kind 'stale-confirm' `
                    -RevisionReason '跨代：用户确认重建' -TookMs ([int]$sw.Elapsed.TotalMilliseconds) -ChangedProjectCount $changedProjectCount
                $decision = [string]$state.Decision
                $reason = [string]$state.Reason
            }
            Write-LaunchConsole '  跨代处置：按选择重建（构建面 = launch 票据闭包，由计划层按跨代/改动收敛）。' 'Cyan'
        }
        default {
            if ($decision -ne 'Skip') {
                $state = Set-LaunchBuildDecisionState -Decision 'Skip' -Reason 'stale-generation' -Kind 'stale-skip' `
                    -RevisionReason '跨代：不重编（以现有产物启动）' -TookMs ([int]$sw.Elapsed.TotalMilliseconds) -ChangedProjectCount $changedProjectCount
                $decision = [string]$state.Decision
                $reason = [string]$state.Reason
            }
            Write-LaunchConsole '  [WARN] 本仓产物与上游烘焙产物不同代 ⇒ 本次不编译，以现有产物启动；装配级同名冲突由 S5 load-group-drift 判。' 'Yellow'
            Write-LaunchConsole '  提示：若运行期出现 TypeLoadException，重跑编排（build -Stage run）后启动。' 'DarkGray'
            Write-LaunchConsole '  手动编译：Invoke-Frame -Action invoke-buildeffective -Force -Project <csproj>（显式主动编译；改动已提交/工作区干净时守卫看不到）。' 'DarkGray'
        }
    }
}
elseif ($decision -eq 'Refuse') {
    # 非跨代的判据不可得（judge-unavailable / acceptance-red / degenerate）：沿用 fail-open 语义，不询问。
    if ($failOpen) {
        Write-LaunchTrace 'WARN' ("[S3.5] 判据缺口：不编译（fail-open 以现有产物启动）：{0}" -f $reason)
        Write-LaunchConsole '  [WARN] 构建判据不可得（无法判定源码↔产物是否同代）⇒ 不构建，直接以现有产物启动。' 'Yellow'
        $decision = 'Skip'
        $skipReason = 'stale-generation'
        $decisionLine = Format-LaunchDecisionLine -Decision $decision -Reason $skipReason -TookMs ([int]$sw.Elapsed.TotalMilliseconds) -ChangedProjectCount $changedProjectCount
        Publish-LaunchDecision -Line $decisionLine
    }
    else {
        Write-LaunchTrace 'ERROR' ("[S3.5] 判据缺口拒绝启动：{0}" -f $reason)
        Write-LaunchConsole '[launch] exit 7：构建判据不可得（无法判定源码↔产物是否同代）⇒ 拒绝启动，也不回退全量构建。' 'Red'
        Exit-Launch -Code 7
    }
}

# ---- S3.6 git 变更处置：git 变更（commit-changed / worktree-dirty）由人确认如何编译 ----
# 决策原语唯一实现 = LaunchPrompt.Resolve-LaunchBuildConfirm；落地唯一实现 = Set-LaunchBuildDecisionState。
# y=按改动编译（增量，构建面由改动归属收敛）/ f=全量强制（reason=forced，与 --fast 同源）/ N=不编译。
$gitChangeReason = ($reason -like 'commit-changed:*') -or ($reason -like 'worktree-dirty:*')
if ($gitChangeReason -and ($decision -eq 'Build' -or $decision -eq 'Skip')) {
    $gateDecision = $decision
    $confirm = Resolve-LaunchBuildConfirm -GateDecision $decision -Policy 'prompt' -NonInteractiveDefault $decision `
        -ExplicitIntent:([bool]($options.BuildOnly -or $acceptIntent)) -AllowForce
    $buildMode = [string]$confirm.Mode
    Write-LaunchTrace 'STEP' ("[S3.6] git 变更处置：gate={0} mode={1} source={2} reason={3}" -f `
            $gateDecision, $buildMode, [string]$confirm.Source, $reason)
    if ($buildMode -eq 'Forced') {
        $state = Set-LaunchBuildDecisionState -Decision 'Build' -Reason 'forced' -Kind 'user-confirm-build' `
            -RevisionReason 'git 变更：用户确认全量强制编译' -TookMs ([int]$sw.Elapsed.TotalMilliseconds) -ChangedProjectCount $changedProjectCount
        $decision = [string]$state.Decision
        $reason = [string]$state.Reason
        Write-LaunchConsole '  已确认：全量强制编译（reason=forced，票据闭包，与 --fast 同源）。' 'Cyan'
    }
    elseif ($buildMode -eq 'Incremental') {
        if ($gateDecision -ne 'Build') {
            # 判定层因工作树脏给 Skip；确认后改判 Build，保留原原因 ⇒ 构建面按改动归属收敛（不强制全量）。
            $state = Set-LaunchBuildDecisionState -Decision 'Build' -Reason $reason -Kind 'user-confirm-build' `
                -RevisionReason 'git 变更：用户确认按改动编译' -TookMs ([int]$sw.Elapsed.TotalMilliseconds) -ChangedProjectCount $changedProjectCount
            $decision = [string]$state.Decision
            $reason = [string]$state.Reason
        }
        Write-LaunchConsole '  已确认：按改动编译（构建面由改动归属收敛；无编译影响时为 0 工程）。' 'Cyan'
    }
    else {
        if ($gateDecision -ne 'Skip') {
            $state = Set-LaunchBuildDecisionState -Decision 'Skip' -Reason 'user-declined-build' -Kind 'user-skip-build' `
                -RevisionReason 'git 变更：用户选择不编译' -TookMs ([int]$sw.Elapsed.TotalMilliseconds) -ChangedProjectCount $changedProjectCount
            $decision = [string]$state.Decision
            $reason = [string]$state.Reason
        }
        Write-LaunchConsole '  [WARN] 不编译：以现有产物启动（运行产物可能与源码不同代）。' 'Yellow'
        Write-LaunchConsole '  手动编译：Invoke-Frame -Action invoke-buildeffective -Force -Project <csproj>。' 'DarkGray'
    }
}

# ---- S4 构建（按需；唯一构建路径 = Build-Effective）----
if ($decision -eq 'Skip' -and $reason -eq 'adopted') {
    & $gateScript -RepoRoot $repoRoot -Configuration $options.Configuration -UpdateStamp -Origin adopted | Out-Null
    if ($LASTEXITCODE -eq 0) {
        Write-LaunchTrace 'STEP' '[S4] 基线登记：ok origin=adopted'
        Write-LaunchConsole '  已登记构建基线（origin=adopted）：此后仅当内容/产物变化才构建。' 'DarkGray'
    }
}

if ($decision -eq 'Build') {
    $processName = [System.IO.Path]::GetFileNameWithoutExtension([string]$contract['Host']['Entry'])
    $stopScript = Join-Path $repoRoot 'Frame\PowerShellScript\Share\Build\Stop-LauncherLocks.ps1'
    # 「忙」判定单源 = Stop-LauncherLocks -Query（进程载体 + 句柄载体；本件禁自行 Get-Process，D-05）。
    $queryArgs = @{ RepoRoot = $repoRoot; ProcessName = $processName; Configuration = $options.Configuration; Query = $true; Quiet = $true }
    if ($options.KillAnyPath) { $queryArgs['AnyPath'] = $true }
    $busyJson = @(& $stopScript @queryArgs) | Select-Object -Last 1
    $busy = $null
    if (-not [string]::IsNullOrWhiteSpace([string]$busyJson)) {
        try { $busy = $busyJson | ConvertFrom-Json } catch { $busy = $null }
    }
    if ($null -eq $busy) {
        Write-LaunchTrace 'ERROR' '[S4] 占用判定不可得（-Query 无输出）'
        Write-LaunchConsole '[launch] exit 2：占用判定不可得（禁以「不忙」冒充）' 'Red'
        Exit-Launch -Code 2
    }
    if ([bool]$busy.busy) {
        $procCount = @($busy.processes).Count
        $lockCount = @($busy.locked).Count
        if ($options.KillHost) {
            $stopArgs = @{ RepoRoot = $repoRoot; ProcessName = $processName; Configuration = $options.Configuration }
            if ($options.KillAnyPath) { $stopArgs['AnyPath'] = $true }
            & $stopScript @stopArgs
            if ($LASTEXITCODE -ne 0) {
                Write-LaunchTrace 'ERROR' ("[S4] 占用未解除：fail count={0} locked={1}" -f $procCount, $lockCount)
                Write-LaunchConsole '[launch] exit 5：宿主占用未解除（见上）' 'Red'
                Exit-Launch -Code 5
            }
            Write-LaunchTrace 'STEP' ("[S4] 占用解除：ok count={0} locked={1}" -f $procCount, $lockCount)
        }
        else {
            Write-LaunchTrace 'ERROR' ("[S4] 占用：fail count={0} locked={1} process={2}" -f $procCount, $lockCount, $processName)
            Write-LaunchConsole ("[launch] exit 5：共享面被占用（{0} 个 {1} / {2} 个产物被锁），构建会写被锁定的共享面。" -f $procCount, $processName, $lockCount) 'Red'
            Write-LaunchConsole '         处置：关闭 UI 后重试，或加 --kill-host 自动结束。' 'Yellow'
            Exit-Launch -Code 5
        }
    }

    $buildEntry = Join-Path $repoRoot ([string]$contract['Build']['Entry'])
    $buildScopeText = 'plan=launch'
    Write-LaunchConsole ("  构建中（{0} / mode={1} / {2}）..." -f [System.IO.Path]::GetFileName($buildEntry), [string]$contract['Build']['Mode'], $buildScopeText) 'Cyan'

    # 两阶段账本由 Plan 执行层（Invoke-BuildPlan run）唯一承担：本入口只判定与派发（E-06 / D-04）
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $buildStartUtc = [DateTime]::UtcNow
    # 作用域入口 = launch 计划（kind=launch）：构建/收敛/账本/生效断言由 Plan 执行层承担；判定事实经 WF_BUILD_DECISION 贯通。
    $buildArgs = @{ Configuration = $options.Configuration; Mode = [string]$contract['Build']['Mode']; Launch = $true }
    # 全量入口已删除：在飞复用由构建入口自行判定「等待 + 复用」。
    # 无全量旁路（--full 已删除）
    # 构建输出边流式边留证（唯一派发实现 = Invoke-LaunchBuildOnce）。
    $attempt = Invoke-LaunchBuildOnce -BuildEntry $buildEntry -BuildArgs $buildArgs
    $buildOutput = $attempt.Output
    $buildRc = [int]$attempt.Rc
    $buildFaulted = [bool]$attempt.Faulted
    $buildException = [string]$attempt.Exception
    $sw.Stop()
    # 10 = 构建入口判定「已在飞构建覆盖本次作用域」⇒ 复用现有产物（未构建，不是失败）。
    $buildReused = ($buildRc -eq 10)

    # 失败原因（判据载体 = 构建输出的结构化行）：[FAIL]/编译错误；无命中则取尾部非空行。
    # [REASON] 是计划层的人类可读信息通道（PlanReport.Write-BuildPlanResult），正常构建也会打印
    #（baseline/声明根/闭包）⇒ 不得作为失败证据，否则真实原因被信息行顶掉（2026-11-20 S4）。
    $buildReasonLines = @()
    if ($buildRc -ne 0 -and -not $buildReused) {
        $buildReasonLines = @(Get-LaunchBuildReasonLines -Lines @($buildOutput) -Exception $buildException -Patterns $failurePatterns)
    }
    $buildReasonHead = if ($buildReasonLines.Count -gt 0) { ([string]$buildReasonLines[0]).Trim() } else { '未在输出中捕获（详见 trace）' }

    $buildResult = if ($buildReused) { 'reused' } elseif ($buildRc -eq 0) { 'ok' } else { 'fail' }
    Set-LaunchBuildResultEnvironment -BuildResult $buildResult
    Write-LaunchTrace 'STEP' ("[S4] 构建：result={0} exit={1} took_ms={2} scope={3} faulted={4}" -f $buildResult, $buildRc, [int]$sw.Elapsed.TotalMilliseconds, $buildScopeText, $buildFaulted)
    # 事实入载体（只写不渲染）：渲染单出口 = Write-LaunchVerdict（S5 之后一次）。
    # 包装器崩溃 ≠ 构建器返回码：code=4 是本入口归一的契约码，faulted=true 标明「未完成构建」。
    $script:LaunchVerdict.build = [ordered]@{
        result  = $buildResult
        code    = $buildRc
        faulted = [bool]$buildFaulted
        causes  = @($buildReasonLines)
    }

    # ---- 陈旧面（产物在位但源已改）：证据 + 人工确认重建（非交互不等待；只重试 1 次）----
    # 判据载体 = 词表 StalePatterns + 本次构建期新写的 bake-stale-v1 报告（禁由叙述/旧证据推断）。
    if ($buildRc -ne 0 -and -not $buildReused -and $failOpen -and
        (Test-LaunchStaleCause -Lines $buildReasonLines -Patterns $stalePatterns)) {
        $staleReport = Read-LaunchStaleReport -RepoRoot $repoRoot -NotBeforeUtc $buildStartUtc
        $staleAssemblies = @($staleReport.changedAssemblies | Where-Object { $_ })
        $staleProjects = @($staleReport.projects | Where-Object { $_ })
        Write-LaunchTrace 'STEP' ("[S4] stale：detected assemblies={0} projects={1}" -f $staleAssemblies.Count, $staleProjects.Count)
        Write-LaunchConsole '[stale] Frame 权威产物在位但陈旧（源已改、dll 未重建）：' 'Yellow'
        if ($staleProjects.Count -gt 0) {
            Write-LaunchConsole ('  待重建工程 {0} 个：{1}' -f $staleProjects.Count, (($staleProjects | Select-Object -First 8) -join ', ')) 'Yellow'
        }
        elseif ($staleAssemblies.Count -gt 0) {
            Write-LaunchConsole ('  陈旧程序集 {0} 个：{1}' -f $staleAssemblies.Count, (($staleAssemblies | Select-Object -First 8) -join ', ')) 'Yellow'
        }
        if ($null -ne $staleReport) {
            $recordedGeneration = [string]$staleReport.recordedGeneration
            $currentGeneration = [string]$staleReport.currentGeneration
            Write-LaunchConsole ('  记录代={0} / 当前代={1}' -f
                $recordedGeneration.Substring(0, [Math]::Min(12, $recordedGeneration.Length)),
                $currentGeneration.Substring(0, [Math]::Min(12, $currentGeneration.Length))) 'DarkGray'
            Write-LaunchConsole ('  证据：{0}' -f (Join-Path $repoRoot 'BuildOutput\.build-gate')) 'DarkGray'
        }
        else {
            Write-LaunchConsole '  证据：未找到本次构建期的结构化报告（见上方 stale 明细）。' 'DarkGray'
        }

        $promptAvailable = Test-LaunchPromptAvailable
        $staleDecision = if ($promptAvailable) { Read-LaunchStaleDecision } else { 'Continue' }
        if (-not $promptAvailable) {
            Write-LaunchTrace 'STEP' '[S4] stale：decision=non-interactive（不等待；按运行意图以现有产物继续）'
        }
        if ($staleDecision -eq 'Rebuild') {
            Write-LaunchTrace 'STEP' '[S4] stale：decision=rebuild retry=1'
            # 重试仍走唯一构建入口（Build-Effective -Launch）：不在此处另造编译/烘焙路径。
            $retry = Invoke-LaunchBuildOnce -BuildEntry $buildEntry -BuildArgs $buildArgs
            $buildRc = [int]$retry.Rc
            $buildFaulted = [bool]$retry.Faulted
            $buildException = [string]$retry.Exception
            $buildOutput = $retry.Output
            if ($buildRc -ne 0) {
                $buildReasonLines = @(Get-LaunchBuildReasonLines -Lines @($buildOutput) -Exception $buildException -Patterns $failurePatterns)
                $buildReasonHead = if ($buildReasonLines.Count -gt 0) { ([string]$buildReasonLines[0]).Trim() } else { '未在输出中捕获（详见 trace）' }
            }
            else {
                $buildReasonLines = @()
                $buildReasonHead = ''
            }
            $buildResult = if ($buildRc -eq 0) { 'ok' } else { 'fail' }
            Set-LaunchBuildResultEnvironment -BuildResult $buildResult
            $script:LaunchVerdict.build = [ordered]@{
                result  = $buildResult
                code    = $buildRc
                faulted = [bool]$buildFaulted
                causes  = @($buildReasonLines)
            }
            Write-LaunchTrace 'STEP' ("[S4] stale：rebuild result={0} exit={1}" -f $buildResult, $buildRc)
            if ($buildRc -ne 0) {
                Write-LaunchConsole '[stale] 已重试 1 次仍未通过（不再询问）。' 'Red'
                Write-LaunchConsole '  处置：pwsh Frame\Invoke\Invoke-Frame.ps1 -Action invoke-buildeffective -Launch' 'Yellow'
            }
        }
        else {
            Write-LaunchTrace 'STEP' '[S4] stale：decision=continue（以现有产物继续；acceptance 记 unproven）'
        }
    }

    # 构建退出码 → 启动契约码：显式映射（switch = 表；新增码只加一行，禁 if 链语义降级）。
    #   10=reused（在飞构建已覆盖） · 5=busy · 2=judge-unavailable ⇒ 7=refuse · 8=not-effective · 其余非 0 ⇒ 4=build
    #   fail-open（运行意图）只覆盖「构建失败」族（default）；表中的 2/5/7/8 = 判据缺口/占用/拒绝/未生效，
    #   一律不可降级（AUDIT-12 D-09：原顺序由 fail-open 抢先吞掉 ⇒ 表内四码全成死分支，混代即从此入）。
    # 启动处置事实的默认值（后续分支可覆盖：reuse ⇒ reused）。
    # 与 buildResult 分账：构建结论不因启动处置而改写。
    $env:FILEDRIVEN_LAUNCH_ACTION = 'continue'
    if ($buildReused) {
        Write-LaunchTrace 'STEP' '[S4] 复用：ok source=inflight（已在飞构建覆盖本次作用域，未重复构建）'
        $env:FILEDRIVEN_LAUNCH_ACTION = 'reused'
        $env:FILEDRIVEN_LAUNCH_DECISION = '[S3] 判定：verdict=proceed decision=Skip reason=reuse-inflight took_ms=0'
    }
    else {
        switch ([int]$buildRc) {
            0 { }
            2 {
                # 判据不可得 ≠ 产物不可信：源码与上次成功构建同代（同 buildId/HEAD、工作区干净）时，
                # 复用现有产物与「判定=新鲜」等价，不把一次判定超预算变成一轮无信息往返。
                $sameGeneration = $failOpen -and $intentMode -eq 'Run' -and
                    (Test-LaunchArtifactsMatchLastBuild -RepoRoot $repoRoot -Configuration $options.Configuration)
                if ($sameGeneration) {
                    Write-LaunchTrace 'WARN' '[S4] 判据不可得：源码与上次成功构建同代 ⇒ fail-open 以现有产物继续（未重编）'
                    Write-LaunchConsole '  [WARN] 构建判据不可得；源码与上次成功构建同代 ⇒ 以现有产物继续（未重编）。' 'Yellow'
                    $env:FILEDRIVEN_BUILD_RESULT = 'failed'
                    $env:FILEDRIVEN_LAUNCH_ACTION = 'continue'
                    $env:FILEDRIVEN_LAUNCH_DECISION = ('{0} build_result=failed launch_action=continue exit=2 judge-unavailable-reuse' -f $decisionLine)
                }
                else {
                    Write-LaunchConsole '[launch] exit 7：构建判据不可得（计划层 exit 2：judge-unavailable / 判定段超预算）⇒ 拒绝启动，也不回退全量构建。' 'Red'
                    if (-not [string]::IsNullOrWhiteSpace([string]$buildReasonHead)) {
                        Write-LaunchConsole ('  原因：' + $buildReasonHead) 'Yellow'
                    }
                    Write-LaunchConsole '  处置：pwsh Frame\Invoke\Invoke-Frame.ps1 -Action build -Stage run（重测事实）；成本归因见 Data\Tests\build-plan\launch\build.log 的 decision-breakdown（预算表 = PlanContracts.psd1::DecisionBudget）' 'Yellow'
                    Exit-Launch -Code 7
                }
            }
            5 {
                Write-LaunchConsole '[launch] exit 5：共享面被占用（宿主锁定/单飞拒绝），本次未生效。' 'Red'
                Write-LaunchConsole '  处置：退出占用进程（编辑器终端/正在运行的产品）后重跑；仅需编译复核用 invoke-buildeffective -CompileOnly。' 'Yellow'
                Exit-Launch -Code 5
            }
            7 {
                Write-LaunchConsole '[launch] exit 7：构建判定为 Refuse（跨代且工作树有改动）⇒ 拒绝启动。' 'Red'
                Exit-Launch -Code 7
            }
            8 {
                Write-LaunchConsole '[launch] exit 8：生效面未成立（编译成功但装载面与产物不同源），任务未完成。' 'Red'
                Exit-Launch -Code 8
            }
            default {
                if ($failOpen) {
                    # 只落事实：措辞与原因由 Write-LaunchVerdict 单出口渲染（此处不再自拼一份）。
                    Write-LaunchTrace 'WARN' ("[S4] 构建失败（exit {0}）：{1} ⇒ fail-open 以现有产物继续启动" -f $buildRc, $buildReasonHead)
                    $script:LaunchVerdict.failOpen = $true
                    # 验收面判据（P0-3）：fail-open 是「产物面未闭环」的事实，必须对下游可见；
                    # 测试/验收出口据此判「环境降级」，不得把跨代产物上的功能异常记成 Agent 缺陷。
                    # 构建事实保持受控词（passed|failed|null）：fail-open 不改写构建结论，只追加启动处置事实。
                    $env:FILEDRIVEN_BUILD_RESULT = 'failed'
                    $env:FILEDRIVEN_LAUNCH_ACTION = 'continue'
                    # 决策行追加「本次构建失败」事实：应用侧日志只收本进程日志，不追加就会显示成「Build 成功」。
                    $env:FILEDRIVEN_LAUNCH_DECISION = ('{0} build_result=failed launch_action=continue exit={1}' -f $decisionLine, $buildRc)
                    Write-LaunchConsole '  提示：构建失败 ⇒ 运行产物可能与源码不同代；修复后请显式主动编译：Invoke-Frame -Action invoke-buildeffective -Force -Project <csproj>。' 'Yellow'
                }
                else {
                    Write-LaunchConsole ("[launch] exit 4：构建失败（exit {0}，见上方输出）" -f $buildRc) 'Red'
                    Exit-Launch -Code 4
                }
            }
        }
    }

    # 回执同由 Plan 执行层写入；本入口不再重复登记（禁双写）
}
else {
    if ($skipReason -eq 'stale-generation') {
        Write-LaunchTrace 'STEP' '[S4] 构建：skip（fail-open：产物陈旧/跨代，以现有产物启动）'
        Write-LaunchConsole '  跳过构建（产物陈旧/跨代；fail-open 以现有产物启动）。' 'Yellow'
        Write-LaunchConsole '  手动编译：Invoke-Frame -Action invoke-buildeffective -Force -Project <csproj>（或 build -Stage run 重跑编排）。' 'DarkGray'
        Write-LaunchConsole '  注意：-CompileOnly 只验证编译（产物在临时目录、不更新装载面）；要生效须去掉 -CompileOnly 且关闭宿主后重跑。' 'DarkGray'
    }
    else {
        Write-LaunchTrace 'STEP' '[S4] 构建：skip（判定=新鲜）'
        Write-LaunchConsole '  跳过构建（判定=新鲜）。' 'Green'
    }
}

if ($options.BuildOnly) {
    Write-LaunchTrace 'STEP' '[S7] 仅构建模式：完成（未启动）'
    Write-LaunchConsole '[launch] 仅构建模式：已完成，未启动。' 'DarkGray'
    exit $commandOkCode
}

# ---- S5 前置断言（契约 Preconditions 顺序执行）----
foreach ($precondition in @($contract['Preconditions'])) {
    switch ([string]$precondition) {
        'none' { Write-LaunchTrace 'STEP' '[S5] 前置：none（跳过）' }
        'assembly-closure' {
            # check 相关逻辑已按裁决移除：判据件 Check-AssemblyClosure.ps1 已删除，不再执行装配闭包门禁。
            Write-LaunchTrace 'STEP' '[S5] 装配闭包：check 已移除（跳过；不阻断启动）'
            Write-LaunchConsole '  [WARN] 装配闭包门禁已移除：本次启动不做 load-group-drift 判定。' 'Yellow'
            $script:LaunchVerdict.closure = [ordered]@{ result = 'skipped'; code = 0 }
        }
        'binary-contract' {
            # 成本闸（单一判据，非开关）：成员级闭包需全量解析面元数据（实测 ~40s）。
            # 构建成功 ⇒ 由构建门禁 BinaryContract@Build 覆盖（构建期同一实现，离线可付成本）；
            # 构建失败（fail-open）⇒ 必须在此兜底：半代产物正是从这条路径进入运行期。
            $buildFailed = ($null -ne $script:LaunchVerdict.build -and [string]$script:LaunchVerdict.build.result -eq 'fail')
            if (-not $buildFailed) {
                Write-LaunchTrace 'STEP' '[S5] 二进制契约：build=ok ⇒ 由构建门禁覆盖（启动期不重复全量扫描）'
                break
            }
            $preflightScript = Join-Path $repoRoot ([string]$contract['ContractPreflight']['Script'])
            if (-not (Test-Path -LiteralPath $preflightScript)) {
                Write-LaunchTrace 'ERROR' ('[S5] 二进制契约：fail 缺失断言件 ' + $preflightScript)
                Write-LaunchConsole ('[launch] exit 2：二进制契约断言件缺失 ' + $preflightScript) 'Red'
                Exit-Launch -Code 2
            }
            # 面 = 本机装载面（FaceId = 契约 Product；定义单源在 BinaryContract.psd1），不用全产品并集面。
            & $preflightScript -Mode $options.ContractPreflight -FaceId ([string]$contract['Product'])
            $preflightRc = Get-BuildNativeExitCode -Fallback 0
            Write-LaunchTrace 'STEP' ("[S5] 二进制契约：result={0} exit={1} mode={2}" -f $(if ($preflightRc -eq 0) { 'ok' } else { 'fail' }), $preflightRc, $options.ContractPreflight)
            if ($preflightRc -ne 0) {
                # 二进制契约断裂 = 产物间符号不可解析（类型级/成员级），是运行期 TypeLoad/MissingMethod 的直因。
                # 构建红（fail-open）不得把它降级放行——2026-11-30 的 MissingMethodException 正是「构建红 + 契约未判」叠加。
                $allowMixed = ([Environment]::GetEnvironmentVariable('WF_ALLOW_MIXED_GENERATION') -eq '1')
                if (-not $allowMixed) {
                    Write-LaunchTrace 'ERROR' ("[S5] 二进制契约断裂（exit {0}，mode={1}）：默认阻断（授权：WF_ALLOW_MIXED_GENERATION=1）" -f $preflightRc, $options.ContractPreflight)
                    Write-LaunchConsole '[launch] exit 3：二进制契约断裂（产物间符号不可解析，直接启动会 TypeLoadException/MissingMethodException）' 'Red'
                    Write-LaunchConsole '  处置：修构建并收敛到同代后重试；确需以混合代启动时显式 set WF_ALLOW_MIXED_GENERATION=1。' 'Yellow'
                    Exit-Launch -Code 3
                }
                Write-LaunchTrace 'WARN' ("[S5] 二进制契约断裂（exit {0}）：显式授权 WF_ALLOW_MIXED_GENERATION=1 ⇒ 继续启动" -f $preflightRc)
                Write-LaunchConsole '  [WARN] 二进制契约断裂但已显式授权 ⇒ 继续启动；可能以 TypeLoadException/MissingMethodException 退出。' 'Yellow'
            }
        }
        default {
            Write-LaunchTrace 'ERROR' ("[S5] 前置：fail 未知项 {0}" -f [string]$precondition)
            Write-LaunchConsole ("[launch] exit 2：未知前置 {0}" -f [string]$precondition) 'Red'
            Exit-Launch -Code 2
        }
    }
}

# 判定结果唯一出口（S3/S4/S5 已全部落表）：此后不再出现第二种措辞（禁自拼「构建完成/已记 unproven」）。
Write-LaunchVerdict -RepoRoot $repoRoot

# ---- S5c 验收信封（D2）：意图 × 环境事实的唯一聚合出口 ----
# 只聚合既有账本（acceptance / convergence / generation / loaded-face），不重算 closure/provenance；
# Accept 意图下不绿即拒绝进入验收（退出码 7，与用例 Fail 分码）；Run/Diagnose 只落事实。
$closureStateForEnvelope = if ($null -eq $script:LaunchVerdict.closure) { 'skipped' } else { [string]$script:LaunchVerdict.closure.result }
$buildStateForEnvelope = if ($null -eq $script:LaunchVerdict.build) { 'skipped' } else { [string]$script:LaunchVerdict.build.result }
$envelopeScript = Join-Path $repoRoot 'Projects\BuildFramework\Accept\Write-AcceptanceEnvelope.ps1'
$envelope = $null
if (Test-Path -LiteralPath $envelopeScript) {
    try {
        $envelope = & $envelopeScript -Root $repoRoot -Intent $intentMode -ClosureState $closureStateForEnvelope `
            -BuildState $buildStateForEnvelope -FailOpen ([bool]$script:LaunchVerdict.failOpen) -PassThru
    }
    catch {
        Write-LaunchTrace 'ERROR' ('[S5c] 验收信封：fail ' + $_.Exception.Message)
    }
}
else {
    Write-LaunchTrace 'ERROR' ('[S5c] 验收信封：缺失实现 ' + $envelopeScript)
}
$environmentVerdict = if ($null -ne $envelope) { [string]$envelope.environment } else { 'unknown' }
# 环境事实单写：子进程（宿主/执行体）只读此变量，禁各自再解析账本（第二真值）。
$env:FILEDRIVEN_ACCEPTANCE_ENVIRONMENT = $environmentVerdict
Write-LaunchTrace 'EVIDENCE' (('[S5c] 验收信封：intent={0} environment={1}' -f $intentMode, $environmentVerdict))
if ($acceptIntent -and $environmentVerdict -ne 'green') {
    Write-LaunchConsole (('[launch] exit 7：Accept 意图要求环境四绿，实际 environment={0} ⇒ 拒绝进入验收（不产生用例结论）。' -f $environmentVerdict)) 'Red'
    foreach ($r in @($envelope.reasons)) { Write-LaunchConsole ('   - ' + [string]$r) 'Yellow' }
    Exit-Launch -Code 7
}
if ($acceptIntent) {
    Write-LaunchConsole '  [accept] 环境四绿：允许进入验收（intent=Accept）。' 'Green'
}

# ---- S5b 冒烟（显式开启；默认不在每次启动付 90s）----
if ($options.Smoke) {
    $smokeScript = Join-Path $repoRoot ([string]$contract['Smoke']['Script'])
    if (-not (Test-Path -LiteralPath $smokeScript)) {
        Write-LaunchTrace 'ERROR' ('[S5] 冒烟：fail 缺失实现 ' + $smokeScript)
        Write-LaunchConsole ('[launch] exit 2：冒烟实现缺失 ' + $smokeScript) 'Red'
        Exit-Launch -Code 2
    }
    & $smokeScript -Product ([string]$contract['Product'])
    $smokeRc = Get-BuildNativeExitCode -Fallback 0
    Write-LaunchTrace 'STEP' ("[S5] 冒烟：result={0} exit={1}" -f $(if ($smokeRc -eq 0) { 'ok' } else { 'fail' }), $smokeRc)
    if ($smokeRc -ne 0) {
        Write-LaunchConsole '[launch] exit 6：启动冒烟未通过（未越过 bootstrap）' 'Red'
        Exit-Launch -Code 6
    }
}

# ---- S6 启动（ProcessStartInfo + WaitForExit = 生命周期唯一所有者）----
Import-Module (Join-Path $repoRoot 'Frame\PowerShellScript\Share\AssemblyClosure\AssemblyClosure.psm1') -Force -DisableNameChecking
$groupStates = @(Get-AssemblyClosureStates -RepoRoot $repoRoot -Configuration $options.Configuration |
    Where-Object { $_.Id -eq [string]$contract['Host']['Group'] })
if ($groupStates.Count -eq 0) {
    Write-LaunchTrace 'ERROR' ("[S6] 装载面：fail 装配闭包未声明组 '{0}'" -f [string]$contract['Host']['Group'])
    Write-LaunchConsole ("[launch] exit 3：装配闭包未声明组 '{0}'" -f [string]$contract['Host']['Group']) 'Red'
    Exit-Launch -Code 3
}

$argumentList = [System.Collections.Generic.List[string]]::new()
if ($options.Interactive) {
    $runner = Join-Path $repoRoot ([string]$contract['Host']['Interactive']['Script'])
    if (-not (Test-Path -LiteralPath $runner)) {
        Write-LaunchTrace 'ERROR' ('[S6] 交互运行器：fail 缺失 ' + $runner)
        Write-LaunchConsole ('[launch] exit 2：交互运行器缺失 ' + $runner) 'Red'
        Exit-Launch -Code 2
    }
    $target = Join-Path $PSHOME 'pwsh.exe'
    if (-not (Test-Path -LiteralPath $target)) { $target = 'pwsh.exe' }
    foreach ($a in @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $runner)) { $argumentList.Add($a) }
}
else {
    $target = Join-Path ([string]$groupStates[0].Root) ([string]$contract['Host']['Entry'])
    if (-not (Test-Path -LiteralPath $target)) {
        Write-LaunchTrace 'ERROR' ('[S6] 启动器：fail 缺失 ' + $target)
        Write-LaunchConsole ('[launch] exit 3：启动器缺失 ' + $target) 'Red'
        Exit-Launch -Code 3
    }
}
foreach ($a in $forward) { $argumentList.Add([string]$a) }

$workingRoot = [string]$contract['Host']['WorkingRoot']
$workingDirectory = if ($workingRoot -eq 'RepoRoot' -or [string]::IsNullOrWhiteSpace($workingRoot)) { $repoRoot } else { Join-Path $repoRoot $workingRoot }

Write-LaunchConsole ("  启动：{0}" -f $target) 'Cyan'
if ($options.Interactive) {
    Write-LaunchConsole '  交互运行器在前台等待输入；launcher 会一直等到它退出（菜单内输入 exit 结束）。' 'DarkGray'
}
Write-LaunchTrace 'STEP' ("[S6] 启动：begin target={0} argv={1}" -f $target, ($argumentList -join ' '))

$psi = [System.Diagnostics.ProcessStartInfo]::new($target)
$psi.WorkingDirectory = $workingDirectory
$psi.UseShellExecute = $false
# 交互宿主独占控制台：重定向会让子进程失去控制台句柄（菜单输出被吞 + Clear-Host 报「句柄无效」）。
# 非交互宿主（GUI 宿主进程）保持 tee 到 trace（LaunchTrace 基线标记不含 [STDOUT]，交互模式不 tee 不破门禁）。
$teeStreams = -not [bool]$options.Interactive
$psi.RedirectStandardOutput = $teeStreams
$psi.RedirectStandardError = $teeStreams
foreach ($a in $argumentList) { $psi.ArgumentList.Add($a) }

$sw = [System.Diagnostics.Stopwatch]::StartNew()
$process = [System.Diagnostics.Process]::Start($psi)
if ($null -eq $process) {
    Write-LaunchTrace 'ERROR' '[S6] 启动：fail 进程创建失败'
    Write-LaunchConsole '[launch] exit 2：启动器进程创建失败' 'Red'
    Exit-Launch -Code 2
}
$stdoutTask = $null
$stderrTask = $null
if ($teeStreams) {
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()
}
$process.WaitForExit()
$sw.Stop()

$stdoutText = ''
$stderrText = ''
if ($teeStreams) {
    try { if ($stdoutTask.Wait(5000)) { $stdoutText = [string]$stdoutTask.Result } } catch { }
    try { if ($stderrTask.Wait(5000)) { $stderrText = [string]$stderrTask.Result } } catch { }
}

if (-not [string]::IsNullOrEmpty($stdoutText)) {
    Write-LaunchTrace 'STDOUT' '<raw-begin>'
    foreach ($line in ($stdoutText -split "`r?`n")) { Write-LaunchTrace 'STDOUT' $line }
    Write-LaunchTrace 'STDOUT' '<raw-end>'
}
if (-not [string]::IsNullOrEmpty($stderrText)) {
    Write-LaunchTrace 'STDERR' '<raw-begin>'
    foreach ($line in ($stderrText -split "`r?`n")) { Write-LaunchTrace 'STDERR' $line }
    Write-LaunchTrace 'STDERR' '<raw-end>'
}

$processExitCode = $process.ExitCode
Write-LaunchTrace 'STEP' ("[S6] 启动：end pid={0} exit={1} alive_ms={2} tee={3}" -f $process.Id, $processExitCode, [int]$sw.Elapsed.TotalMilliseconds, $teeStreams)

# ---- S7 收尾（窗口保持策略归执行体，不归 bat）----
$hold = $false
if (-not $options.NoPause) {
    if ($processExitCode -ne 0 -and [string]$contract['Window']['HoldOnFailure'] -eq 'always') { $hold = $true }
    elseif ($processExitCode -eq 0 -and [string]$contract['Window']['HoldOnExit'] -eq 'until-key') { $hold = $true }
}
Write-LaunchTrace 'STEP' ("[S7] 收尾：exit={0} hold={1}" -f $processExitCode, $hold)
if ($hold) {
    Write-LaunchConsole '' 'Gray'
    Write-LaunchConsole '[launch] 按任意键关闭窗口…' 'DarkGray'
    try { [void][Console]::ReadKey($true) } catch { }
}
exit $processExitCode





