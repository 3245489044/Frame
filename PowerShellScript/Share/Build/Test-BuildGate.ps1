<#
.SYNOPSIS
    启动前构建门（构建判定单源）—— 判定「本次启动是否需要编译」。

.DESCRIPTION
    判据（结构事实；全部由 git 产出，不引入第二套指纹体系）：
      A 提交态   : 各仓 HEAD（Main + 逐级子模块 checked-out SHA）与上次成功构建记录一致
      B 工作树态 : 各仓工作树内容标识一致
                   = 已跟踪改动（git diff HEAD --raw 的 blob 哈希）⊕ 构建相关未跟踪文件（git hash-object）
                   判据载体 = 内容哈希，非 mtime
      C 产物态   : 启动链关键产物在位（闭包派生，禁手抄清单）
      C2 代际态  : 消费仓产物仍与**上游当前世代**同代
                   = 消费记录 `consumed-v2` 的 generation vs 上游 `provenance.json` 的 generation
                     （判定唯一实现 = Share\BuildGeneration\BuildGeneration.psm1；载体 = 两处世代标识，非 mtime、非账本自评）
    Skip ⇔ A ∧ B ∧ C ∧ C2；任一不符 ⇒ Build；判据不可得 ⇒ Build（fail-closed）。

    脏工作树例外（2026-11-05 策略 × 2026-11-15 跨代缺陷裁决 A2）：
      脏而 C2 同代 ⇒ Skip（照旧）；
      脏而 C2 跨代 ⇒ **Refuse**（不自动构建，也拒绝启动：fail-closed，禁以混合代运行）。
      两者都不做 ⇒ 引擎按判决表 Remediation 自愈（bootstrap / re-measure）；人工仅可请求重新测量。

    优先级（2026-11-19）：显式重建请求（rebuild.required）/ 构建中断（intent 无 receipt）/
    关键产物缺失 三项先于「脏 ⇒ Skip」判定 —— 它们表达的是「产物不可用」，若被脏策略吞成 Skip，
    会永远以旧产物启动且无法自愈（脏不会自行消失）。

    语义（消除旧实现的两极）：工作区脏既不是「跳过」的理由，也不是「永远重编」的理由 ——
    脏而内容未再变（上次已构建过这份内容）⇒ Skip；脏且内容变了 ⇒ Build。
    只改 Docs/crash 等非构建文件不进入 B 判据（Test-BuildRelevantPath 过滤）。

    账本：<RepoRoot>\BuildOutput\.build-gate\receipt.json（schema=build-receipt-v1）。
          两阶段写点：-BeginIntent 写 intent.json、-CompleteReceipt 写 receipt.json；-UpdateStamp 为兼容轨迹。
          旧 last-built.json 只读兼容一版（写侧不产）。
          计划层（PlanRun）与 Build-Effective 均经这些入口落账，基础判定不读账本。

    退出码：0 = 需要编译 / 10 = 跳过（新鲜）/ 12 = 拒绝启动（跨代且脏，fail-closed）/ 2 = 前置失败（路径/模块缺失）
    用法：
      Test-BuildGate.ps1                → 判定（0/10）
      Test-BuildGate.ps1 -Json          → 判定 + 证据（stdout 仅 JSON）
      Test-BuildGate.ps1 -UpdateStamp   → 记录当前状态为「已构建」
      Test-BuildGate.ps1 -Invalidate    → 清除账本（强制下次编译）
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = '',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$UpdateStamp,
    # 两阶段账本：BeginIntent（构建前，写 intent.json）/ CompleteReceipt（构建成功后，写 receipt.json）
    [switch]$BeginIntent,
    [switch]$CompleteReceipt,
    [switch]$Invalidate,
    [switch]$Json,
    # 决策单源（B1）：判定同时落盘 build-decision-v2（BuildOutput\.build-gate\decision.json）。
    # 一次启动只允许一次判定写入；计划层只读该账，禁自行重跑判定/重算 git。
    [switch]$Decide,
    # 意图登记复用面（B1）：-BeginIntent 时若给出决策账路径，则直接复用其 repos（不再扫描 git）。
    [string]$ReposFile = '',
    # 账本来源：built=构建成功后记账（唯一合法凭证）；adopted=无账本时登记基线（不声明已构建）
    [ValidateSet('built', 'adopted')]
    [string]$Origin = 'built',
    # 未跟踪文件纳入 B 判据的上限；超限 ⇒ 判据不可得 ⇒ Build（fail-closed，避免全树哈希）
    [int]$UntrackedHashCap = 200,
    # C2 判定域（启动装载面）：空 = 全仓（兼容）；非空 = 只判这些 provenance 消费作用域。
    # 域必须由声明面推导（Share\Launch\LaunchLoadFace.psm1），禁调用方手抄；
    # 作用域不可解析 ⇒ Refuse（判据不可得），禁静默按空集判绿。
    [AllowEmptyCollection()][string[]]$ConsumerScope = @()
)

$ErrorActionPreference = 'Stop'

$script:JsonOnly = [bool]$Json

function Write-Gate {
    param([string]$Text, [string]$Color = 'Gray')
    if ($script:JsonOnly) { return }
    Write-Host "[BUILD-GATE] $Text" -ForegroundColor $Color
}

function Write-Detail {
    param([string]$Text, [string]$Color = 'DarkGray')
    if ($script:JsonOnly) { return }
    Write-Host $Text -ForegroundColor $Color
}

$coreModule = Join-Path $PSScriptRoot '..\..\Modules\Core\ReadProjectConfig.ps1'
if (-not (Test-Path -LiteralPath $coreModule)) {
    Write-Gate ("缺少框架路径模块：{0}" -f $coreModule) 'Red'
    exit 2
}
. $coreModule

# 来源代际判据（唯一实现 = Share\BuildGeneration\BuildGeneration.psm1；本件只读两份记录，不重算摘要）
# 导入单入口（D-04）：本件会被 Register-BuildGateIntent/Receipt **同进程**调用，`-Force` 会重载内核并
# 顶掉调用方（如 PlanSnapshot）已引用的实例 ⇒ 后续 kernel 调用 CommandNotFound（E-05/D-08 复发）。
$provenanceModule = Join-Path $PSScriptRoot '..\BuildGeneration\BuildGeneration.psm1'
if (-not (Test-Path -LiteralPath $provenanceModule)) {
    Write-Gate ("缺少代际判据内核：{0}" -f $provenanceModule) 'Red'
    exit 2
}
. (Join-Path $PSScriptRoot '..\BuildGeneration\Bootstrap.ps1')
[void](Initialize-BuildGeneration -Path $provenanceModule)

# reason 词表单源（BuildGeneration\Plan\BuildReason.psd1）：本件禁写 reason 字面量。
$impactModule = Join-Path $PSScriptRoot '..\BuildGeneration\Plan\BuildImpact.psm1'
if (-not (Test-Path -LiteralPath $impactModule)) {
    Write-Gate ("缺少 reason 词表实现：{0}" -f $impactModule) 'Red'
    exit 2
}
Import-Module $impactModule -Force -Global -DisableNameChecking

if ([string]::IsNullOrWhiteSpace($RepoRoot)) { $RepoRoot = Get-ProjectRoot }
if (-not (Test-Path -LiteralPath $RepoRoot)) {
    Write-Gate ("仓库根不存在：{0}" -f $RepoRoot) 'Red'
    exit 2
}
$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path

