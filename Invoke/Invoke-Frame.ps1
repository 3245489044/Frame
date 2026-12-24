<#
.SYNOPSIS
    Frame\Invoke —— 统一调用入口层（单文件分发器；薄转发，无业务逻辑）
.DESCRIPTION
    M5 收敛：原 19 个逐件薄转发脚本收敛为**单一入口** + **分发表**（entries.psd1）；
    公共机制（目标解析 / 按名传参 / SpecCli 装配 / 退出码归一）下沉基础框架
    `PowerShellScript\Modules\Dispatcher\`。

    只组装参数并按名转发到唯一实现；自身不含 `dotnet test`/`dotnet build`（判据 = VerifySingleShot 守卫①）。
    退出码契约：0 通过 / 1 失败 / 2 异常或依赖缺失（子脚本未显式 exit ⇒ 归一为 2）。

    迁移映射（旧 -> 新；旧入口名 -> -Action 值）：
        Search-Repo          -> search-repo          Test-JsonFiles     -> test-jsonfiles
        Invoke-Regression    -> invoke-regression    Invoke-BuildEffective-> invoke-buildeffective
        Locate-Test          -> locate-test          Locate-Build       -> locate-build
        Locate-Port          -> locate-port          Invoke-SpecGen     -> invoke-specgen
        Get-SpecChain        -> get-spec-chain       New-SpecChain      -> new-spec-chain
        Use-SpecChain        -> use-spec-chain       Set-SpecChain      -> set-spec-chain
        Remove-SpecChain     -> remove-spec-chain    New-SpecChains     -> new-specchains
        ForEach-SpecCase     -> foreach-speccase     Test-SpecRefs      -> test-specrefs
        Get-SpecGenerated    -> get-specgenerated
    旧 `.\X.ps1 -P v` ⇔ 新 `.\Invoke-Frame.ps1 -Action x -P v`。
    注：invoke-specgen 的 `--manifest` 开关在新入口名为 `-EmitManifest`（与 `-Manifest` 路径参数区分）。
    注：门禁层（Invoke-Verify / Invoke-GateCheck）已于 2026-12-11 随其执行体整体废弃，不再提供入口。
.EXAMPLE
    .\Invoke-Frame.ps1 -Action build -Stage run -Changed 'Frame\CsharpPrj\Share\X.cs'
.EXAMPLE
    .\Invoke-Frame.ps1 -Action locate-port -Key DecisionRecorder.AuditProbe
.EXAMPLE
    .\Invoke-Frame.ps1 -Action get-spec-chain -Explain
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet(
        'search-repo', 'test-jsonfiles',
        'locate-batch', 'call-shell',
        'invoke-regression', 'locate-test', 'locate-build', 'locate-port', 'locate-failure',
        'invoke-buildeffective', 'invoke-verify-change', 'launch', 'invoke-launch-selftest', 'launch-smoke', 'llm-gate',
        'build',
        'invoke-specgen', 'get-spec-chain', 'new-spec-chain', 'use-spec-chain', 'set-spec-chain',
        'remove-spec-chain', 'new-specchains', 'foreach-speccase', 'test-specrefs', 'get-specgenerated',
        'read-agentdb', 'watch-observe', 'state-root-audit', 'task-consistency-audit',
        'graph-doctor', 'graph-archive-legacy', 'graph-key-normalize', 'graph-rebuild', 'edge-stamp-repair',
        'invoke-dataref',
        # 场景素材管线（SceneBake）：唯一动作面 = PowerShellScript\Scene\Invoke-Scene.ps1
        'scene-build', 'scene-plan', 'scene-bake', 'scene-preview', 'scene-check',
        'scene-catalog', 'scene-batch', 'scene-kinds', 'scene-item'
    )]
    [string]$Action,

    # ---------- 场景素材管线（scene-*）：仅转发，语义在 PowerShellScript\Scene\Invoke-Scene.ps1 ----------
    [string]$Recipe = '',
    [string]$OutDir = '',
    [string]$ModelPath = '',
    [string]$GlbPath = '',
    [string]$Baseline = '',
    [string]$Root = '',
    [string]$Catalog = '',
    [string]$WorkDir = '',
    [int]$Jobs = 0,
    [switch]$Rebuild,

    [string[]]$Changed = @(),
    # R11 验证闭包：调用方可追加未由 -Changed 表达的依赖。
    [string[]]$ClosurePath = @(),
    [string]$ClosurePathCsv = '',
    [string]$Plan = '',
    # 构建单入口的阶段（B7）：仅 -Action build 消费；与调用治理信封的 -Phase 互不复用。
    [string]$Stage = '',
    [string]$TestSet = '',
    [string]$GrantFile = '',
    # 验收意图（D2）：仅验收类动作消费（invoke-regression）；缺省空 = 执行体各自缺省（Run），零行为变化。
    [ValidateSet('', 'Run', 'Accept', 'Diagnose')]
    [string]$Intent = '',

    [ValidateSet('default', 'agent', 'infra')]
    [string]$Matrix = 'default',
    [string[]]$Test = @(),
    # 测试快慢分组：fast = 排除慢类别；slow = 仅慢类别（TestCategory 约定见 TestCategories.cs）。
    [ValidateSet('', 'all', 'fast', 'slow')]
    [string]$Speed = '',
    # 验证分档（空 = 历史行为；fast = 仅静态判据，零构建/零用例）
    [ValidateSet('', 'fast', 'standard', 'full')]
    [string]$Tier = '',
    [string[]]$Project = @(),
    # 测试类名匹配（正则，多值 = OR）：invoke-regression 定向到「声明该类的工程」。
    [string[]]$Class = @(),
    [string[]]$Case = @(),
    [int]$Parallel = 4,
    [switch]$NoKnownRedOk,
    [switch]$WithGates,

    [string[]]$Name = @(),
    [string[]]$Key = @(),
    [string]$Configuration = 'Debug',

    # 生效面重建（BakeFreshness 陈旧时唯一修复入口）：仅 -Action invoke-buildeffective 消费。
    # 不声明会被 ValueFromRemainingArguments 吞进 RawArgs，调用治理按 R2 拒绝（判据提示因此不可达）。
    [switch]$Launch,

    # 启动面透传通道（唯一）：bat 的 %* 原样进入 RawArgs，禁再经环境变量中转
    [string]$Product = '',
    [string]$EntryId = '',
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$RawArgs = @(),

    [string]$Manifest = '',
    [switch]$EmitManifest,
    [string[]]$Only = @(),
    [string]$Domain = '',
    # CLI 逗号归一（P4）：`pwsh -File` 不会把 "A,B,C" 拆成数组 ⇒ 显式 CSV 变体。
    [string]$OnlyCsv = '',
    [string]$ProjectCsv = '',
    [string]$TestCsv = '',
    [string]$ClassCsv = '',
    [string]$CaseCsv = '',
    [string]$ChangedCsv = '',
    [string]$RepoCsv = '',
    [string]$PathSpecCsv = '',
    [string]$PatternCsv = '',
    # 批量定位（locate-batch）：符号多值 + CLI 逗号变体（数组参数须有 *Csv，否则子进程重生不可用）。
    [string[]]$Symbols = @(),
    [string]$SymbolsCsv = '',
    # 裸 shell（call-shell）：命令原文（命中 ShellDeny/EditPhaseShellDeny ⇒ exit 3）。
    [string]$Command = '',
    # 机读结果落点（受控：供调用方解析结构化结论）。
    [string]$ResultJson = '',

    [string]$CasesRoot = '',
    [string]$Out = '',
    [string]$OutFile = '',
    [int]$MinShare = 2,
    [int]$MinUses = 2,
    [string]$Suite = '',
    [string]$Chain = '',
    [string]$From = '',
    [switch]$Json,
    [string]$JsonPayload = '',
    [string]$Ports = '',
    [string[]]$Source = @(),
    [string]$Config = '',
    [int]$Port = 0,
    [string]$Listen = '',
    [string]$Upstream = '',
    [string]$DataRoot = '',
    [string]$Pricing = '',
    [ValidateSet('dev', 'locked', 'enforce', 'manual', 'off')]
    [string]$Mode = 'dev',
    # 引用对账模式（invoke-dataref 专用；与共享 -Mode 分账，避免放宽其他动作的 arg-contract）。
    [ValidateSet('scan', 'apply', 'manual')]
    [string]$DataRefMode = 'scan',
    # C3 追加登记开关（仅 invoke-dataref -DataRefMode apply 消费）。
    [switch]$AutoRegister,
    # 删除项逐条人工确认（仅 invoke-dataref apply 消费；CI 禁用）。
    [switch]$Manual,
    [string[]]$Path = @(),
    [string]$Filter = '*.json',
    [string]$Exclude = '',
    [string]$Schema = '',
    [string[]]$Repo = @(),
    [string[]]$PathSpec = @(),
    [string[]]$Pattern = @(),
    [int]$MaxFiles = 200,
    [string]$Shape = '',
    [string]$SuitePattern = '',
    [string]$CasePattern = '',

    [ValidateSet('agent', 'graph', 'all')]
    [string]$Store = 'all',
    [string]$Table = '',
    [string]$Collection = '',
    [string]$Where = '',
    [int]$Limit = 50,
    [string]$StateRoot = '',
    [string]$DllDir = '',
    [string]$TaskKey = '',

    [string]$PipeName = '',
    [string]$PipePrefix = 'agent-observe',
    [switch]$Probe,
    [string]$ScopeId = '',
    [string]$Kind = '',
    [int]$Backlog = 0,
    [switch]$Query,
    [int]$TimeoutMs = 1500,
    [int]$WindowSec = 0,
    [int]$MaxEvents = 0,

    [switch]$Write,
    [switch]$Verify,
    [switch]$Check,
    [switch]$Explain,
    [switch]$ShowDetail,
    [switch]$DryRun,
    [switch]$Assert,
    # 诊断期只验编译（不产生效凭证）：仅 -Action invoke-buildeffective 消费。
    # 不声明会被 ValueFromRemainingArguments 吞进 RawArgs，调用治理按 R2 拒绝（诊断编译因此不可达）。
    [switch]$CompileOnly,
    # 显式主动编译（仅 invoke-buildeffective 消费）：穿透「未改动工程不可编译」守卫。
    # 用途：改动已提交/工作区干净（守卫看不到改动面）时仍需重编。
    [switch]$Force,
    # 对齐基线受控重建（D4）：仅验证类动作消费（invoke-regression / invoke-buildeffective）。
    [switch]$ResetAlignment,
    [switch]$IncludeDeprecated,
    [switch]$Untracked,
    [switch]$IncludeRows,
    [switch]$SelfTest,
    [switch]$Apply,
    [switch]$List,
    [switch]$Literal,
    [switch]$Regex,
    [switch]$FailOnEmpty,
    [switch]$Quiet,
    [switch]$TemplateContract,

    # ── 调用治理（AX.CallAdmissibility）：票据五要素 + 区分力（缺 ⇒ shadow 记 R1 / enforce 拒绝）──
    [string]$Batch = '',
    [ValidateSet('diagnose', 'edit', 'verify')]
    [string]$Phase = '',
    [string]$Ticket = '',
    [string]$Discriminates = '',
    [string]$Purpose = '',
    [string]$ExpectedOutcome = '',
    [switch]$StrictCalls,
    [switch]$NoLedger
)

$ErrorActionPreference = 'Stop'

# 全量入口已删除（人裁决）：矩阵 / 全部门禁 / 全量作用域不得经本入口发起。
if ($PSBoundParameters.ContainsKey('Matrix')) {
    throw '[Invoke-Frame] 全量测试矩阵入口已移除（-Matrix）：请用 -Test / -Project / -Case 定向运行。'
}
if (@($RawArgs) -contains '-All') {
    throw '[Invoke-Frame] 全部门禁入口已移除（-All）：请用 -Only / -Domain 指定门禁集合。'
}

# ── 通用机制件（基础框架单一实现点；加载失败即抛，禁静默降级）──
. (Join-Path $PSScriptRoot '..\PowerShellScript\Modules\Dispatcher\_init.ps1')

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$dispatchTable = Import-DispatchTable -Path (Join-Path $PSScriptRoot 'entries.psd1')
$entry = Get-DispatchEntry -Table $dispatchTable -Action $Action
$bound = $PSBoundParameters

# RawForward（表声明）：目标只声明 RawArgs 时，点名项按 `--name value` 折进 RawArgs。
# 否则本入口同名形参会按目标形参绑定 ⇒ arg-contract 判「未声明」丢弃（--intent/--configuration 即此形态）。
if ($entry.ContainsKey('RawForward')) {
    foreach ($name in @($entry['RawForward'])) {
        if (-not $bound.ContainsKey($name)) { continue }
        $value = $bound[$name]
        $bound.Remove($name)
        if ($null -eq $value -or ($value -is [string] -and [string]::IsNullOrWhiteSpace([string]$value))) { continue }
        $token = '--' + ([string]$name).ToLowerInvariant()
        $raw = [System.Collections.Generic.List[string]]::new()
        if ($bound.ContainsKey('RawArgs')) { foreach ($a in @($bound['RawArgs'])) { $raw.Add([string]$a) } }
        if (-not $raw.Contains($token)) { $raw.Add($token); $raw.Add([string]$value) }
        $bound['RawArgs'] = @($raw)
    }
}

# CSV 变体归一（P4）：覆盖同名数组形参后自身移除，避免透传到目标脚本。
$csvMap = @(
    @{ Csv = 'OnlyCsv'; Name = 'Only' },
    @{ Csv = 'ProjectCsv'; Name = 'Project' },
    @{ Csv = 'TestCsv'; Name = 'Test' },
    @{ Csv = 'ClassCsv'; Name = 'Class' },
    @{ Csv = 'CaseCsv'; Name = 'Case' },
    @{ Csv = 'ChangedCsv'; Name = 'Changed' },
    @{ Csv = 'ClosurePathCsv'; Name = 'ClosurePath' },
    @{ Csv = 'RepoCsv'; Name = 'Repo' },
    @{ Csv = 'PathSpecCsv'; Name = 'PathSpec' },
    @{ Csv = 'PatternCsv'; Name = 'Pattern' },
    @{ Csv = 'SymbolsCsv'; Name = 'Symbols' }
)
foreach ($m in $csvMap) {
    if ($bound.ContainsKey($m.Csv)) {
        $bound[$m.Name] = @([string]$bound[$m.Csv] -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        $bound.Remove($m.Csv)
    }
}

# ── 数组形参归一（P4 补完）──
# `pwsh -File` 把 "A,B,C" 作为**单元素**交给 [string[]] 形参（csvMap 只覆盖 *Csv 变体）。
# 不在此展开的后果有两条，且第二条是静默的：
#   ① 目标脚本收到一整串（下游 -Changed 语义被压平）；
#   ② 验证指纹对「拼接串」做 Test-Path 失败 ⇒ hash='missing' ⇒ 指纹不含任何源码内容
#      ⇒ 源码改了指纹不变 ⇒ R11 误判「同一验证闭包」并永久拒绝复验（已实测）。
$arrayParams = @('Only', 'Project', 'Test', 'Class', 'Case', 'Changed', 'ClosurePath', 'Repo', 'PathSpec', 'Pattern', 'Symbols')
foreach ($name in $arrayParams) {
    if (-not $bound.ContainsKey($name)) { continue }
    $values = [System.Collections.Generic.List[string]]::new()
    $queue = [System.Collections.Generic.Queue[object]]::new()
    foreach ($rawEntry in @($bound[$name])) { $queue.Enqueue($rawEntry) }
    while ($queue.Count -gt 0) {
        $item = $queue.Dequeue()
        if ($item -is [System.Collections.IEnumerable] -and $item -isnot [string]) {
            foreach ($sub in $item) { $queue.Enqueue($sub) }
            continue
        }
        foreach ($part in ([string]$item -split '[,;]')) {
            $trimmed = $part.Trim().Trim('"').Trim("'")
            if ($trimmed) { $values.Add($trimmed) }
        }
    }
    $bound[$name] = @($values | Select-Object -Unique)
}
# 路径类数组展开（V1 兜底）：调用方把多路径拼成单串（空格连接）时，[string[]] 形参只看到一个元素，
# 下游 Test-Path 得 missing ⇒ 指纹不含源码内容 ⇒ R11 误判同闭包。判据载体 = 「每一段都真实存在」：
# 全存在 ⇒ 拆成多路径；否则原样保留（合法空格路径 / 拼错路径不得被猜分）。
foreach ($name in @('Changed', 'ClosurePath')) {
    if (-not $bound.ContainsKey($name)) { continue }
    $expanded = [System.Collections.Generic.List[string]]::new()
    foreach ($pathEntry in @($bound[$name])) {
        $raw = [string]$pathEntry
        if ($raw -notmatch '\s') { $expanded.Add($raw); continue }
        $parts = @($raw -split '\s+' | Where-Object { $_ })
        $allExist = $parts.Count -gt 1
        foreach ($p in $parts) {
            $full = if ([IO.Path]::IsPathRooted($p)) { $p } else { Join-Path $repoRoot ($p -replace '/', '\') }
            if (-not (Test-Path -LiteralPath $full)) { $allExist = $false; break }
        }
        if ($allExist) { foreach ($p in $parts) { $expanded.Add($p) } }
        else { $expanded.Add($raw) }
    }
    $bound[$name] = @($expanded | Select-Object -Unique)
}

# 治理面同步：指纹计算读 param 变量（不读 $bound），漏同步等同于不展开。
foreach ($name in $arrayParams) {
    if ($bound.ContainsKey($name)) {
        Set-Variable -Name $name -Value @($bound[$name]) -Scope Local
    }
}
# 验证面选择参数进指纹：不同测试工程/用例不得共用同一闭包指纹（否则 R11 误判已判定）。
$scopeArgs = @(
    @($Project | ForEach-Object { 'project=' + [string]$_ })
    @($Test | ForEach-Object { 'test=' + [string]$_ })
    @($Case | ForEach-Object { 'case=' + [string]$_ })
    @($Class | ForEach-Object { 'class=' + [string]$_ })
    @($Only | ForEach-Object { 'only=' + [string]$_ })
    $(if ($TestSet) { 'testset=' + $TestSet })
    $(if ($Speed) { 'speed=' + $Speed })
    $(if ($Tier) { 'tier=' + $Tier })
    $(if ($Domain) { 'domain=' + $Domain })
)

# SUP-07：-Plan 模式下 wrapper 的 Changed 恒为空 ⇒ 指纹退化为「闭包路径集」，同一改动面 fail 一次即永久拒验。
# 修法 = 计划内容 hash + 计划内 Changed 一并入指纹输入（判据仍是「同一验证闭包」，不放宽一次性纪律）。
if (-not [string]::IsNullOrWhiteSpace($Plan)) {
    $planPath = if ([IO.Path]::IsPathRooted($Plan)) { $Plan } else { Join-Path $repoRoot ($Plan -replace '/', '\') }
    if (Test-Path -LiteralPath $planPath) {
        $planHash = [Convert]::ToHexString(
            [System.Security.Cryptography.SHA256]::HashData([IO.File]::ReadAllBytes($planPath))).Substring(0, 16)
        $scopeArgs += @('plan=' + $planHash)
        try {
            $planDoc = [IO.File]::ReadAllText($planPath) | ConvertFrom-Json
            $planChanged = @($planDoc.Changed | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ } | Select-Object -Unique)
            if ($planChanged.Count -gt 0) {
                $scopeArgs += @('plan-changed=' + $planChanged.Count)
                if (@($Changed).Count -eq 0) {
                    $Changed = $planChanged
                    $bound['Changed'] = $Changed
                }
            }
        }
        catch {
            Write-Host "  [WARN] -Plan 解析失败（指纹仍含内容 hash）：$planPath" -ForegroundColor Yellow
        }
    }
    else {
        Write-Host "  [WARN] -Plan 文件不存在（指纹不含计划内容）：$planPath" -ForegroundColor Yellow
    }
}

# ── 调用治理（CallGovernor）：相位 → 票据/区分力 → 参数契约 → 分账预算 → 零增益重复 ──
# 判据载体 = 结构事实（参数集合/账本计数/声明表），不读执行者叙述；
# shadow 模式只记录并可见化，enforce 模式按原因码拒绝（策略单源 = Baselines\CallGovernance.psd1）。
$envelopeParams = @('Action', 'Batch', 'Phase', 'Ticket', 'Discriminates', 'Purpose', 'ExpectedOutcome', 'StrictCalls', 'NoLedger', 'ClosurePath', 'ClosurePathCsv')
# 参数契约单源（E1/E3）：目标脚本 param 反射派生，分发表不再手写 Map。
# 派生失败 ⇒ 退出码 2（禁降级为空集：空集会让所有实参被当「未声明」拒绝）。
$acceptedParams = @()
$resolvedTarget = $null
$contractMap = @{}
try {
    if ([string]$entry['Kind'] -eq 'Ps') {
        $resolvedTarget = Resolve-DispatchTarget -BaseDir $PSScriptRoot -RelativePath ([string]$entry['Target'])
        $contractMap = (Get-DispatchContract -Entry $entry -BaseDir $PSScriptRoot).Map
        $acceptedParams += @($contractMap.Keys)
    }
    elseif ([string]$entry['Kind'] -eq 'SpecCli') {
        foreach ($opt in @($entry['Options'])) { $acceptedParams += [string]$opt['Param'] }
    }
}
catch {
    Write-DispatchFailure -ErrorRecord $_
    exit 2
}
if ($entry.ContainsKey('Always')) { $acceptedParams += @($entry['Always']) }
if ($entry.ContainsKey('Fixed')) { $acceptedParams += @($entry['Fixed'].Keys) }
$droppedParams = @($bound.Keys | Where-Object { $envelopeParams -notcontains $_ -and $acceptedParams -notcontains $_ })

$governorPath = Join-Path $PSScriptRoot '..\PowerShellScript\Baselines\CallGovernor.psm1'
Import-Module $governorPath -Force -DisableNameChecking
$callPolicy = Import-CallGovernance -RepoRoot $repoRoot
if ($StrictCalls) { $callPolicy['Mode'] = 'enforce' }
$ledger = Open-CallLedger -Policy $callPolicy -RepoRoot $repoRoot -Batch $Batch -Phase $Phase
# 批次/相位经进程环境向子进程传播（账实对账只读结构事实；不改变任何判定）
[Environment]::SetEnvironmentVariable('WF_CALL_BATCH', $Batch)
[Environment]::SetEnvironmentVariable('WF_CALL_PHASE', $Phase)
$script:GateBoundedActions = @('invoke-regression', 'invoke-buildeffective', 'invoke-verify-change')
$boundedChild = ($env:WF_GATE_BOUNDED_CHILD -eq '1')
$isVerifyAction = (Get-CallActionClass -Policy $callPolicy -Action $Action) -eq 'verify'
# 验证闭包含产物面：重烘后 changed 内容不变，但被验证的 dll 已变 ⇒ 必须允许一次新领取。
# 判据载体 = 对齐 stamp（内容哈希写盘点）；缺失不伪造（只在存在时加入）。
if ($isVerifyAction) {
    $alignStampRel = 'Environment\CentralTest\BuildOutput\' + $Configuration + '\.product-align.json'
    if ((Test-Path -LiteralPath (Join-Path $repoRoot $alignStampRel) -PathType Leaf) -and
        (@($ClosurePath) -notcontains $alignStampRel)) {
        $ClosurePath = @(@($ClosurePath) + $alignStampRel)
        $bound['ClosurePath'] = $ClosurePath
    }
}
$willLaunchBoundedChild = (-not $boundedChild) -and ($script:GateBoundedActions -contains [string]$Action)
$inheritedVerifyFingerprint = if ($boundedChild -and $isVerifyAction) { [string]$env:WF_VERIFY_FINGERPRINT } else { '' }
$skipVerifyClaim = $willLaunchBoundedChild
$admission = Resolve-CallAdmissibility -Policy $callPolicy -Ledger $ledger -Action $Action -Phase $Phase `
    -DroppedParams $droppedParams -Ticket $Ticket -Discriminates $Discriminates `
    -RepoRoot $repoRoot -Changed $Changed -ClosurePath $ClosurePath -ScopeArgs $scopeArgs `
    -SkipVerifyClaim:$skipVerifyClaim -VerifyFingerprint $inheritedVerifyFingerprint
