<#
.SYNOPSIS
    门禁聚合器 —— 一条命令跑齐 Operation\DSL\Check-*.ps1 并输出 PASS/FAIL 表
.DESCRIPTION
    把「手写 grep 做契约核对」替换为批量门禁检查。
    清单来源 = GateManifests.psd1（纯数据，登记每件的只读验收开关与期望退出码）。
    输出：[PASS|FAIL] <Gate> (ms=<n>) 逐件 + 失败件尾部摘要 + 汇总行。
    退出码：全 PASS 0；任一 FAIL 1。

    注意：不跑写开关（如 -UpdateIndex / -Fix），仅供只读验收。
# @requires Write-Section, Write-Result, Write-Warn
#>
[CmdletBinding()]
param(
    [string[]]$Only = @(),
    # 域级批跑（P3）：按 GateManifests 的 Domain 字段解析集合（单一真源），与 -Only 互斥。
    [string]$Domain = '',
    [string]$Manifest = '',

    # 分层：fast = 只跑读产物类轻量件；full = 只跑全量层；all/‑All = 不裁层。
    # 显式 -Only / -Domain 不受层过滤（与注释一致；见下方选择块）。
    [ValidateSet('fast', 'full', 'all')]
    [string]$Tier = 'fast',

    # 全量入口（等价 -Tier all）：恢复被删除的调用面；不再因层过滤静默裁剪。
    [switch]$All,

    # 只输出选择/覆盖账，不执行门禁（选择逻辑可复算；用于调度层验收）。
    [switch]$DryRun,

    # 并发门禁进程数（0/1 = 串行；>1 = 每门禁独立 pwsh 进程，按上限并发）
    [int]$Parallel = 0,

    # 共享文件索引（R1）：父进程预生成一次，子门禁进程复用；-NoFileIndex 关闭
    [switch]$NoFileIndex,

    # 慢件预算（R5）：-NoTimingGate 诊断期关闭；比例相对 _gate-timing.psd1
    [switch]$NoTimingGate,
    # 效率闸豁免（仅诊断期显式声明）：允许「大批量串行」这一低效路径。
    # 缺省禁止——串行档无耗时基线（_gate-timing.psd1 的 serial 为空）⇒ 慢件预算不可判。
    [switch]$AllowSerialBulk,
    [string]$TimingReport = '',
    # 机读结果（机制 4）：逐门 status/rc/violations[] 落盘，供差集比对（Invoke-Verify / GateViolationDelta）。
    [string]$ResultJson = '',
    [double]$TimingWarnRatio = 1.5,
    [double]$TimingFailRatio = 2.0
)

# 按需加载模块（Tooling\ → DSL\ → Operation\ → PowerShellScript\Modules）
. (Join-Path $PSScriptRoot "..\..\..\Modules\Import-Modules.ps1")