$stampDir = Join-Path $RepoRoot 'BuildOutput\.build-gate'
$intentFile = Join-Path $stampDir 'intent.json'
$receiptFile = Join-Path $stampDir 'receipt.json'
$acceptanceFile = Join-Path $stampDir 'acceptance.json'
$rebuildFlag = Join-Path $stampDir 'rebuild.required'
$legacyStampFile = Join-Path $stampDir 'last-built.json'   # 只读兼容一版（写侧只写 receipt.json）
$receiptSchema = 'build-receipt-v1'
$intentSchema = 'build-intent-v1'
$provenanceDeclarations = Join-Path $RepoRoot 'Projects\BuildFramework\Graph\props\ProvenanceSets.props'
$scopeFileName = 'scope.json'

# 作用域事实（回执可归因，I5）：写者 = 构建入口（Build-Effective / PlanRun）；缺件 ⇒ ⊥（不判定）。
function Get-GateScope {
    $scopeFile = Join-Path $stampDir $scopeFileName
    if (-not (Test-Path -LiteralPath $scopeFile -PathType Leaf)) { return $null }
    try { return (Get-Content -LiteralPath $scopeFile -Raw -Encoding UTF8 | ConvertFrom-Json) }
    catch { return $null }
}

function Write-GateIntent {
    <#
    .SYNOPSIS
        写构建意图（唯一写点）：repos 由调用方给出（判定件自身扫描，或决策账单复用）。
    #>
    param(
        [AllowNull()]$Repos,
        [AllowEmptyCollection()][string[]]$Unresolved = @(),
        [ValidateSet('scan', 'decision')][string]$Source = 'scan'
    )
    if (@($Unresolved).Count -gt 0) {
        Write-Gate ("判据不可得，未登记构建意图：{0}" -f (($Unresolved | Select-Object -First 3) -join '; ')) 'Yellow'
        return $false
    }
    New-Item -ItemType Directory -Path $stampDir -Force | Out-Null
    $buildId = New-ProvenanceBuildId
    $payload = [ordered]@{
        schema                 = $intentSchema
        buildId                = $buildId
        configuration          = $Configuration
        startedAt              = (Get-Date).ToString('o')
        pid                    = $PID
        repoRoot               = $RepoRoot
        provenanceDeclarations = Get-ProvenanceRelativePath -BasePath $RepoRoot -FullPath $provenanceDeclarations
        # 作用域事实（为什么编这些工程）：由构建入口在 intent 前写入 scope.json。
        scope                  = Get-GateScope
        repos                  = $Repos
        reposSource            = $Source
    }
    $payload | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $intentFile -Encoding UTF8
    Write-Gate ("已登记构建意图（buildId={0}）" -f $buildId) 'DarkGray'
    return $true
}

# 意图登记复用决策账（B1）：一次启动的全量 git 扫描只发生在 S3 判定；
# 决策账在场时 intent 直接复用其 repos（同一时刻的同一事实），不再起第二遍扫描。
# 放在 git 可用性检查之前：复用路径不依赖 git。
if ($BeginIntent -and -not [string]::IsNullOrWhiteSpace($ReposFile)) {
    $reposDoc = $null
    if (Test-Path -LiteralPath $ReposFile -PathType Leaf) {
        try { $reposDoc = Get-Content -LiteralPath $ReposFile -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $reposDoc = $null }
    }
    if ($null -eq $reposDoc -or $null -eq $reposDoc.PSObject.Properties['repos'] -or $null -eq $reposDoc.repos) {
        Write-Gate ("决策账不可解析：{0}（未登记构建意图；禁在本件重算 git 掩盖）" -f $ReposFile) 'Yellow'
        exit 1
    }
    $earlyUnresolved = [System.Collections.Generic.List[string]]::new()
    foreach ($p in @($reposDoc.repos.PSObject.Properties)) {
        foreach ($u in @($p.Value.unresolved)) {
            if (-not [string]::IsNullOrWhiteSpace([string]$u)) { $earlyUnresolved.Add(('{0}:{1}' -f $p.Name, $u)) }
        }
    }
    if (Write-GateIntent -Repos $reposDoc.repos -Unresolved @($earlyUnresolved) -Source 'decision') { exit 0 }
    exit 1
}

if ($Invalidate) {
    # ⊥ 表达为「显式重建请求」，不再删判据（删账本 = 清判据 ⇒ 可绕过）。
    New-Item -ItemType Directory -Path $stampDir -Force | Out-Null
    $reason = 'manual-invalidate'
    Set-Content -LiteralPath $rebuildFlag -Value $reason -Encoding UTF8
    Write-Gate ('已登记重建请求（{0}；下次启动判 Build，判据不丢）' -f $reason) 'DarkGray'
    exit 0
}

$gitCommand = Get-Command -Name 'git' -ErrorAction SilentlyContinue
if ($null -eq $gitCommand -or [string]::IsNullOrWhiteSpace($gitCommand.Source)) {
    # 判据不可得 ⇒ Refuse（exit 12）。禁以「按需要编译/全量构建」掩盖判据缺口（用户裁决 2026-11-17）。
    $reason = New-BuildReasonText -Name JudgeUnavailable -Detail 'git'
    Write-Gate '判据不可得：未找到 git（禁回退全量构建）' 'Red'
    if ($Json) { (@{ decision = 'Refuse'; reasonCode = $reason; evidence = @{} } | ConvertTo-Json -Depth 6 -Compress) }
    exit 12
}
$gitExe = $gitCommand.Source

function Invoke-GitText {
    param(
        [string]$RepoPath,
        [string[]]$GitArgs,
        [switch]$AllowFail
    )

    # git 的 warning（如 core.autocrlf 的 LF/CRLF 提示）走 stderr；PS 5.1 在 EAP=Stop 下会把
    # 原生命令的 stderr 升级成终止错误，导致「git 成功但门禁炸」而不是「判据不可得」。
    $eap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $out = & $gitExe -c core.quotepath=false -C $RepoPath @GitArgs 2>$null }
    finally { $ErrorActionPreference = $eap }
    if ($LASTEXITCODE -ne 0 -and -not $AllowFail) {
        throw ("git {0} 失败（exit {1}，repo={2}）" -f ($GitArgs -join ' '), $LASTEXITCODE, $RepoPath)
    }
    return @($out)
}

function Get-Sha256Hex {
    param([string]$Text)
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text)
    return [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
}

# ---- 构建相关性（哪些改动算「代码变更」；判据载体 = 路径结构事实）----
function Get-GitContentHashMap {
    <#
    .SYNOPSIS
        批量工作树内容哈希（git hash-object 分批调用：一批一进程，失败批逐件回退）。
    .OUTPUTS
        hashtable：路径（原样）→ blob 哈希；不可哈希的路径不出现在结果里（调用方据此记 unresolved）。
    #>
    param(
        [string]$RepoPath,
        [AllowEmptyCollection()][string[]]$Paths = @()
    )

    $map = @{}
    if ($null -eq $Paths -or $Paths.Count -eq 0) { return $map }
    # -- 之后按字面路径解析；64 条/批，兼顾命令行长度与进程数。
    $chunk = 64
    for ($i = 0; $i -lt $Paths.Count; $i += $chunk) {
        $slice = @($Paths[$i..([Math]::Min($i + $chunk - 1, $Paths.Count - 1))])
        $out = @(Invoke-GitText -RepoPath $RepoPath -GitArgs (@('hash-object', '--') + $slice) -AllowFail)
        if ($LASTEXITCODE -eq 0 -and $out.Count -eq $slice.Count) {
            for ($j = 0; $j -lt $slice.Count; $j++) { $map[$slice[$j]] = ([string]$out[$j]).Trim() }
            continue
        }
        foreach ($p in $slice) {
            $one = @(Invoke-GitText -RepoPath $RepoPath -GitArgs @('hash-object', '--', $p) -AllowFail)
            if ($LASTEXITCODE -eq 0 -and $one.Count -gt 0) { $map[$p] = ([string]$one[0]).Trim() }
        }
    }
    return $map
}