if ($admission.Hard) {
    Write-Host ("[CallGovernor][{0}] {1}" -f $admission.ReasonCode, $admission.Message) -ForegroundColor Yellow
}
if (-not $admission.Allowed) {
    Get-CallLedgerReport -Ledger $ledger | ForEach-Object { Write-Host $_ }
    if (-not $NoLedger) {
        Write-CallOutcome -Ledger $ledger -Action $Action -ReasonCode $admission.ReasonCode -Discriminates $Discriminates `
            -Phase $Phase -ExitCode 3 -Admitted $false -Note 'rejected' | Out-Null
    }
    exit 3
}

# SpecCli 缺省注入（等价于原 SpecChain 系列 `$PSBoundParameters.ContainsKey('CasesRoot')` 缺省 = AgentTest）
if (-not $bound.ContainsKey('CasesRoot')) {
    $bound['CasesRoot'] = (Join-Path $repoRoot 'Environment\CentralTest\AgentTest')
}
$specCliProject = Join-Path $repoRoot 'Environment\CentralTest\SpecSourceGen\Cli\SpecSourceGen.Cli.csproj'
$specCliDll = Join-Path $repoRoot 'Environment\CentralTest\BuildOutput\Debug\net10.0\SpecSourceGen.Cli.dll'

# ── 取门动作的执行体边界 ──
# 门锁的互斥载体是**进程内文件句柄**：句柄只在持有进程退出时由内核回收。若取门发生在长驻宿主
# （VS Code 集成终端 / agent 常驻 shell）里，一次被中断的调用会让锁永不释放（实测：全仓排队 30 分钟）。
# 故把「会取仓库级构建门的动作」一律收敛到短命子进程：锁生命周期 = 进程生命周期。
# 载体 = 动作清单（结构事实）；子进程以 WF_GATE_BOUNDED_CHILD 标记防递归。
# 自记账动作：其执行体自己是账本唯一写者（拒绝/执行都入账）。入口侧不再写第二遍，
# 否则一次调用记两条 ⇒ 分账预算被凭空放大一倍（判据载体：账本 counts）。
$script:SelfLedgerActions = @('call-shell')

function ConvertTo-BoundedCliArgs {
    <# 已绑定参数 → 子进程 argv（switch 仅在为真时出现；数组沿用既有 CSV 约定；Exclude=父侧已判定丢弃者）。 #>
    param(
        [hashtable]$BoundParameters,
        [string[]]$Exclude = @()
    )

    $argv = @()
    foreach ($key in @($BoundParameters.Keys | Sort-Object)) {
        if ($key -in @('Action')) { continue }
        if ($Exclude -contains $key) { continue }
        $value = $BoundParameters[$key]
        if ($null -eq $value) { continue }
        if ($value -is [switch]) { if ($value.IsPresent) { $argv += ('-' + $key) }; continue }
        if ($value -is [bool]) { if ($value) { $argv += ('-' + $key) }; continue }
        if ($value -is [System.Collections.IEnumerable] -and $value -isnot [string]) {
            $items = @($value)
            if ($items.Count -eq 0) { continue }
            $csvNames = @('Only', 'Project', 'Test', 'Class', 'Case', 'Changed', 'ClosurePath', 'Repo', 'PathSpec', 'Pattern', 'Symbols')
            if ($csvNames -contains $key) {
                $argv += ('-' + $key + 'Csv')
                $argv += ([string]::Join(',', @($items | ForEach-Object { [string]$_ })))
                continue
            }
            throw ("[Invoke-Frame] 子进程重生不支持数组参数 -{0}（缺 CSV 变体；请新增 -{0}Csv 或改建单值时传递）" -f $key)
        }
        $argv += ('-' + $key)
        $argv += [string]$value
    }
    return , $argv
}

function Get-VerifyExecutionOutcome {
    param([int]$ExitCode)

    if ($ExitCode -eq 0) { return 'pass' }
    # 保守归因：7 = 明确环境不成立；5 = 共享面/产物占用或单飞拒绝；2 = 异常/依赖/构建或程序集前置问题；1 = 用例/断言失败，不能白烧重试。
    if ($ExitCode -eq 7 -or $ExitCode -eq 5 -or $ExitCode -eq 2) { return 'infra-fail' }
    return 'fail'
}

$verifyClaimCompleted = $false
$verifyExecutionStarted = $false
$rc = 0
try {
    switch ([string]$entry['Kind']) {
        'Ps' {
            $target = $resolvedTarget
            $params = New-DispatchParams -Entry $entry -BoundParameters $bound -ParamMap $contractMap
            if ($willLaunchBoundedChild) {
                # 短命子进程执行体：锁随进程退出被内核回收 ⇒ 中断不再产生永久占用
                # 父侧已判定「未声明」的参数不得透传（否则子进程被同一契约再拒一次，语义静默改变）
                $childDropParams = @($bound.Keys | Where-Object { $envelopeParams -notcontains $_ -and $acceptedParams -notcontains $_ })
                $childArgs = @('-NoProfile', '-File', $PSCommandPath, '-Action', [string]$Action) + (ConvertTo-BoundedCliArgs -BoundParameters $bound -Exclude $childDropParams)
                $pwshExe = (Get-Process -Id $PID).Path
                $prevBounded = $env:WF_GATE_BOUNDED_CHILD
                $prevFingerprint = $env:WF_VERIFY_FINGERPRINT
                $env:WF_GATE_BOUNDED_CHILD = '1'
                $env:WF_VERIFY_FINGERPRINT = [string]$admission.Fingerprint
                try {
                    Write-Host ("[Invoke-Frame] 子进程执行（取门动作；锁生命周期=进程生命周期）：{0}" -f ($childArgs -join ' ')) -ForegroundColor DarkGray
                    & $pwshExe @childArgs
                    $rc = Get-NormalizedExitCode
                }
                finally {
                    $env:WF_GATE_BOUNDED_CHILD = $prevBounded
                    $env:WF_VERIFY_FINGERPRINT = $prevFingerprint
                }
            }
            else {
                if ($isVerifyAction -and $null -ne $admission.Claim) { $verifyExecutionStarted = $true }
                & $target @params
                $rc = Get-NormalizedExitCode
            }
        }
        'SpecCli' {
            if ($Action -eq 'invoke-specgen' -and $EmitManifest) { $bound['Manifest'] = $true }
            $cliArgs = New-SpecCliArgs -Entry $entry -BoundParameters $bound
            if ($isVerifyAction -and $null -ne $admission.Claim) { $verifyExecutionStarted = $true }
            if (Test-Path -LiteralPath $specCliDll) {
                & dotnet $specCliDll $cliArgs
            } else {
                & dotnet run --project $specCliProject -c Debug -- $cliArgs
            }
            $rc = Get-NormalizedExitCode
        }
        default {
            throw "[Invoke-Frame] 未知 Kind：$($entry['Kind'])（动作 '$Action'）"
        }
    }
} catch {
    $rc = 2
    Write-Host ("[Invoke-Frame][at] {0}" -f $_.InvocationInfo.PositionMessage) -ForegroundColor DarkGray
    # 失败出口单源（Dispatcher.Write-DispatchFailure）：保留类型/位置/脚本栈；禁压成一行 Message 文本。
    Write-DispatchFailure -ErrorRecord $_
} finally {
    # 只有实际执行验证动作的 bounded child / 非 bounded 直接进程写回结果；
    # 父进程只启动 child，不替 child 判结论，拒绝路径也不会进入这里。
    if ($isVerifyAction -and $verifyExecutionStarted -and -not $verifyClaimCompleted -and
        $null -ne $admission.Claim -and $admission.Claim.Admitted) {
        $verifyOutcome = Get-VerifyExecutionOutcome -ExitCode $rc
        try {
            $completion = Complete-VerifyOnceClaim -Policy $callPolicy -RepoRoot $repoRoot -Action $Action `
                -Fingerprint $admission.Fingerprint -Outcome $verifyOutcome -Reason ("exit={0}" -f $rc)
            $verifyClaimCompleted = [bool]$completion.Updated
        }
        catch {
            Write-Host ("[CallGovernor][R11] 验证领取结果写回失败：{0}" -f $_.Exception.Message) -ForegroundColor Red
            if ($rc -eq 0) { $rc = 2 }
        }
    }

    # 记账（唯一写入口；与退出码同拍，拒绝亦入账已在上面处理）
    # 自记账动作（call-shell）由其执行体写账，这里跳过以防重复计数。
    if (-not $NoLedger -and $null -ne $ledger -and $script:SelfLedgerActions -notcontains [string]$Action) {
        Write-CallOutcome -Ledger $ledger -Action $Action -ReasonCode $admission.ReasonCode `
            -Discriminates $Discriminates -Phase $Phase -ExitCode $rc -Admitted $true -Note 'executed' | Out-Null
    }
}
exit $rc