# 门禁运行时（根定位 + 落点派生**单源**，委托 PScriptManager\Framework\DirectoryMap）
Import-Module (Join-Path $PSScriptRoot '..\..\..\Baselines\GateRuntime.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot '..\..\..\Baselines\GateFileIndex.psm1') -Force

$repoRoot = Get-GateRepoRoot -ScriptRoot $PSScriptRoot

# ---- 共享文件索引（R1）：父进程一次 git 索引，子门禁进程经 GATE_FILE_INDEX_CACHE 复用 ----
$script:IndexCacheFile = $null
function Initialize-GateFileIndexCache {
    if ($NoFileIndex) { return }
    $worktrees = [System.Collections.Generic.List[string]]::new()
    $worktrees.Add($repoRoot)
    $gitmodules = Join-Path $repoRoot '.gitmodules'
    if (Test-Path -LiteralPath $gitmodules) {
        foreach ($line in [IO.File]::ReadAllLines($gitmodules)) {
            $m = [regex]::Match($line, '^\s*path\s*=\s*(?<p>.+?)\s*$')
            if ($m.Success) {
                $p = Join-Path $repoRoot ($m.Groups['p'].Value -replace '/', '\')
                if (Test-Path -LiteralPath $p) { $worktrees.Add($p) }
            }
        }
    }
    $path = Join-Path ([IO.Path]::GetTempPath()) ("gate-index-" + [guid]::NewGuid().ToString('N') + ".json")
    try {
        Export-GateFileIndexCache -Worktree @($worktrees) -Path $path
        $script:IndexCacheFile = $path
        $env:GATE_FILE_INDEX_CACHE = $path
    } catch {
        Write-Warn "[R1] 共享文件索引生成失败（各门禁回退自身索引）：$($_.Exception.Message)"
    }
}
function Remove-GateIndexCacheFile {
    Remove-Item Env:GATE_FILE_INDEX_CACHE -ErrorAction SilentlyContinue
    if ($script:IndexCacheFile -and (Test-Path -LiteralPath $script:IndexCacheFile)) {
        Remove-Item -LiteralPath $script:IndexCacheFile -Force -ErrorAction SilentlyContinue
    }
}
Initialize-GateFileIndexCache

# ---- 加载清单（Registry\）----
if (-not $Manifest) {
    $Manifest = Join-Path $PSScriptRoot '..\Registry\GateManifests.psd1'
}
if (-not (Test-Path -LiteralPath $Manifest)) {
    Write-Result "FAIL" "门禁清单文件不存在：$Manifest"
    exit 1
}

# 登记装载单源 = Baselines\GateManifest.psm1（schema 归一 + Gate\Spec 目录重扫）；
#   本件禁写「缺键取默认」分支（聚合器 / 索引 / 守卫三处口径禁分叉）。
Import-Module (Join-Path $PSScriptRoot '..\..\..\Baselines\GateManifest.psm1') -Force -DisableNameChecking
$specRoot = if (Get-Command Get-MappedPath -ErrorAction SilentlyContinue) {
    Join-Path (Get-MappedPath -Key 'CentralTestGate') 'Spec'
} else { '' }
$gates = Import-GateManifest -Path $Manifest -SpecRoot $specRoot

# ---- 确定要运行的门禁 ----
$selectionExplicit = ($Only.Count -gt 0) -or (-not [string]::IsNullOrWhiteSpace($Domain))
if ($Only.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace($Domain)) {
    Write-Result "FAIL" "-Only 与 -Domain 互斥（域解析 = 清单 Domain 字段；定向 = 显式名单）"
    exit 1
}
if ($Only.Count -gt 0) {
    $names = $Only
} elseif (-not [string]::IsNullOrWhiteSpace($Domain)) {
    # 域级批跑（P3）：一次调用覆盖该 Domain 全部门禁（避免「4 个脚本 4 次调用」）。
    $names = @($gates.Keys | Where-Object {
            $spec = $gates[$_]
            $spec.ContainsKey('Domain') -and [string]$spec.Domain -eq $Domain
        } | Sort-Object)
    if ($names.Count -eq 0) {
        Write-Result "FAIL" "域 '$Domain' 无登记门禁（判据无标的，禁假绿）"
        Write-Result "INFO" "可用域：$((@($gates.Keys | ForEach-Object { if ($gates[$_].ContainsKey('Domain')) { [string]$gates[$_].Domain } }) | Sort-Object -Unique) -join ', ')"
        exit 1
    }
} else {
    $names = @($gates.Keys)
}

# ---- 分层：仅对「无显式选择」生效；-Only / -Domain / -All 一律不裁层 ----
# 历史缺陷：-Domain Agent 被当成「无选择」裁到 fast，29 条 full 层门禁静默跳过；
# 且被裁条目从不输出，用户误以为跑了整域。现在显式选择不裁，默认路径输出 skipped 账。
$tierSkipped = @()
if (-not $All -and -not $selectionExplicit -and $Tier -ne 'all') {
    $beforeTier = @($names)
    $names = @($names | Where-Object { $gates[$_].ContainsKey('Tier') -and [string]$gates[$_].Tier -eq $Tier })
    $tierSkipped = @($beforeTier | Where-Object { $names -notcontains $_ })
    if ($names.Count -eq 0) {
        Write-Result "FAIL" "$Tier 层为空（清单无 Tier='$Tier' 件 ⇒ 判据无标的，禁假绿）"
        exit 1
    }
}

# 验证名称有效性
$invalid = $names | Where-Object { -not $gates.ContainsKey($_) }
if ($invalid) {
    Write-Result "FAIL" "未知门禁名称：$($invalid -join ', ')"
    Write-Result "INFO" "可用门禁：$($gates.Keys -join ', ')"
    exit 1
}

# ---- 效率闸（EFF）：低效路径结构性不可达 ----
# 判据载体 = 结构事实（件数 / 并发数 / 名单重复度），不读执行者叙述。
# E1 重复判据：同批同一门禁出现多次 ⇒ 纯重复执行（禁）。
# E2 默认串行：未显式 -Parallel（0）⇒ 按 CPU 自适应（上限 4，与 _gate-timing.psd1 的 parallel4 基线对齐）。
# E3 大批量串行：件数 ≥4 且 parallel≤1 ⇒ 拒绝；串行档无耗时基线，慢件预算不可判（须 -AllowSerialBulk 显式声明诊断意图）。
$dupNames = @($names | Group-Object | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })
if ($dupNames.Count -gt 0) {
    Write-Result "FAIL" "[EFF] 重复判据不可运行（同批同名多次 ⇒ 纯重复执行）：$($dupNames -join ', ')"
    exit 1
}
if ($Parallel -le 0 -and $names.Count -gt 1) {
    $cpu = [Math]::Max(1, [Environment]::ProcessorCount)
    $Parallel = [Math]::Min(4, $cpu)
    Write-Result "INFO" "[EFF] 并发自适应：cpu=$cpu ⇒ parallel=$Parallel（禁默认串行）"
}
if ($Parallel -le 1 -and $names.Count -ge 4 -and -not $AllowSerialBulk) {
    Write-Result "FAIL" ("[EFF] 大批量串行不可运行：件数={0} parallel=1；串行档无耗时基线（_gate-timing.psd1.serial 为空）" -f $names.Count)
    Write-Result "INFO" "替代：省略 -Parallel（自适应并发），或显式 -AllowSerialBulk 声明诊断意图"
    exit 1
}

# ---- 报告模式（Mode=Report）：照常执行，但不计入 executed 覆盖账 ----
$reportOnly = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($n in $names) {
    if ($gates[$n].ContainsKey('Mode') -and [string]$gates[$n].Mode -eq 'Report') { [void]$reportOnly.Add($n) }
}
$tierLabel = if ($All) { 'all' } else { $Tier }

function Write-GateCoverageLedger {
    param([int]$Registered, [int]$Selected, [int]$Executed, [int]$ReportOnly, [int]$Skipped, [int]$Unresolved)
    Write-Result "INFO" ("覆盖账：登记 {0} / 选中 {1} / 执行 {2}（check） / 报告模式 {3}（不计入门禁数） / 分层跳过 {4} / 未解析 {5}" -f `
            $Registered, $Selected, $Executed, $ReportOnly, $Skipped, $Unresolved)
}

if ($DryRun) {
    Write-Section "门禁选择（DryRun，层=$tierLabel，共 $($names.Count) 件）"
    foreach ($n in $names) {
        $mode = if ($reportOnly.Contains($n)) { 'Report' } else { 'Check' }
        Write-Result "INFO" "$n  [Tier=$($gates[$n].Tier) / Mode=$mode / Domain=$($gates[$n].Domain)]"
    }
    Write-GateCoverageLedger -Registered $gates.Count -Selected $names.Count `
        -Executed ($names.Count - $reportOnly.Count) -ReportOnly $reportOnly.Count `
        -Skipped $tierSkipped.Count -Unresolved 0
    Remove-GateIndexCacheFile
    exit 0
}

Write-Section "门禁检查（共 $($names.Count) 件，层=$tierLabel，并发=$Parallel）"

# ---- 并发执行器（门禁均为只读件；每件独立 pwsh 进程，避免 runspace 的 exit 语义歧义）----
function Get-GateExecutionStatus {
    param([string]$Name, [int]$ExitCode, [int]$Expect, [bool]$IsReport)
    # 唯一裁决：Report 只报告；Check/Enforce 必须精确满足 Expect（负对照门常 Expect=1）。
    if ($IsReport) { return 'REPORT' }
    if ($ExitCode -ne $Expect) { return 'FAIL' }
    return 'PASS'
}

function ConvertTo-GateArgString {
    param([hashtable]$SpecArgs)
    $parts = @()
    if ($null -eq $SpecArgs) { return '' }
    foreach ($k in $SpecArgs.Keys) {
        $v = $SpecArgs[$k]
        if ($v -is [bool]) { if ($v) { $parts += "-$k" } }
        elseif ($v -is [System.Management.Automation.SwitchParameter]) { if ($v.IsPresent) { $parts += "-$k" } }
        elseif ($null -ne $v) { $parts += ("-$k `"$v`"") }
    }
    return ($parts -join ' ')
}

function Invoke-GatesParallel {
    param(
        [string[]]$Names,
        [hashtable]$Gates,
        [int]$MaxParallel
    )
    $pwsh = Join-Path $PSHOME 'pwsh.exe'
    if (-not (Test-Path -LiteralPath $pwsh)) { $pwsh = 'powershell.exe' }
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("gatecheck-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp -Force | Out-Null

    $queue = [System.Collections.Generic.Queue[string]]::new()
    foreach ($n in $Names) { $queue.Enqueue($n) }
    $running = @{}
    $collected = @{}

    while ($queue.Count -gt 0 -or $running.Count -gt 0) {
        while ($running.Count -lt $MaxParallel -and $queue.Count -gt 0) {
            $name = $queue.Dequeue()
            $spec = $Gates[$name]
            $target = Find-GateTarget -Name $name -Domain ([string]$spec.Domain) -AllowFallback -Args $spec.Args -ExplicitScript ([string]$spec.RunnerScript)
            $scriptPath = $target.Script
            if (-not (Test-Path -LiteralPath $scriptPath)) {
                $collected[$name] = [PSCustomObject]@{ Name = $name; Status = 'FAIL'; Ms = 0; Rc = 2; Output = @("脚本不存在: $scriptPath") }
                continue
            }
            $outFile = Join-Path $tmp "$name.out.txt"
            $errFile = Join-Path $tmp "$name.err.txt"
            $argString = "-NoProfile -File `"$scriptPath`" $(ConvertTo-GateArgString -SpecArgs $target.Args)"
            $sw = [System.Diagnostics.Stopwatch]::StartNew()
            $proc = Start-Process -FilePath $pwsh -ArgumentList $argString -NoNewWindow -PassThru `
                -RedirectStandardOutput $outFile -RedirectStandardError $errFile
            $running[$proc.Id] = [PSCustomObject]@{ Name = $name; Proc = $proc; Out = $outFile; Err = $errFile; Sw = $sw; Spec = $spec }
        }

        Start-Sleep -Milliseconds 100
        foreach ($id in @($running.Keys)) {
            $r = $running[$id]
            if (-not $r.Proc.HasExited) { continue }
            $r.Sw.Stop()
            $text = @()
            if (Test-Path -LiteralPath $r.Out) { $text += Get-Content -LiteralPath $r.Out -ErrorAction SilentlyContinue }
            if (Test-Path -LiteralPath $r.Err) { $text += Get-Content -LiteralPath $r.Err -ErrorAction SilentlyContinue }
            $rc = $r.Proc.ExitCode
            $status = if ($rc -eq $r.Spec.Expect) { 'PASS' } else { 'FAIL' }
            $collected[$r.Name] = [PSCustomObject]@{
                Name = $r.Name; Status = $status; Ms = [int]$r.Sw.Elapsed.TotalMilliseconds; Rc = $rc; Output = $text
            }
            Remove-Item -LiteralPath $r.Out, $r.Err -Force -ErrorAction SilentlyContinue
            $running.Remove($id)
        }
    }

    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    return @($Names | ForEach-Object { $collected[$_] } | Where-Object { $null -ne $_ })
}

# ---- 执行 ----
$failed = 0
$results = New-Object System.Collections.Generic.List[PSCustomObject]
$failedOutputs = New-Object System.Collections.Generic.List[string]
# 逐门明细（机制 4 载体）：判据载体 = 门禁自身输出的 [VIOLATION] 行（结构事实），禁由执行者转录。
$gateDetails = @{}

function Get-GateViolationLines([object[]]$Output) {
    return @($Output | Where-Object { $null -ne $_ } | ForEach-Object { ([string]$_).Trim() } |
        Where-Object { $_ -match '^\[VIOLATION\]' } | ForEach-Object { $_ -replace '^\[VIOLATION\]\s*', '' })
}

if ($Parallel -gt 1 -and $names.Count -gt 1) {
    $parallelResults = @(Invoke-GatesParallel -Names $names -Gates $gates -MaxParallel $Parallel)
    foreach ($r in $parallelResults) {
        $expect = [int]$gates[$r.Name].Expect
        $status = Get-GateExecutionStatus -Name $r.Name -ExitCode ([int]$r.Rc) -Expect $expect -IsReport $reportOnly.Contains($r.Name)
        $gateDetails[$r.Name] = [ordered]@{
            rc = [int]$r.Rc; status = $status; ms = [int]$r.Ms
            violations = @(Get-GateViolationLines -Output $r.Output)
        }
        if ($status -eq 'PASS') {
            Write-Result "OK" "$($r.Name) (ms=$($r.Ms))"
            $results.Add([PSCustomObject]@{ Name = $r.Name; Status = 'PASS'; Ms = $r.Ms; Message = '' })
        } elseif ($status -eq 'REPORT') {
            Write-Result "INFO" "$($r.Name)（报告模式，不计入门禁数；ms=$($r.Ms)）"
            $results.Add([PSCustomObject]@{ Name = $r.Name; Status = 'REPORT'; Ms = $r.Ms; Message = 'report' })
        } else {
            Write-Result "FAIL" "$($r.Name) (ms=$($r.Ms), exit=$($r.Rc), expect=$($gates[$r.Name].Expect))"
            $failed++
            $results.Add([PSCustomObject]@{ Name = $r.Name; Status = 'FAIL'; Ms = $r.Ms; Message = "exit=$($r.Rc)" })
            $tail = @($r.Output | Select-Object -Last 20 | ForEach-Object { $_.ToString() })
            if ($tail.Count -gt 0) {
                $failedOutputs.Add("--- $($r.Name) 尾部输出 ---")
                $tail | ForEach-Object { $failedOutputs.Add("  $_") }
            }
        }
    }
}
else {

foreach ($name in $names) {
    $spec = $gates[$name]
    # 脚本定位单源 = 门禁运行时（委托目录映射框架）：Domain → 候选目录（+ 名称例外）派生；
    #   DSL\ 全域兜底 ⇒ 与目录布局解耦（移动/分类脚本无需改本聚合器）。
    # 脚本定位：spec.Runner.Script 优先；无显式路径时保留历史命名/spec 回退。
    $target = Find-GateTarget -Name $name -Domain ([string]$spec.Domain) -AllowFallback -Args $spec.Args -ExplicitScript ([string]$spec.RunnerScript)
    $scriptPath = $target.Script

    if (-not (Test-Path -LiteralPath $scriptPath)) {
        Write-Result "FAIL" "$name — 脚本不存在: $scriptPath"
        $failed++
        $results.Add([PSCustomObject]@{ Name = $name; Status = 'FAIL'; Ms = 0; Message = '脚本不存在' })
        continue
    }

    $sw = [System.Diagnostics.Stopwatch]::StartNew()

    # 哈希表 splatting（按名传参）；spec 目标已在 Find-GateTarget 中并入 -Spec/-Check
    $argList = $target.Args
    $output = @()
    $rc = 2
    try {
        $output = @(& $scriptPath @argList 2>&1)
        $rc = if ($null -eq $LASTEXITCODE) { 2 } else { $LASTEXITCODE }
    } catch {
        $rc = 2
        $output = @($_.Exception.Message)
    }

    $sw.Stop()
    $ms = [int]$sw.Elapsed.TotalMilliseconds

    $isReport = $reportOnly.Contains($name)
    $serialStatus = Get-GateExecutionStatus -Name $name -ExitCode $rc -Expect ([int]$spec.Expect) -IsReport $isReport
    $gateDetails[$name] = [ordered]@{
        rc = [int]$rc; status = $serialStatus; ms = $ms
        violations = @(Get-GateViolationLines -Output $output)
    }

    if ($serialStatus -eq 'PASS') {
        Write-Result "OK" "$name (ms=$ms)"
        $results.Add([PSCustomObject]@{ Name = $name; Status = 'PASS'; Ms = $ms; Message = '' })
    } elseif ($serialStatus -eq 'REPORT') {
        Write-Result "INFO" "$name（报告模式，不计入门禁数；ms=$ms）"
        $results.Add([PSCustomObject]@{ Name = $name; Status = 'REPORT'; Ms = $ms; Message = 'report' })
    } else {
        Write-Result "FAIL" "$name (ms=$ms, exit=$rc, expect=$($spec.Expect))"
        $failed++
        $results.Add([PSCustomObject]@{ Name = $name; Status = 'FAIL'; Ms = $ms; Message = "exit=$rc" })

        # 收集尾部 20 行输出用于摘要
        $tail = @($output | Select-Object -Last 20 | ForEach-Object { $_.ToString() })
        if ($tail.Count -gt 0) {
            $failedOutputs.Add("--- $name 尾部输出 ---")
            $tail | ForEach-Object { $failedOutputs.Add("  $_") }
        }
    }
}
}

# ---- 慢件预算（R5）：逐件 ms 对比 _gate-timing.psd1；WARN 不拦，FAIL 计入失败 ----
$timingProfile = if ($Parallel -gt 1) { "parallel$Parallel" } else { 'serial' }
$timingPath = Join-Path $PSScriptRoot '..\..\..\Baselines\_gate-timing.psd1'
$timingEntries = @{}
if (Test-Path -LiteralPath $timingPath) {
    try {
        $timingData = Import-PowerShellDataFile -LiteralPath $timingPath
        if ($timingData.Tiers -and $timingData.Tiers.ContainsKey($timingProfile)) {
            $timingEntries = $timingData.Tiers[$timingProfile]
        }
    } catch {
        Write-Warn "[R5] 耗时基线不可读：$($_.Exception.Message)"
    }
}
$timingRows = [System.Collections.Generic.List[object]]::new()
$timingFailed = 0
foreach ($r in $results) {
    $base = 0
    if ($timingEntries -and $timingEntries.ContainsKey($r.Name)) {
        $base = [int]$timingEntries[$r.Name].Value
    }
    $ratio = $null
    $status = 'OK'
    $message = ''
    if ($base -gt 0) {
        $ratio = [math]::Round(([double]$r.Ms / [double]$base), 2)
        if ($ratio -ge $TimingFailRatio) {
            $status = 'FAIL'
            $message = "$($r.Name) ms=$($r.Ms) > $TimingFailRatio×基线 $base（ratio=$ratio）"
        } elseif ($ratio -ge $TimingWarnRatio) {
            $status = 'WARN'
            $message = "$($r.Name) ms=$($r.Ms) > $TimingWarnRatio×基线 $base（ratio=$ratio）"
        }
    } else {
        $status = 'NO-BASELINE'
    }
    $timingRows.Add([pscustomobject]@{
        Name = $r.Name; Ms = $r.Ms; Baseline = $base; Ratio = $ratio; Status = $status; Message = $message
    })
    if (-not $NoTimingGate) {
        if ($status -eq 'FAIL') {
            Write-Result "FAIL" "[TIMING] $message"
            $failed++
            $timingFailed++
            $failedOutputs.Add("[TIMING] $message")
        } elseif ($status -eq 'WARN') {
            Write-Warn "[TIMING] $message"
        }
    }
}

if ($TimingReport) {
    $reportDir = Split-Path -Parent $TimingReport
    if ($reportDir -and -not (Test-Path -LiteralPath $reportDir)) {
        New-Item -ItemType Directory -Path $reportDir -Force | Out-Null
    }
    [pscustomobject]@{
        schema   = 'gate-timing-report-v1'
        profile  = $timingProfile
        parallel = $Parallel
        totalMs  = [int](($results | Measure-Object -Property Ms -Sum).Sum)
        gates    = @($timingRows)
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $TimingReport -Encoding UTF8
    Write-Result "INFO" "耗时报告：$TimingReport"
}

# ---- 失败摘要 ----
if ($failed -gt 0 -and $failedOutputs.Count -gt 0) {
    Write-Section "失败摘要"
    $failedOutputs | ForEach-Object { Write-Warn $_ }
}

# ---- 汇总（覆盖账：报告模式单列，不计入「执行」；分层跳过可见）----
$gateFailed = @($results | Where-Object { $_.Status -eq 'FAIL' }).Count
$passed = @($results | Where-Object { $_.Status -eq 'PASS' }).Count
$reportRan = @($results | Where-Object { $_.Status -eq 'REPORT' }).Count
$unresolved = @($results | Where-Object { $_.Message -eq '脚本不存在' }).Count
$executed = $names.Count - $reportOnly.Count
Write-GateCoverageLedger -Registered $gates.Count -Selected $names.Count -Executed $executed `
    -ReportOnly $reportRan -Skipped $tierSkipped.Count -Unresolved $unresolved
Write-Result "INFO" "门禁 执行 $executed 件 / 通过 $passed / 失败 $gateFailed / 计时失败 $timingFailed"

# ---- 机读结果（机制 4）：逐门 status/rc/violations[]；差集比对由 GateViolationDelta 消费 ----
if ($ResultJson) {
    $resultDir = Split-Path -Parent $ResultJson
    if ($resultDir -and -not (Test-Path -LiteralPath $resultDir)) {
        New-Item -ItemType Directory -Path $resultDir -Force | Out-Null
    }
    $gateRows = @($names | ForEach-Object {
            $d = $gateDetails[$_]
            [ordered]@{
                name       = [string]$_
                status     = $(if ($null -ne $d) { [string]$d.status } else { 'UNKNOWN' })
                mode       = $(if ($reportOnly.Contains($_)) { 'report' } else { 'check' })
                rc         = $(if ($null -ne $d) { [int]$d.rc } else { -1 })
                ms         = $(if ($null -ne $d) { [int]$d.ms } else { 0 })
                violations = @(if ($null -ne $d) { @($d.violations) } else { @() })
            }
        })
    [ordered]@{
        schema    = 'gate-results-v1'
        profile   = $timingProfile
        parallel  = $Parallel
        generated = (Get-Date).ToString('o')
        failCount = $failed
        ledger    = [ordered]@{
            registered = $gates.Count
            selected   = $names.Count
            executed   = $executed
            reportOnly = $reportRan
            skipped    = $tierSkipped.Count
            unresolved = $unresolved
        }
        gates     = $gateRows
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $ResultJson -Encoding UTF8
    Write-Result "INFO" "机读结果：$ResultJson"
}

Remove-GateIndexCacheFile
if ($failed -gt 0) { exit 1 }
exit 0