function Test-BuildRelevantPath {
    param(
        [string]$Path,
        [switch]$MainRepo,
        # 主仓 gitlink 路径集合（= submodule status 的路径；$null = 不剔除子模块条目）
        [AllowNull()][object]$GitlinkSet = $null
    )

    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    $normalized = $Path.Replace('/', '\')

    # 构建产物/临时目录不属于「代码修改在途」
    if ($normalized -match '(^|\\)(BuildOutput|obj|bin|Temp|\.vs|\.vscode)(\\|$)') { return $false }
    if ($normalized -match '^(Docs|doc)(\\|$)') { return $false }

    if ($MainRepo) {
        if ($null -ne $GitlinkSet -and $GitlinkSet.Contains($normalized)) { return $false }   # 子模块条目由逐仓检查覆盖
        if ($normalized -match '^(Frame|Projects)(\\|$)') { return $true }
        if ($normalized -match '^(Directory\.Build\.(props|targets)|Directory\.Packages\.props|global\.json|NuGet\.config|\.gitmodules)$') { return $true }
        return $false
    }

    # 子模块内部：除 Docs/产物外的改动都视为构建相关
    return $true
}

function Get-SubmodulePaths {
    $lines = @(Invoke-GitText -RepoPath $RepoRoot -GitArgs @('submodule', 'status', '--recursive') -AllowFail)
    $paths = foreach ($line in $lines) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        if ($line -match '^(?<flag>[ +\-U])(?<sha>[0-9a-fA-F]{7,40})\s+(?<path>\S+)') { $Matches['path'] }
    }
    return @($paths)
}

# 单仓状态：head（提交态）+ worktreeId（工作树内容态）+ 可见化明细
function Get-RepoState {
    param(
        [string]$RelPath = '',
        # 主仓 gitlink 路径集合（由调用方按 submodule status 一次给出；禁在本函数内为每个路径起 git 进程）
        [AllowNull()][object]$GitlinkSet = $null
    )

    $isMain = [string]::IsNullOrWhiteSpace($RelPath)
    $repoPath = if ($isMain) { $RepoRoot } else { Join-Path $RepoRoot $RelPath }

    $head = ''
    $headOut = @(Invoke-GitText -RepoPath $repoPath -GitArgs @('rev-parse', 'HEAD') -AllowFail)
    if ($LASTEXITCODE -eq 0 -and $headOut.Count -gt 0) { $head = ([string]$headOut[0]).Trim().ToLowerInvariant() }
    if ([string]::IsNullOrWhiteSpace($head)) {
        return [pscustomobject]@{
            Path = $RelPath; Head = ''; WorktreeId = ''; Unborn = $true
            Changed = @(); Unresolved = @('unborn-or-unreadable')
        }
    }

    $entries = [System.Collections.Generic.List[string]]::new()
    $changed = [System.Collections.Generic.List[string]]::new()
    $unresolved = [System.Collections.Generic.List[string]]::new()

    # 已跟踪改动：git status（路径+状态）取改动面；内容判据统一用 git hash-object（工作树内容哈希）
    #   不用 `git diff --raw` 的目标 oid：工作树侧 oid 恒为 0000…，路径不变时内容变化不可见。
    $statusLines = @(Invoke-GitText -RepoPath $repoPath -GitArgs @('-c', 'core.quotepath=false', 'status', '--porcelain=v1', '--untracked-files=no') -AllowFail)
    if ($LASTEXITCODE -ne 0) { $unresolved.Add('status-unreadable') }
    $trackedCandidates = [System.Collections.Generic.List[object]]::new()
    foreach ($line in $statusLines) {
        if ([string]::IsNullOrWhiteSpace($line) -or $line.Length -lt 4) { continue }
        $status = $line.Substring(0, 2)
        if ($status -eq '??') { continue }   # 未跟踪由 ls-files -o 统一处理
        $p = $line.Substring(3)
        if ($p -match ' -> ') { $p = ($p -split ' -> ')[-1] }
        $trackedCandidates.Add([pscustomobject]@{ Path = $p; Status = $status })
    }

    # 未跟踪候选（ls-files -o）先取全部，再统一做相关性过滤。
    $untracked = @(Invoke-GitText -RepoPath $repoPath -GitArgs @('ls-files', '-o', '--exclude-standard') -AllowFail)

    $trackedRelevant = [System.Collections.Generic.List[object]]::new()
    foreach ($c in $trackedCandidates) {
        if (-not (Test-BuildRelevantPath -Path ([string]$c.Path) -MainRepo:$isMain -GitlinkSet $GitlinkSet)) { continue }
        $trackedRelevant.Add($c)
    }
    $relevantUntracked = @($untracked | Where-Object { $_ -and (Test-BuildRelevantPath -Path $_ -MainRepo:$isMain -GitlinkSet $GitlinkSet) })

    # 内容哈希批量取（一批一进程）：删除项用固定哨兵，不参与哈希。
    $untrackedOverCap = ($relevantUntracked.Count -gt $UntrackedHashCap)
    $hashCandidates = [System.Collections.Generic.List[string]]::new()
    foreach ($c in $trackedRelevant) { if ([string]$c.Status -notmatch 'D') { $hashCandidates.Add([string]$c.Path) } }
    if (-not $untrackedOverCap) { foreach ($p in $relevantUntracked) { $hashCandidates.Add([string]$p) } }
    $hashMap = if ($hashCandidates.Count -gt 0) {
        Get-GitContentHashMap -RepoPath $repoPath -Paths @($hashCandidates)
    }
    else { @{} }

    foreach ($c in $trackedRelevant) {
        $p = [string]$c.Path
        $status = [string]$c.Status
        if ($status -match 'D') {
            # 工作树删除：内容判据为固定哨兵（无需哈希不存在的文件）
            $entries.Add(('{0}|{1}|deleted' -f $p, $status.Trim()))
            $changed.Add($p)
            continue
        }
        if (-not $hashMap.ContainsKey($p)) { $unresolved.Add(('tracked-unhashable:{0}' -f $p)); continue }
        $entries.Add(('{0}|{1}|{2}' -f $p, $status.Trim(), [string]$hashMap[$p]))
        $changed.Add($p)
    }

    # 构建相关未跟踪文件：内容哈希（git hash-object，不写对象库）
    if ($untrackedOverCap) {
        $unresolved.Add(('untracked-over-cap:{0}>{1}' -f $relevantUntracked.Count, $UntrackedHashCap))
    }
    else {
        foreach ($p in $relevantUntracked) {
            if (-not $hashMap.ContainsKey([string]$p)) { $unresolved.Add(('untracked-unhashable:{0}' -f $p)); continue }
            $entries.Add(('{0}|U|{1}' -f $p, [string]$hashMap[$p]))
            $changed.Add($p)
        }
    }

    # 三态：unresolved ⇒ ''（判据不可得，禁与「干净」混同）；无条目 ⇒ 'clean'（固定哨兵，非空串哈希）
    $worktreeId = if ($unresolved.Count -gt 0) { '' }
                  elseif ($entries.Count -eq 0) { 'clean' }
                  else { Get-Sha256Hex -Text ((@($entries) | Sort-Object) -join "`n") }

    return [pscustomobject]@{
        Path = $RelPath; Head = $head; WorktreeId = $worktreeId; Unborn = $false
        Changed = @($changed); Unresolved = @($unresolved)
    }
}

# 关键产物 = 启动链自身两件 + 装配闭包（声明派生；单一实现 = Share\AssemblyClosure\AssemblyClosure.psm1）
function Test-KeyArtifacts {
    $required = [System.Collections.Generic.List[string]]::new()
    $required.Add((Join-Path $RepoRoot "Projects\FileDriven\BuildOutput\$Configuration\FileDriven.Launcher.exe"))
    $required.Add((Join-Path $RepoRoot "Frame\CsharpPrj\BuildOutput\$Configuration\BasicMethod.dll"))

    $closureModule = Join-Path $RepoRoot 'Frame\PowerShellScript\Share\AssemblyClosure\AssemblyClosure.psm1'
    if (Test-Path -LiteralPath $closureModule) {
        Import-Module $closureModule -Force -DisableNameChecking
        foreach ($s in @(Get-AssemblyClosureStates -RepoRoot $RepoRoot -Configuration $Configuration)) {
            if (-not $s.Required) { continue }
            foreach ($m in @($s.Missing)) {
                if ($m -like 'manifest:*') { $required.Add((Join-Path $s.Root $m.Substring('manifest:'.Length))) }
                elseif ($m -like 'entry:*') { $required.Add((Join-Path $s.Root $m.Substring('entry:'.Length))) }
                elseif ($m -like 'root:*') { $required.Add($s.Root) }
            }
        }
    }
    else {
        # 闭包实现缺失 ⇒ 判据不可得，按缺失处理（禁静默降级为「两件都在」）
        $required.Add('assembly-closure-module-missing')
    }

    return @($required | Where-Object { -not (Test-Path -LiteralPath $_) } | Select-Object -Unique)
}

# ---- 决策层边界（B1/B8）：本件只回答「是否构建」，「改哪些」由计划层单点装配 ----
# 判据载体 = decision.repos（当前逐仓事实）；基线状态与文件→工程归属唯一实现 =
# Projects\BuildFramework\Scope\BuildInputFacts / BuildScopeDecision（本件不再重算 changedFiles）。

# ---- 汇总当前 git 态（Main + 逐级子模块；逐仓判定，子模块内部脏主仓看不见）----
# gitlink 路径集合 = 子模块路径（同一次 submodule status 的事实，不另起 git 进程；
# 旧实现对每个改动路径起一个 ls-files，改动多时进程创建成为 S3 的主要耗时）。
$subPaths = @(Get-SubmodulePaths)
$gitlinkSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($s in $subPaths) {
    if (-not [string]::IsNullOrWhiteSpace([string]$s)) { [void]$gitlinkSet.Add(([string]$s).Replace('/', '\')) }
}
$stateRows = [System.Collections.Generic.List[object]]::new()
$stateRows.Add((Get-RepoState '' -GitlinkSet $gitlinkSet))
foreach ($sub in $subPaths) { $stateRows.Add((Get-RepoState $sub)) }

$evidence = [ordered]@{}
$unresolvedAll = [System.Collections.Generic.List[string]]::new()
foreach ($s in $stateRows) {
    $key = if ([string]::IsNullOrWhiteSpace($s.Path)) { '.' } else { $s.Path }
    $evidence[$key] = [ordered]@{
        head       = $s.Head
        worktreeId = $s.WorktreeId
        changed    = @($s.Changed)
        unresolved = @($s.Unresolved)
    }
    foreach ($u in @($s.Unresolved)) { $unresolvedAll.Add(('{0}:{1}' -f $key, $u)) }
}

function Format-Short {
    param([string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return '(none)' }
    return $Value.Substring(0, [Math]::Min(12, $Value.Length))
}

function Get-ProvenanceReceiptSummary {
    $summary = [ordered]@{
        producers   = [ordered]@{}
        consumers   = [ordered]@{ total = 0; stale = 0; unrecorded = 0 }
    }
    if (-not (Test-Path -LiteralPath $provenanceDeclarations)) { return $summary }
    $align = Test-ProvenanceConsumerAlignment -DeclarationsPath $provenanceDeclarations -RepoRoot $RepoRoot -Configuration $Configuration
    foreach ($key in @($align.Producers.Keys)) {
        $p = $align.Producers[$key]
        $record = $p.Record
        $summary.producers[$key] = [ordered]@{
            recordPath   = if ($record) { Get-ProvenanceRelativePath -BasePath $RepoRoot -FullPath $p.RecordPath } else { '' }
            generation   = [string]$p.Generation
            recordState  = [string]$p.ReadState
            buildId      = if ($record) { [string]$record.buildId } else { '' }
        }
    }
    $rows = @($align.Rows)
    $summary.consumers.total = $rows.Count
    $summary.consumers.stale = @($rows | Where-Object { $_.State -eq 'Stale' }).Count
    $summary.consumers.unrecorded = @($rows | Where-Object { $_.State -eq 'Unrecorded' }).Count
    return $summary
}

# ---- 两阶段账本：构建前意图（intent）/ 构建后回执（receipt）----
#   记录的是「被构建的输入」与「构建凭据」，不是「记账那一刻」；
#   receipt.buildId 必须引用既有 intent（INV-P4），否则只能登记 adopted。
if ($BeginIntent) {
    if (Write-GateIntent -Repos $evidence -Unresolved @($unresolvedAll) -Source 'scan') { exit 0 }
    exit 1
}

if ($CompleteReceipt -or $UpdateStamp) {
    if ($unresolvedAll.Count -gt 0) {
        Write-Gate ("判据不可得，未记录构建回执：{0}" -f (($unresolvedAll | Select-Object -First 3) -join '; ')) 'Yellow'
        exit 1
    }
    $intent = $null
    if (Test-Path -LiteralPath $intentFile) {
        try { $intent = Get-Content -LiteralPath $intentFile -Raw | ConvertFrom-Json } catch { $intent = $null }
    }
    # 验收账（写者 = 计划层 Write-BuildPlanAcceptance）：回执带上它，启动门据此拒绝「同一 head 上的验收红」重建。
    $acceptanceDoc = $null
    if (Test-Path -LiteralPath $acceptanceFile) {
        try { $acceptanceDoc = Get-Content -LiteralPath $acceptanceFile -Raw | ConvertFrom-Json } catch { $acceptanceDoc = $null }
    }
    $buildId = if ($null -ne $intent) { [string]$intent.buildId } else { '' }
    $effectiveOrigin = $Origin
    if ($effectiveOrigin -eq 'built' -and [string]::IsNullOrWhiteSpace($buildId)) {
        $effectiveOrigin = 'adopted'
        Write-Gate '无构建意图（intent）⇒ 只能登记 adopted（禁自述 built，INV-P4）' 'Yellow'
    }
    if ([string]::IsNullOrWhiteSpace($buildId)) { $buildId = New-ProvenanceBuildId }

    New-Item -ItemType Directory -Path $stampDir -Force | Out-Null
    # 作用域摘要（I5）：intent 记录「为何编」→ receipt 携带 scope + scopeDigest（可复算）。
    $scopeDoc = $null
    if ($null -ne $intent -and $null -ne $intent.PSObject.Properties['scope']) { $scopeDoc = $intent.scope }
    if ($null -eq $scopeDoc) { $scopeDoc = Get-GateScope }
    $scopeDigest = if ($null -ne $scopeDoc) { Get-Sha256Hex -Text ($scopeDoc | ConvertTo-Json -Depth 8 -Compress) } else { '' }
    # 源漂移（P0-1）：构建输入快照（intent.repos，写于构建前）≠ 记账快照（$evidence，写于构建后）
    #   ⇒ 产物不是一次同代构建的结果。判据载体 = 同一 buildId 的两份账，禁读进程叙述。
    #   只对「声明已构建」（built）生效：adopted 不声明构建，不参与漂移判定。
    $drift = [System.Collections.Generic.List[string]]::new()
    $sourceDrift = $false
    if ($effectiveOrigin -eq 'built' -and $null -ne $intent -and $null -ne $intent.repos) {
        foreach ($key in @($evidence.Keys)) {
            $cur = $evidence[$key]
            $old = $null
            $prop = @($intent.repos.PSObject.Properties | Where-Object { $_.Name -eq $key })
            if ($prop.Count -gt 0) { $old = $prop[0].Value }
            if ($null -eq $old) { $drift.Add(('repo-unknown:{0}' -f $key)); continue }
            if ([string]$old.head -ne [string]$cur.head) { $drift.Add(('commit-changed:{0}' -f $key)); continue }
            if ([string]$old.worktreeId -ne [string]$cur.worktreeId) { $drift.Add(('worktree-changed:{0}' -f $key)) }
        }
        $sourceDrift = $drift.Count -gt 0
    }
    $payload = [ordered]@{
        schema        = $receiptSchema
        buildId       = $buildId
        origin        = $effectiveOrigin
        configuration = $Configuration
        builtAt       = (Get-Date).ToString('o')
        repoRoot      = $RepoRoot
        intent        = if ($null -ne $intent) { 'intent.json' } else { '' }
        scope         = $scopeDoc
        scopeDigest   = $scopeDigest
        provenance    = Get-ProvenanceReceiptSummary
        repos         = $evidence
        sourceDrift   = $sourceDrift
        drift         = @($drift)
        acceptance    = $acceptanceDoc
    }
    $payload | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $receiptFile -Encoding UTF8
    if (Test-Path -LiteralPath $rebuildFlag) { Remove-Item -LiteralPath $rebuildFlag -Force -ErrorAction SilentlyContinue }
    Write-Gate ("已记录构建回执（buildId={0} origin={1}；{2} 仓）" -f $buildId, $effectiveOrigin, $evidence.Keys.Count) 'DarkGray'
    if ($sourceDrift) {
        Write-Gate ("源漂移：构建期间输入发生变化（{0}）⇒ 回执标记 source-drift，下次判定不按 fresh 放行" -f (@($drift) -join ', ')) 'Red'
    }
    exit 0
}

# ---- 判定：A 提交态 ∧ B 工作树态 ∧ C 产物态 ⇒ Skip；任一不符 ⇒ Build（fail-closed）----
#   策略例外（用户裁决 2026-11-05）：工作树**有构建相关改动** ⇒ 一律不自动编译（Skip + 可见化）。
#   理由：脏工作区自动编译会写共享面/产代，且"改动未定稿"不应触发全量构建；
#         显式构建由 --fast / --full 提供（执行体 ForceBuild 覆盖本判定，禁在本件另设开关）。
#   优先级（2026-11-19）：重建请求 / 构建中断 / 产物缺失先于脏策略（否则永远 Skip 且无法自愈）。
$decision = 'Build'
$reason = ''
$missing = @(Test-KeyArtifacts)
$dirtyRepos = @($evidence.Keys | Where-Object { @($evidence[$_].changed).Count -gt 0 })

# 账本只解析一次（判定 + 证据共用同一快照）：receipt 优先，legacy last-built 只读一版。
$ledger = $null
$ledgerLegacy = $false
if (Test-Path -LiteralPath $receiptFile) {
    try { $ledger = Get-Content -LiteralPath $receiptFile -Raw | ConvertFrom-Json } catch { $ledger = $null }
}
if ($null -eq $ledger -and (Test-Path -LiteralPath $legacyStampFile)) {
    try { $ledger = Get-Content -LiteralPath $legacyStampFile -Raw | ConvertFrom-Json; $ledgerLegacy = $true } catch { $ledger = $null }
}
$hasIntent = Test-Path -LiteralPath $intentFile
$intentDoc = $null
if ($hasIntent) { try { $intentDoc = Get-Content -LiteralPath $intentFile -Raw | ConvertFrom-Json } catch { $intentDoc = $null } }
$receiptMatchesIntent = ($null -ne $ledger -and $null -ne $intentDoc -and [string]$ledger.buildId -eq [string]$intentDoc.buildId)

# 验收账（同一 head 上红 ⇒ 拒绝重建）：判据 = acceptance.heads 与当前 head 全等。
# 为什么需要：构建已成功、只是验收红时，重建不会改变结论（同输入 ⇒ 同结果），只会烧掉一次全量。
$acceptanceDoc = $null
if (Test-Path -LiteralPath $acceptanceFile) {
    try { $acceptanceDoc = Get-Content -LiteralPath $acceptanceFile -Raw | ConvertFrom-Json } catch { $acceptanceDoc = $null }
}
$acceptanceRedAtHead = $false
$acceptanceHeadUnverifiable = $false
if ($null -ne $acceptanceDoc -and [string]$acceptanceDoc.state -eq 'red' -and $null -ne $acceptanceDoc.PSObject.Properties['heads'] -and -not (Test-Path -LiteralPath $rebuildFlag)) {
    $acceptanceRedAtHead = $true
    foreach ($key in @($evidence.Keys)) {
        $cur = [string]$evidence[$key].head
        $prop = @($acceptanceDoc.heads.PSObject.Properties | Where-Object { $_.Name -eq $key })
        $rec = if ($prop.Count -gt 0) { [string]$prop[0].Value } else { '' }
        if ([string]::IsNullOrWhiteSpace($rec)) {
            # 记录缺失 ⇒ 判据不可得（禁当作「非红」放行；fail-closed）。
            $acceptanceRedAtHead = $false
            $acceptanceHeadUnverifiable = $true
            break
        }
        if ($rec -ne $cur) { $acceptanceRedAtHead = $false; break }
    }
}

# C2 代际态：消费记录 ↔ 上游当前记录（唯一实现 = BuildGeneration.psm1；证据不可得 ⇒ Unrecorded）
# 判定域 = 调用方声明的启动装载面（空 = 全仓）。域内的作用域名必须先经声明面校验：
# 未登记的 scope 会让过滤结果恒空（假绿），故按「判据不可得」拒绝，禁沉默。
$scopeUnresolved = [System.Collections.Generic.List[string]]::new()
$consumerRows = @()
if (Test-Path -LiteralPath $provenanceDeclarations) {
    $scopeNames = @($ConsumerScope | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    if ($scopeNames.Count -gt 0) {
        try {
            [xml]$scopeDoc = Get-Content -LiteralPath $provenanceDeclarations -Raw -Encoding UTF8
            $declared = @($scopeDoc.SelectNodes("/Project/ItemGroup[@Label='ProvenanceScopes']/ProvenanceScope") |
                ForEach-Object { [string]$_.GetAttribute('Include') })
            foreach ($s in @($scopeNames)) {
                if (@($declared | Where-Object { [string]::Equals([string]$_, [string]$s, [StringComparison]::OrdinalIgnoreCase) }).Count -eq 0) {
                    $scopeUnresolved.Add([string]$s)
                }
            }
        }
        catch { $scopeUnresolved.Add('declaration-unreadable') }
    }
    if ($scopeUnresolved.Count -eq 0) {
        $alignArgs = @{ DeclarationsPath = $provenanceDeclarations; RepoRoot = $RepoRoot; Configuration = $Configuration }
        if ($scopeNames.Count -gt 0) { $alignArgs['Scope'] = @($scopeNames) }
        $consumerRows = @((Test-ProvenanceConsumerAlignment @alignArgs).Rows)
    }
}
$staleConsumers = @($consumerRows | Where-Object { $_.State -eq 'Stale' })
$unrecordedConsumers = @($consumerRows | Where-Object { $_.State -eq 'Unrecorded' })
$degenerateConsumers = @($consumerRows | Where-Object { $_.State -eq 'Degenerate' })

# reason 主行只承载不同项目：同一程序集可有多条上游/证据行，重复记录数不等于项目数。
# HashSet 仅用于判重；名称列表保留首次出现顺序（禁 Sort-Object 改变日志原有次序）。
$staleProjectNames = [System.Collections.Generic.List[string]]::new()
$staleProjectSeen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($consumer in $staleConsumers) {
    $name = [string]$consumer.Name
    if ($staleProjectSeen.Add($name)) { $staleProjectNames.Add($name) }
}
$changedProjectCount = $staleProjectNames.Count
$staleProjectDetail = $staleProjectNames -join ','
# 仅控制台聚合：JSON 仍逐行保留 staleConsumers 及完整 evidence，不能用分组对象替代原始行。
$staleDisplayGroups = @(Get-BuildConsumerDisplayGroups -Rows $staleConsumers)

if ($unresolvedAll.Count -gt 0) {
    # 工作树判据不可得 ⇒ Refuse：既不能证明「与产物同代」，也不能靠全量构建掩盖（用户裁决 2026-11-17）。
    $decision = 'Refuse'
    $reason = New-BuildReasonText -Name JudgeUnavailable -Detail ('git-state({0})' -f (($unresolvedAll | Select-Object -First 3) -join '; '))
}
elseif ($scopeUnresolved.Count -gt 0) {
    # 判定域声明不可解析 ⇒ Refuse：空过滤会伪装成「无跨代」，属判据不可得。
    $decision = 'Refuse'
    $reason = New-BuildReasonText -Name JudgeUnavailable -Detail ('consumer-scope({0})' -f (($scopeUnresolved | Select-Object -First 3) -join '; '))
}
elseif ($acceptanceHeadUnverifiable) {
    # 有验收账但无逐仓 head 记录 ⇒ 无法证明「同一输入」，按判据不可得拒绝（禁静默 Build）。
    $decision = 'Refuse'
    $reason = New-BuildReasonText -Name JudgeUnavailable -Detail 'acceptance-heads'
}
elseif ($acceptanceRedAtHead) {
    # 构建已完成但验收红（烘焙/收敛/生效面），且输入未变 ⇒ 重建不会改变结论；拒绝并给出原因。
    $decision = 'Refuse'
    $reason = New-BuildReasonText -Name AcceptanceRed -Detail ([string]$acceptanceDoc.reason)
}
elseif ($degenerateConsumers.Count -gt 0) {
    # 判据无区分力（两侧同 provider）⇒ 拒绝出结论（INV-P3），禁静默放行。
    $decision = 'Refuse'
    $reason = New-BuildReasonText -Name ProvenanceDegenerate -Detail (($degenerateConsumers | ForEach-Object { $_.Name }) -join ',')
}
elseif ($staleConsumers.Count -gt 0 -and $dirtyRepos.Count -gt 0) {
    # A2 裁决：脏 ⇒ 不自动编译（2026-11-05 策略）；跨代 ⇒ 拒绝启动（2026-11-15 裁决，禁混合代运行）
    $decision = 'Refuse'
    $reason = (New-BuildReasonText -Name StaleGeneration -Detail $staleProjectDetail) + '|' +
        (New-BuildReasonText -Name WorktreeDirty -Detail ($dirtyRepos -join ','))
}
# 优先级（2026-11-19 修复）：显式重建请求 / 构建中断 / 关键产物缺失必须先于「脏 ⇒ Skip」。
# 三者都表达「产物不可用」：被脏策略吞成 Skip 会永远以旧产物启动，且脏不会自行消失 ⇒ 无法自愈。
elseif (Test-Path -LiteralPath $rebuildFlag) {
    $reason = Get-BuildReasonCode -Name RebuildRequired
}
elseif ($hasIntent -and -not $receiptMatchesIntent) {
    # 有 intent 无匹配 receipt ⇒ 构建中断（可判、确定、无死锁）。
    $reason = Get-BuildReasonCode -Name BuildInterrupted
}
elseif ($missing.Count -gt 0) {
    $reason = Get-BuildReasonCode -Name ArtifactsMissing
}
elseif ($dirtyRepos.Count -gt 0) {
    $decision = 'Skip'
    $reason = New-BuildReasonText -Name WorktreeDirty -Detail ($dirtyRepos -join ',')
}
elseif ($staleConsumers.Count -gt 0) {
    $reason = New-BuildReasonText -Name UpstreamGenerationNewer -Detail $staleProjectDetail
}
# 判定原因优先级（2026-11-30）：记录 ⊥（unrecorded）不再排在账本比对之前。
# 理由：二者都判 Build，但账本差异（commit-changed / source-drift）是可直接行动的事实；
# ⊥ 是记录链的自身缺陷。⊥ 抢在账本前会让日志只显示 provenance-unrecorded，把真实改动面遮蔽掉。
elseif ($null -eq $ledger -and $unrecordedConsumers.Count -gt 0) {
    # ⊥ 按声明 fail-closed（默认 Build；判据不可得 ⇒ 不放行）。
    $reason = New-BuildReasonText -Name ProvenanceUnrecorded -Detail (($unrecordedConsumers | ForEach-Object { $_.Scope } | Select-Object -Unique) -join ',')
}
elseif ($null -eq $ledger) {
    # 无账本 ⇒ 无「变化」可比对：登记基线后放行（禁以「账本缺失」为由强制全量构建）
    $decision = 'Skip'
    $reason = Get-BuildReasonCode -Name Adopted
}
else {
    $expectedSchema = if ($ledgerLegacy) { 'build-gate-v2' } else { $receiptSchema }
    $sourceDriftExpired = $false
    if ([bool]$ledger.sourceDrift) {
        # 回执自述「构建期间源漂移」（P0-1）⇒ 产物 ≠ 同代输入，不得按 fresh 放行。
        # B8（W6）：漂移是「那次构建期间」的一次性事实，不能无限期重放（判定失败 ⇒ 回执永不更新 ⇒
        #   每次启动都重付全额判定）。只按期限收敛、不取消判据：过期后回落到下面的账本差异比较
        #   （真漂移会改变 head/worktreeId ⇒ 仍判 Build；N5 负对照因此成立）。
        $driftAgeSeconds = [int64]-1
        try {
            $builtAt = [datetime]::Parse([string]$ledger.builtAt, [Globalization.CultureInfo]::InvariantCulture,
                [Globalization.DateTimeStyles]::RoundtripKind)
            $driftAgeSeconds = [int64]([DateTime]::UtcNow - $builtAt.ToUniversalTime()).TotalSeconds
        }
        catch { $driftAgeSeconds = [int64]-1 }
        $replayMaxAgeSeconds = 3600
        if ($driftAgeSeconds -ge 0 -and $driftAgeSeconds -gt $replayMaxAgeSeconds) {
            $sourceDriftExpired = $true
            Write-Gate ("上次构建回执的源漂移已过期（age={0}s > {1}s）⇒ 不再作为本次判 Build 的理由；按账本差异判定。如需同代产物请显式 --fast。" -f $driftAgeSeconds, $replayMaxAgeSeconds) 'DarkYellow'
        }
    }
    if ([bool]$ledger.sourceDrift -and -not $sourceDriftExpired) {
        $reason = New-BuildReasonText -Name SourceDrift -Detail (@($ledger.drift) -join ',')
    }
    elseif ([string]$ledger.schema -ne $expectedSchema) {
        $reason = Get-BuildReasonCode -Name StampIncompatible
    }
    elseif ([string]$ledger.configuration -ne $Configuration) {
        $reason = Get-BuildReasonCode -Name ConfigChanged
    }
    else {
        $diffs = [System.Collections.Generic.List[string]]::new()
        foreach ($key in @($evidence.Keys)) {
            $cur = $evidence[$key]
            $old = $null
            if ($null -ne $ledger.repos) {
                $prop = @($ledger.repos.PSObject.Properties | Where-Object { $_.Name -eq $key })
                if ($prop.Count -gt 0) { $old = $prop[0].Value }
            }
            if ($null -eq $old) { $diffs.Add(('repo-unknown:{0}' -f $key)); continue }
            if ([string]$old.head -ne [string]$cur.head) { $diffs.Add(('commit-changed:{0}' -f $key)); continue }
            if ([string]$old.worktreeId -ne [string]$cur.worktreeId) { $diffs.Add(('worktree-changed:{0}' -f $key)) }
        }
        if ($diffs.Count -eq 0) {
            if ($unrecordedConsumers.Count -gt 0) {
                # 账本与当前逐仓一致，但消费记录 ⊥ ⇒ 仍 fail-closed 判 Build；
                # 原因落到记录链本身（此时确实没有可行动的内容差异，不会遮蔽别的事实）。
                $reason = New-BuildReasonText -Name ProvenanceUnrecorded -Detail (($unrecordedConsumers | ForEach-Object { $_.Scope } | Select-Object -Unique) -join ',')
            }
            else { $decision = 'Skip'; $reason = Get-BuildReasonCode -Name Fresh }
        }
        else { $reason = ($diffs -join ',') }
    }
}

# 计数只描述携带 stale 项目清单的 reason；rebuild-required/fresh 等判定不得借用 stale 行数冒充项目数。
$reasonWithProjects = $reason.StartsWith((Get-BuildReasonCode -Name UpstreamGenerationNewer) + ':') -or
    $reason.StartsWith((Get-BuildReasonCode -Name StaleGeneration) + ':')
if (-not $reasonWithProjects) { $changedProjectCount = $null }

# ---- 判定层边界：本件只判「是否构建」，不再计算构建范围 ----
# 作用域（该建哪些工程）唯一实现 = 计划层 Resolve-BuildRunScope → BuildDecision；
# 本件输出 buildTargets 会让同一事实出现第二套实现（见 2026-11-18 判定收敛方案 D1）。

# ---- 决策单源（B1）：一次启动只写一份 build-decision-v2 ----
# planId = 内容寻址（判定 + 原因码 + 逐仓 head/worktreeId）；同输入 ⇒ 同 id（可复算）。
# scope.changedFiles 是 Stage A 的「改了哪些文件」；文件→工程归属仍由计划层单点完成（禁在此算 BuildSet）。
$decisionId = Get-Sha256Hex -Text ((@(
            'build-decision-v2'
            ('configuration=' + $Configuration)
            ('decision=' + $decision)
            ('reason=' + $reason)
        ) + @($evidence.Keys | Sort-Object | ForEach-Object { '{0}={1}/{2}' -f [string]$_, [string]$evidence[$_].head, [string]$evidence[$_].worktreeId })) -join "`n")
# 决策账只回答「是否构建」：改哪些文件/哪些工程由计划层 BuildInputFacts 单点装配（禁第二真值）。
$scopeFiles = @()
$scopeAttribution = 'not-computed'
$decisionDoc = [ordered]@{
    schema              = 'build-decision-v2'
    planId              = $decisionId
    at                  = (Get-Date).ToString('o')
    configuration       = $Configuration
    repoRoot            = $RepoRoot
    decision            = $decision
    reasonCode          = $reason
    artifactsMissing    = @($missing)
    changedProjectCount = $changedProjectCount
    # C2 判定域（空 = 全仓；非空 = 启动装载面）——审计面：同一 reasonCode 可复算判定域。
    consumerScope       = @($ConsumerScope | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    staleConsumers      = @($staleConsumers | ForEach-Object {
            [ordered]@{ name = $_.Name; scope = $_.Scope; state = $_.State; reason = $_.Reason; evidence = @($_.Evidence) }
        })
    unrecorded          = @($unrecordedConsumers | ForEach-Object {
            [ordered]@{ name = $_.Name; scope = $_.Scope; state = $_.State; reason = $_.Reason; missingSide = $_.MissingSide; evidence = @($_.Evidence) }
        })
    degenerate          = @($degenerateConsumers | ForEach-Object { [ordered]@{ name = $_.Name; scope = $_.Scope; state = $_.State } })
    repos               = $evidence
    scope               = [ordered]@{ changedFiles = @($scopeFiles); attribution = $scopeAttribution }
    acceptance          = if ($null -ne $acceptanceDoc) { [ordered]@{ state = [string]$acceptanceDoc.state; reason = [string]$acceptanceDoc.reason; at = [string]$acceptanceDoc.at } } else { $null }
}
$decisionFile = Join-Path $stampDir 'decision.json'
if ($Decide) {
    New-Item -ItemType Directory -Path $stampDir -Force | Out-Null
    $decisionDoc | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $decisionFile -Encoding UTF8
}
if ($Json -or $Decide) {
    $result = [ordered]@{}
    foreach ($k in $decisionDoc.Keys) { $result[$k] = $decisionDoc[$k] }
    $result['receiptFile'] = $receiptFile
    $result['intentFile'] = $intentFile
    $result['acceptanceFile'] = $acceptanceFile
    $result['legacyStampUsed'] = $ledgerLegacy
    Write-Output (($result | ConvertTo-Json -Depth 8 -Compress))
}

$codeJudgeUnavailable = Get-BuildReasonCode -Name JudgeUnavailable
$codeScopeGap = Get-BuildReasonCode -Name ScopeGap
$codeUpstreamNewer = Get-BuildReasonCode -Name UpstreamGenerationNewer
$codeProvenanceUnrecorded = Get-BuildReasonCode -Name ProvenanceUnrecorded
$codeWorktreeDirty = Get-BuildReasonCode -Name WorktreeDirty
$codeAdopted = Get-BuildReasonCode -Name Adopted
$codeRebuildRequired = Get-BuildReasonCode -Name RebuildRequired
$codeBuildInterrupted = Get-BuildReasonCode -Name BuildInterrupted

if ($decision -eq 'Refuse') {
    Write-Gate ("decision=Refuse reason={0}" -f $reason) 'Red'
    if ($reason.StartsWith($codeJudgeUnavailable + ':')) {
        Write-Gate '判据不可得：无法判定「源码 ↔ 产物」是否同代 ⇒ 拒绝出结论，也不回退全量构建。' 'Yellow'
    }
    else {
        Write-Gate '本仓产物与当前上游烘焙产物不同代（跨仓混合代）∧ 工作树有构建相关改动 ⇒ 不自动编译，且拒绝启动。' 'Yellow'
    }
    Write-Detail ("             跨代证据：{0} 行 / {1} 组（同名同域同原因合并；完整明细见 decision.json）" -f $staleConsumers.Count, $staleDisplayGroups.Count) 'DarkGray'
    foreach ($c in @($staleDisplayGroups | Select-Object -First 12)) {
        $countSuffix = if ($c.Records -gt 1) { " ×$($c.Records)" } else { '' }
        Write-Detail ("             跨代仓：{0}（{1}）{2}" -f $c.Name, $c.Reason, $countSuffix) 'DarkRed'
    }
    if ($staleDisplayGroups.Count -gt 12) { Write-Detail ("             … 其余 {0} 组见 decision.json" -f ($staleDisplayGroups.Count - 12)) 'DarkGray' }
    foreach ($e in @($staleConsumers | ForEach-Object { @($_.Evidence) } | Select-Object -First 6)) {
        Write-Detail ("             依据：{0}" -f $e)
    }
    $fastHint = if ($reason.StartsWith($codeJudgeUnavailable + ':')) {
        '先修复判据（git / build-graph.psd1 / ProvenanceSets.props / 工作树状态）再启动；禁用全量构建掩盖判据缺口'
    }
    elseif ($reason.StartsWith($codeScopeGap + ':')) {
        '补齐票据目标或声明面（作用域缺口：{0}）；禁以全量构建掩盖作用域缺口' -f $reason.Substring($codeScopeGap.Length + 1)
    }
    elseif (@($staleConsumers).Count -gt 0) {
        'UI启动.bat --fast（按改动/消费陈旧收敛构建面；作用域由计划层计算）'
    }
    else { 'UI启动.bat --fast（按改动收敛构建面）' }
    Write-Gate ('处置（二选一）：① {0} ② 收敛/暂存工作树改动后再启动' -f $fastHint) 'DarkGray'
    exit 12
}

if ($decision -eq 'Skip') {
    if ($reason -eq $codeAdopted) {
        Write-Gate ("decision=Skip reason={0}（无构建账本：视为与当前产物一致，待登记基线）" -f $codeAdopted) 'Yellow'
        Write-Gate '未验证「源码 ↔ 产物」对齐；要强制重建用 --fast（或 UI启动.bat --fast）' 'DarkGray'
    }
    elseif ($reason.StartsWith($codeWorktreeDirty + ':')) {
        Write-Gate ("decision=Skip reason={0}（工作区有构建相关改动 ⇒ 按策略不自动编译）" -f $reason) 'Yellow'
        if ($null -ne $ledger -and [bool]$ledger.sourceDrift) {
            Write-Gate ("上次构建回执带源漂移（{0}）⇒ 现有产物不代表当前源码；要同代产物须显式构建" -f (@($ledger.drift) -join ', ')) 'DarkRed'
        }
        Write-Gate '显式构建：UI启动.bat --fast（按改动收敛构建面）；只想跑现有产物：直接启动即可' 'DarkGray'
    }
    else {
        Write-Gate ("decision=Skip reason=fresh（{0} 仓：提交态/工作树态/产物均一致）" -f $evidence.Keys.Count) 'Green'
    }
    foreach ($key in @($evidence.Keys)) {
        $row = $evidence[$key]
        $wt = if ([string]::IsNullOrWhiteSpace([string]$row.worktreeId)) { '(clean)' } else { Format-Short ([string]$row.worktreeId) }
        Write-Detail ("             {0,-10} head={1} worktree={2} changed={3}" -f $key, (Format-Short ([string]$row.head)), $wt, @($row.changed).Count)
    }
    exit 10
}

Write-Gate ("decision=Build reason={0}" -f $reason) 'Yellow'
if ($reason.StartsWith($codeUpstreamNewer + ':')) {
    Write-Gate '上游烘焙产物已换代（Frame 侧重建）而本仓产物仍是旧代 ⇒ 重建本仓产物（否则运行期按旧 AssemblyRef 解析 ⇒ TypeLoadException）。' 'DarkGray'
    Write-Detail ("             跨代证据：{0} 行 / {1} 组（完整明细见 decision.json）" -f $staleConsumers.Count, $staleDisplayGroups.Count) 'DarkGray'
    foreach ($c in @($staleDisplayGroups | Select-Object -First 12)) {
        $countSuffix = if ($c.Records -gt 1) { " ×$($c.Records)" } else { '' }
        Write-Detail ("             跨代仓：{0}（{1}）{2}" -f $c.Name, $c.Reason, $countSuffix)
    }
    if ($staleDisplayGroups.Count -gt 12) { Write-Detail ("             … 其余 {0} 组见 decision.json" -f ($staleDisplayGroups.Count - 12)) 'DarkGray' }
}
if ($reason.StartsWith($codeProvenanceUnrecorded + ':')) {
    Write-Gate '消费记录不可得（⊥）⇒ 按声明 fail-closed：先构建以产出记录（禁静默按「新鲜」放行）。' 'Yellow'
    foreach ($c in $unrecordedConsumers) {
        Write-Detail ("             缺记录：{0}（{1}；{2}）" -f $c.Scope, $c.Reason, (@($c.Evidence) -join ' | ')) 'DarkRed'
    }
}
if ($reason -eq $codeRebuildRequired) { Write-Gate '存在显式重建请求（rebuild.required）⇒ 判 Build（判据仍在，未删除）。' 'DarkGray' }
if ($reason -eq $codeBuildInterrupted) { Write-Gate '上次构建有意图（intent）无匹配回执（receipt）⇒ 判 Build（构建中断，可自愈）。' 'DarkGray' }
if ($missing.Count -gt 0) {
    Write-Gate ("关键产物缺失 {0} 项：" -f $missing.Count) 'Yellow'
    foreach ($path in ($missing | Select-Object -First 8)) { Write-Detail ("             {0}" -f $path) }
}
foreach ($key in @($evidence.Keys)) {
    $row = $evidence[$key]
    if (@($row.changed).Count -eq 0) { continue }
    Write-Gate ("{0}：{1} 项构建相关改动" -f $key, @($row.changed).Count) 'DarkGray'
    foreach ($p in (@($row.changed) | Select-Object -First 6)) { Write-Detail ("             {0}" -f $p) }
    if (@($row.changed).Count -gt 6) { Write-Detail '             ...' }
}
exit 0


