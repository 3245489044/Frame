# ============================================================
# AssemblyClosure.psm1 — 装配闭包单一实现
#   职责：把「装载组声明 → 根 / 清单 / 闭包判定」收成一份实现。
#   消费者（唯一实现，禁各自拼路径）：
#     · Operation\DSL\Meta\Check-AssemblyClosure.ps1（门禁）
#     · Operation\DSL\Meta\Check-BuildClosure.ps1（闭包同源）
#     · Share\Build\Test-BuildGate.ps1（关键产物改由闭包派生）
#     · Share\Build\Invoke-QuickBuild.ps1（扩展清单不再内联）
#     · Share\Launch\Invoke-Launch.ps1（启动前前置断言）
#   判据载体 = 声明文件（assembly-closure.json）∪ deps.json ∪ 磁盘资产；
#   禁读执行者叙述（权威: axioms SEP.JudgmentCarrierStructural）。
# ============================================================

$contentIndexPath = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..\Projects\BuildFramework\BuildFact\ContentIndex.psm1'))
if (Test-Path -LiteralPath $contentIndexPath -PathType Leaf) {
    Import-Module $contentIndexPath -DisableNameChecking
}
elseif (-not (Get-Command Get-ContentHash -ErrorAction SilentlyContinue)) {
    throw "缺少规范内容哈希模块且调用方未注入 Get-ContentHash：$contentIndexPath"
}

function Get-ClosureRepoRoot {
    param([string]$StartPath = $PSScriptRoot)
    $cur = $StartPath
    while ($cur) {
        if ((Test-Path -LiteralPath (Join-Path $cur 'Frame')) -and
            (Test-Path -LiteralPath (Join-Path $cur 'Projects'))) { return (Resolve-Path -LiteralPath $cur).Path }
        $parent = Split-Path -Parent $cur
        if ($parent -eq $cur) { break }
        $cur = $parent
    }
    throw "装配闭包：仓库超根定位失败（起点=$StartPath）"
}

function Get-AssemblyClosureConfig {
    param([string]$RepoRoot, [string]$ConfigPath)
    if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
        $ConfigPath = Join-Path $RepoRoot 'Projects\Information\DrivenConfig\Configs\assembly-closure.json'
    }
    if (-not (Test-Path -LiteralPath $ConfigPath)) { throw "装配闭包声明缺失：$ConfigPath" }
    return (Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json)
}

function Expand-ClosureRoot {
    param($Group, [string]$RepoRoot, [string]$Configuration = 'Debug')
    $rel = [string]$Group.root
    $rel = $rel -replace '\$\{Configuration\}', $Configuration
    $rel = $rel -replace '/', '\'
    return [IO.Path]::GetFullPath((Join-Path $RepoRoot $rel))
}

function Get-ClosureGroups {
    param([string]$RepoRoot, [string]$ConfigPath)
    $cfg = Get-AssemblyClosureConfig -RepoRoot $RepoRoot -ConfigPath $ConfigPath
    return @($cfg.groups)
}

# 闭包判定：返回单组状态。Missing 为空 ⇒ 该组闭包完整。
function Get-ClosureGroupState {
    param($Group, [string]$RepoRoot, [string]$Configuration = 'Debug')

    $root = Expand-ClosureRoot -Group $Group -RepoRoot $RepoRoot -Configuration $Configuration
    $manifest = $null
    if (-not [string]::IsNullOrWhiteSpace([string]$Group.manifest)) {
        $manifest = Join-Path $root ([string]$Group.manifest)
    }

    $missing = New-Object System.Collections.Generic.List[string]
    $rootExists = Test-Path -LiteralPath $root
    $manifestExists = ($null -ne $manifest) -and (Test-Path -LiteralPath $manifest)

    if (-not $rootExists) {
        $missing.Add("root:$root")
    } else {
        foreach ($entry in @($Group.entry)) {
            if ([string]::IsNullOrWhiteSpace([string]$entry)) { continue }
            if (-not (Test-Path -LiteralPath (Join-Path $root ([string]$entry)))) {
                $missing.Add("entry:$entry")
            }
        }
    }

    if ($null -ne $manifest -and -not $manifestExists) {
        $missing.Add("manifest:$($Group.manifest)")
    }

    # 精确依赖件：声明面点名「本组必须自带」的程序集（用于 deps 前缀过滤覆盖不到的共享库，
    # 例如 Card.* 不属于任何组装载前缀）。缺件即红，不再依赖运行期自检兜底。
    if ($rootExists) {
        foreach ($asm in @($Group.dependencyAssemblies)) {
            if ([string]::IsNullOrWhiteSpace([string]$asm)) { continue }
            if (-not (Test-Path -LiteralPath (Join-Path $root ([string]$asm)))) {
                $missing.Add("dependency-assembly:$asm")
            }
        }
    }

    # 依赖闭包：deps.json 中前缀命中库的 runtime 资产须全部落盘（派生，不手抄清单）。
    if ($manifestExists) {
        try {
            $deps = Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json
            $prefixes = @($Group.prefixes | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
            if ($prefixes.Count -gt 0) {
                foreach ($targetProp in $deps.targets.PSObject.Properties) {
                    foreach ($libProp in $targetProp.Value.PSObject.Properties) {
                        $libName = ([string]$libProp.Name).Split('/')[0]
                        $hit = $false
                        foreach ($p in $prefixes) { if ($libName -like ("{0}*" -f $p)) { $hit = $true; break } }
                        if (-not $hit) { continue }
                        $runtime = $libProp.Value.runtime
                        if ($null -eq $runtime) { continue }
                        foreach ($assetProp in $runtime.PSObject.Properties) {
                            $asset = ([string]$assetProp.Name) -replace '/', '\'
                            if ($asset -match '^(runtimes|ref)\\') { continue }
                            if (-not (Test-Path -LiteralPath (Join-Path $root $asset))) {
                                $missing.Add("asset:$libName/$asset")
                            }
                        }
                    }
                }
            }
        }
        catch {
            $missing.Add("deps-unreadable:$($Group.manifest)")
        }
    }

    return [pscustomobject]@{
        Id             = [string]$Group.id
        Required       = [bool]$Group.required
        BuildTarget    = [string]$Group.buildTarget
        Prefixes       = @($Group.prefixes)
        Root           = $root
        Manifest       = $manifest
        RootExists     = $rootExists
        ManifestExists = $manifestExists
        Missing        = @($missing)
    }
}

function Get-AssemblyClosureStates {
    param([string]$RepoRoot, [string]$Configuration = 'Debug', [string]$ConfigPath)
    $states = foreach ($g in (Get-ClosureGroups -RepoRoot $RepoRoot -ConfigPath $ConfigPath)) {
        Get-ClosureGroupState -Group $g -RepoRoot $RepoRoot -Configuration $Configuration
    }
    return @($states)
}

# 函数库 → 装配组 归属（单一来源 = function-libraries.json；不复制类型名清单）。
function Get-ClosureFunctionLibraryOwnership {
    param([string]$RepoRoot, [string]$Configuration = 'Debug', [string]$ConfigPath)

    $libsPath = Join-Path $RepoRoot 'Projects\Information\DrivenConfig\Configs\function-libraries.json'
    if (-not (Test-Path -LiteralPath $libsPath)) { throw "函数库清单缺失：$libsPath" }
    $libs = @((Get-Content -LiteralPath $libsPath -Raw -Encoding UTF8 | ConvertFrom-Json).libraries |
        Where-Object { $_.enabled -ne $false })

    $roots = @(Get-AssemblyClosureStates -RepoRoot $RepoRoot -Configuration $Configuration -ConfigPath $ConfigPath |
        ForEach-Object { [pscustomobject]@{ Id = $_.Id; Root = $_.Root; Prefixes = @($_.Prefixes) } })

    $result = foreach ($lib in $libs) {
        $typeStr = [string]$lib.type
        $asm = ''
        if ($typeStr -match ',\s*([^,]+)\s*$') { $asm = $Matches[1].Trim() }
        $found = New-Object System.Collections.Generic.List[string]
        if ($asm) {
            # 归属判据：程序集名前缀命中唯一装配组 ⇒ 只认该组（其它目录里的同名件是复制件，不是第二装载源）；
            # 无前缀命中（共享库，如 FileDriven.Business）：存在性 ≥1 即可。
            $matched = @($roots | Where-Object {
                $ps = @($_.Prefixes | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
                @($ps | Where-Object { $asm -like ("{0}*" -f $_) }).Count -gt 0
            })
            if ($matched.Count -eq 1) {
                if (Test-Path -LiteralPath (Join-Path $matched[0].Root ("{0}.dll" -f $asm))) { $found.Add($matched[0].Id) }
            }
            else {
                foreach ($r in $roots) {
                    if (Test-Path -LiteralPath (Join-Path $r.Root ("{0}.dll" -f $asm))) { $found.Add($r.Id) }
                }
            }
        }
        [pscustomobject]@{
            Name        = [string]$lib.name
            Assembly    = $asm
            Required    = [bool]$lib.required
            FoundGroups = @($found)
        }
    }
    return @($result)
}

# 内容标识读取面（判据载体，不是执行者叙述）：
#   MVID = PE metadata 的 Module 表首行 GUID；确定性构建下由模块内容派生 ⇒ 同一次构建的复制件必然相同。
#   只读 KB 级元数据（对比全文件 SHA256 的 151MB），冷读成本差一到两个数量级。
#   FileShare=ReadWrite：构建后 msbuild node 可能仍持有产物句柄，Read 会误报读取失败。
function Get-AssemblyModuleId {
    param([string]$Path)
    $fs = $null
    try {
        $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open,
            [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($fs)
        try {
            # GetMetadataReader 是 C# 扩展方法：PowerShell 不解析扩展方法，必须走静态类调用。
            $md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            return $md.GetGuid($md.GetModuleDefinition().Mvid).ToString('N')
        }
        finally { $pe.Dispose() }
    }
    catch { return $null }
    finally { if ($null -ne $fs) { $fs.Dispose() } }
}

# 回退面：读不到 CLR metadata 的副本（native dll / 损坏）由整组改用全文件 SHA256。
# 公开名保留大写 hex 兼容形态；文件哈希本体唯一 = BuildFact ContentIndex。
function Get-AssemblyContentFingerprint {
    param([string]$Path)
    return (Get-ContentHash -Path $Path -Algorithm 'SHA256').ToUpperInvariant()
}

# A5 跨组同名程序集内容一致：同一程序集在多个组内的复制件必须同版。
#   判据载体 = 内容标识（不是存在性）："文件在"只说组内不缺件，不说"运行期加载的就是这份"；
#   旧副本可让门禁全绿而运行期 MissingMethodException（ANTI-STALE-ARTIFACT-VERIFY）。
#   三级判定（成本递增，判据强度不降）：
#     ① 长度不同 ⇒ 内容必不同（严格蕴含，零读取）；
#     ② MVID（确定性构建下由模块内容派生）—— 只读 KB 级 metadata；
#     ③ 任一副本读不到 CLR metadata（native/损坏）⇒ 该组整体回退 SHA256（组内禁混用算法，否则假漂移）。
#   等价性实证：226 组同名程序集上 MVID 判定与 SHA256 判定 0 分歧（复算 = Test-AssemblyFingerprintSelfTest）。
#   ProgressEvery > 0 时报进度：只统计真正要读文件的副本（长度剪枝组不计），静默等待不可区分「卡死」。
function Get-ClosureDuplicateAssemblyDrift {
    param(
        [string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string]$ConfigPath,
        [int]$ProgressEvery = 0,
        # 产物指纹快照（artifact-fingerprint-v1）：条目 length+mtimeTicks 与磁盘一致时直接取其 MVID，
        # 免去重复打开 PE（构建后冷缓存 + 实时防病毒扫描时这是主要成本）。缺失/过期 ⇒ 逐件回退实时读取。
        [string]$FingerprintSnapshotPath = '',
        # 已枚举的组状态（可选）：$null=未提供（自动枚举），显式 @()=调用方已测得空集。
        [AllowNull()][object[]]$States = $null,
        # 出参（可选 hashtable，按引用写回）：{ Snapshot; Hits; Misses } —— 命中率可见化。
        [hashtable]$SnapshotStats = $null
    )

    $snapshot = $null
    if (-not [string]::IsNullOrWhiteSpace($FingerprintSnapshotPath)) {
        $snapshot = Read-ClosureArtifactSnapshot -Path $FingerprintSnapshotPath
    }
    $snapshotHits = 0
    $snapshotMisses = 0

    if ($null -eq $States) {
        $States = @(Get-AssemblyClosureStates -RepoRoot $RepoRoot -Configuration $Configuration -ConfigPath $ConfigPath)
    }
    $states = @($States)
    $byName = @{}
    foreach ($s in $states) {
        if (-not $s.RootExists) { continue }
        foreach ($f in @(Get-ChildItem -LiteralPath $s.Root -Filter '*.dll' -File -ErrorAction SilentlyContinue)) {
            if (-not $byName.ContainsKey($f.BaseName)) {
                $byName[$f.BaseName] = New-Object System.Collections.Generic.List[object]
            }
            $byName[$f.BaseName].Add([pscustomobject]@{
                    Group      = $s.Id
                    Path       = $f.FullName
                    Length     = $f.Length
                    WrittenUtc = $f.LastWriteTimeUtc
                })
        }
    }

    $names = @($byName.Keys | Sort-Object)
    $pendingNames = 0
    $pendingCopies = 0
    foreach ($n in $names) {
        $hits = @($byName[$n])
        if ($hits.Count -lt 2) { continue }
        # 长度已多值 ⇒ 零读取即可判漂移，不计入待读账
        if (@($hits | ForEach-Object { $_.Length } | Sort-Object -Unique).Count -gt 1) { continue }
        $pendingNames++
        $pendingCopies += $hits.Count
    }
    if ($ProgressEvery -gt 0) {
        Write-Host ("  A5 跨组内容一致性：{0} 项同名程序集、{1} 份复制件待指纹（MVID；无 CLR 元数据的组回退 SHA256）" -f $pendingNames, $pendingCopies) -ForegroundColor Gray
    }

    $readCopies = 0
    # 进度可见化口径：交互式终端原地刷新（始终 1 行）；重定向到文件/管道时按 25% 步长（≤4 行）。
    # 逐 64 份一行会在启动输出里堆 9 行固定噪声，而「是否卡死」只需证明进度在动。
    $progressInteractive = $false
    try { $progressInteractive = -not [Console]::IsOutputRedirected } catch { }
    $progressStep = $ProgressEvery
    if ($ProgressEvery -gt 0 -and $pendingCopies -gt 0) {
        $progressStep = [Math]::Max($ProgressEvery, [int][Math]::Ceiling($pendingCopies / 4.0))
    }
    $nextReport = $ProgressEvery
    $result = foreach ($name in $names) {
        $hits = @($byName[$name])
        if ($hits.Count -lt 2) { continue }

        # ① 长度剪枝：长度不同 ⇒ 内容必不同（严格蕴含），零读取判定
        $lengths = @($hits | ForEach-Object { $_.Length } | Sort-Object -Unique)
        if ($lengths.Count -gt 1) {
            [pscustomobject]@{
                Assembly    = $name
                Copies      = $hits.Count
                Distinct    = $lengths.Count
                Drift       = $true
                Fingerprint = 'length'
                # 结构化副本表（同一实现的对外事实）：装配面判定与计划修复面共用，禁各自再扫目录。
                CopyFacts   = @(for ($i = 0; $i -lt $hits.Count; $i++) {
                        [pscustomobject]@{
                            Group       = [string]$hits[$i].Group
                            Path        = [string]$hits[$i].Path
                            Length      = [int64]$hits[$i].Length
                            Fingerprint = ('length:{0}' -f $hits[$i].Length)
                        }
                    })
                Detail      = @(for ($i = 0; $i -lt $hits.Count; $i++) {
                        '{0}={1}B/len/{2}' -f $hits[$i].Group, $hits[$i].Length, $hits[$i].WrittenUtc.ToString('MM-dd HH:mm:ss')
                    })
            }
            continue
        }

        # ②/③ MVID 优先（快照命中则免读 PE）；任一副本不可读 ⇒ 整组回退 SHA256（组内禁混用算法）
        $prints = @(foreach ($h in $hits) {
                $cached = $null
                if ($null -ne $snapshot) {
                    $entry = $null
                    if ($snapshot.Index.TryGetValue([string]$h.Path, [ref]$entry) -and
                        (Test-ClosureSnapshotEntryFresh -Entry $entry -Length ([int64]$h.Length) -MtimeTicks ([string]$h.WrittenUtc.Ticks)) -and
                        -not [string]::IsNullOrEmpty([string]$entry.mvid)) {
                        $snapshotHits++
                        $cached = [string]$entry.mvid
                    }
                }
                if ($null -ne $cached) { $cached }
                else {
                    $snapshotMisses++
                    Get-AssemblyModuleId -Path $h.Path
                }
            })
        $algo = 'mvid'
        if (@($prints | Where-Object { [string]::IsNullOrEmpty($_) }).Count -gt 0) {
            $algo = 'sha256'
            $prints = @(foreach ($h in $hits) { Get-ContentHash -Path $h.Path })
        }

        if ($ProgressEvery -gt 0) {
            $readCopies += $hits.Count
            if ($readCopies -ge $nextReport) {
                if ($progressInteractive) {
                    # 原地刷新：不换行，下一次覆盖本行；结束时由函数尾部补一个换行。
                    Write-Host ("`r        指纹进度: {0}/{1}  " -f $readCopies, $pendingCopies) -NoNewline -ForegroundColor DarkGray
                }
                else {
                    Write-Host ("        指纹进度: {0}/{1}" -f $readCopies, $pendingCopies) -ForegroundColor DarkGray
                }
                $nextReport = $readCopies + $progressStep
            }
        }

        $distinct = @($prints | Sort-Object -Unique)
        [pscustomobject]@{
            Assembly    = $name
            Copies      = $hits.Count
            Distinct    = $distinct.Count
            Drift       = ($distinct.Count -gt 1)
            Fingerprint = $algo
            # 结构化副本表（同一实现的对外事实）：装配面判定与计划修复面共用，禁各自再扫目录。
            CopyFacts   = @(for ($i = 0; $i -lt $hits.Count; $i++) {
                    [pscustomobject]@{
                        Group       = [string]$hits[$i].Group
                        Path        = [string]$hits[$i].Path
                        Length      = [int64]$hits[$i].Length
                        Fingerprint = [string]$prints[$i]
                    }
                })
            Detail      = @(for ($i = 0; $i -lt $hits.Count; $i++) {
                    $fp = [string]$prints[$i]
                    if ($fp.Length -gt 12) { $fp = $fp.Substring(0, 12) }
                    '{0}={1}B/{2}/{3}' -f $hits[$i].Group, $hits[$i].Length,
                        $fp, $hits[$i].WrittenUtc.ToString('MM-dd HH:mm:ss')
                })
        }
    }
    if ($ProgressEvery -gt 0 -and $progressInteractive) { Write-Host '' }


    if ($null -ne $SnapshotStats) {
        $SnapshotStats['Snapshot'] = ($null -ne $snapshot)
        $SnapshotStats['Hits'] = $snapshotHits
        $SnapshotStats['Misses'] = $snapshotMisses
    }
    return @($result)
}

# ---- 产物指纹快照（artifact-fingerprint-v1）----
# 为什么：A5 要判 594 份跨组副本的内容一致性；逐次打开 PE 读 metadata，在「构建刚写完 + 实时
# 防病毒扫描」的冷缓存窗口里会把同一成本重复付给每次门禁/启动检查。快照 = 构建收尾算一次，后续只读账。
# 新鲜度判据（封闭枚举）：条目必须 length 与 mtimeTicks 都与磁盘一致才被采用；任一不符 ⇒ 该件回退
# 实时读取并计入 Stale（可见化），禁静默沿用旧指纹（权威: «axioms:AX.NoSilentOutlet»）。
# 刻度用字符串存：FileTime ticks ≈ 6.4e17 超出 JSON number 的精确整数范围（2^53），存数字会丢位。
function Get-ClosureArtifactSnapshotPath {
    param([string]$RepoRoot)
    return (Join-Path $RepoRoot 'BuildOutput\.build-gate\artifact-fingerprint.json')
}

function New-ClosureArtifactSnapshot {
    param(
        [string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string]$ConfigPath,
        [string]$Path,
        # 增量复用面：同一路径的上一版快照。条目 length+mtimeTicks 一致 ⇒ 直接复用其 MVID（不读 PE）。
        # 依据：全量重建后 746 件冷读实测 23s（实时防病毒逐件扫描）；增量构建后通常只有几十件变。
        [string]$ReusePath = ''
    )

    if ([string]::IsNullOrWhiteSpace($Path)) { $Path = Get-ClosureArtifactSnapshotPath -RepoRoot $RepoRoot }
    if ([string]::IsNullOrWhiteSpace($ReusePath)) { $ReusePath = $Path }
    $previous = Read-ClosureArtifactSnapshot -Path $ReusePath
    $states = @(Get-AssemblyClosureStates -RepoRoot $RepoRoot -Configuration $Configuration -ConfigPath $ConfigPath)
    $entries = [System.Collections.Generic.List[object]]::new()
    $unreadable = 0
    $reused = 0
    $hashed = 0
    # 待读 MVID 的副本（快照未命中）：统一在循环后并行/串行计算，避免在枚举循环里逐件冷读。
    $pending = [System.Collections.Generic.List[string]]::new()
    foreach ($s in $states) {
        if (-not $s.RootExists) { continue }
        foreach ($f in @(Get-ChildItem -LiteralPath $s.Root -Filter '*.dll' -File -ErrorAction SilentlyContinue)) {
            $mtimeTicks = [string]$f.LastWriteTimeUtc.Ticks
            $mvid = $null
            if ($null -ne $previous) {
                $cached = $null
                if ($previous.Index.TryGetValue([string]$f.FullName, [ref]$cached) -and
                    (Test-ClosureSnapshotEntryFresh -Entry $cached -Length ([int64]$f.Length) -MtimeTicks $mtimeTicks)) {
                    $mvid = [string]$cached.mvid
                }
            }
            if ([string]::IsNullOrEmpty($mvid)) { $pending.Add([string]$f.FullName) }
            else { $reused++ }
            $entries.Add([ordered]@{
                    group      = [string]$s.Id
                    name       = [string]$f.BaseName
                    path       = [string]$f.FullName
                    length     = [int64]$f.Length
                    mtimeTicks = $mtimeTicks
                    mvid       = [string]$mvid
                })
        }
    }

    # 冷读面并行化：全量重建后常有 300+ 件未命中，逐件冷读 PE 实测 ~25s（实时防病毒逐件扫描）。
    # 只并行「读 MVID」这一纯函数；条目顺序、复用计数、判定语义均不变。
    # 逃生开关：WF_ARTIFACT_FINGERPRINT_PARALLEL=0 ⇒ 串行（同一函数实现，便于归因/回退）。
    if ($pending.Count -gt 0) {
        $mvidByPath = @{}
        $throttle = [Math]::Min(8, [Math]::Max(1, [Environment]::ProcessorCount))
        $parallel = ($PSVersionTable.PSVersion.Major -ge 7) -and ($pending.Count -ge 64) -and
            ($env:WF_ARTIFACT_FINGERPRINT_PARALLEL -ne '0')
        if ($parallel) {
            # 并行块内联 PE 读取：`ForEach-Object -Parallel` 不允许 `$using:` 传 ScriptBlock（PS 限制）。
            # 该段与 Get-AssemblyModuleId 同一口径（FileShare=ReadWrite / MVID / 失败返回空）；
            # 等价性由 Test-AssemblyFingerprintSelfTest 与下面的串行兜底共同保证。
            try {
                $computed = @($pending | ForEach-Object -ThrottleLimit $throttle -Parallel {
                        $p = [string]$_
                        $m = $null
                        $fs = $null
                        try {
                            $fs = [System.IO.File]::Open($p, [System.IO.FileMode]::Open,
                                [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
                            $pe = [System.Reflection.PortableExecutable.PEReader]::new($fs)
                            try {
                                $md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
                                $m = $md.GetGuid($md.GetModuleDefinition().Mvid).ToString('N')
                            }
                            finally { $pe.Dispose() }
                        }
                        catch { $m = $null }
                        finally { if ($null -ne $fs) { $fs.Dispose() } }
                        [pscustomobject]@{ Path = $p; Mvid = $(if ($null -eq $m) { '' } else { [string]$m }) }
                    } -ErrorAction Stop)
            }
            catch { $computed = @() }
            foreach ($r in $computed) { $mvidByPath[[string]$r.Path] = [string]$r.Mvid }
        }
        else {
            foreach ($p in $pending) {
                $m = Get-AssemblyModuleId -Path $p
                $mvidByPath[$p] = if ($null -eq $m) { '' } else { [string]$m }
            }
        }
        foreach ($e in $entries) {
            if (-not [string]::IsNullOrEmpty([string]$e.mvid)) { continue }
            $p = [string]$e.path
            $m = if ($mvidByPath.ContainsKey($p)) { [string]$mvidByPath[$p] } else { '' }
            # 兜底（并行整体失败 / 单件未返回）：串行走唯一实现，禁把「没读到」写成「读不出」。
            if ([string]::IsNullOrEmpty($m)) { $m = [string](Get-AssemblyModuleId -Path $p) }
            $e['mvid'] = $m
            $hashed++
            if ([string]::IsNullOrEmpty($m)) { $unreadable++ }
        }
    }

    $doc = [ordered]@{
        schema       = 'artifact-fingerprint-v1'
        generatedAt  = (Get-Date).ToString('o')
        configuration = $Configuration
        entryCount   = $entries.Count
        reused       = $reused
        hashed       = $hashed
        entries      = @($entries.ToArray())
    }
    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $json = ($doc | ConvertTo-Json -Depth 6) + "`n"
    $tmp = "$Path.tmp-" + [guid]::NewGuid().ToString('N')
    [System.IO.File]::WriteAllText($tmp, $json, (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $tmp -Destination $Path -Force

    return [pscustomobject]@{
        Path       = $Path
        Entries    = $entries.Count
        Reused     = $reused
        Hashed     = $hashed
        Unreadable = $unreadable
        Bytes      = $json.Length
    }
}

# 读快照并建路径索引（大小写不敏感，与 Windows 路径语义一致）；不可解析 ⇒ $null（调用方回退实时读取）。
function Read-ClosureArtifactSnapshot {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    try { $doc = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { return $null }
    if ($null -eq $doc -or [string]$doc.schema -ne 'artifact-fingerprint-v1') { return $null }

    $index = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($e in @($doc.entries)) {
        if ($null -eq $e) { continue }
        $index[[string]$e.path] = $e
    }
    return [pscustomobject]@{ Document = $doc; Index = $index; Count = $index.Count }
}

# 快照条目是否可采信（length + mtimeTicks 双判据；任一不符 ⇒ 回退）。
function Test-ClosureSnapshotEntryFresh {
    param($Entry, [int64]$Length, [string]$MtimeTicks)
    if ($null -eq $Entry) { return $false }
    if ([int64]$Entry.length -ne $Length) { return $false }
    return ([string]$Entry.mtimeTicks -eq $MtimeTicks)
}

# 指纹自检（只读；供门禁 -SelfTest 与人工复算）：
#   ① 正对照 —— 现有产物面上 MVID 判定与 SHA256 判定必须 0 分歧（等价性）；
#   ② 区分力 —— 两个不同程序集的 MVID 必须不同；
#   ③ 稳定性 —— 同一文件两次读取指纹必须相同；
#   ④ 出口 —— 非 PE 文件读 MVID 必须为空（触发整组 SHA256 回退，禁静默当成一致）。
function Test-AssemblyFingerprintSelfTest {
    param([string]$RepoRoot, [string]$Configuration = 'Debug', [string]$ConfigPath)

    $failures = New-Object System.Collections.Generic.List[string]
    $states = @(Get-AssemblyClosureStates -RepoRoot $RepoRoot -Configuration $Configuration -ConfigPath $ConfigPath)
    $byName = @{}
    foreach ($s in $states) {
        if (-not $s.RootExists) { continue }
        foreach ($f in @(Get-ChildItem -LiteralPath $s.Root -Filter '*.dll' -File -ErrorAction SilentlyContinue)) {
            if (-not $byName.ContainsKey($f.BaseName)) {
                $byName[$f.BaseName] = New-Object System.Collections.Generic.List[object]
            }
            $byName[$f.BaseName].Add($f)
        }
    }

    $compared = 0
    foreach ($name in @($byName.Keys)) {
        $hits = @($byName[$name])
        if ($hits.Count -lt 2) { continue }
        $mvids = @(foreach ($h in $hits) { Get-AssemblyModuleId -Path $h.FullName })
        if (@($mvids | Where-Object { [string]::IsNullOrEmpty($_) }).Count -gt 0) { continue }
        $shas = @(foreach ($h in $hits) { Get-ContentHash -Path $h.FullName })
        $compared++
        $mvidDrift = (@($mvids | Sort-Object -Unique).Count -gt 1)
        $shaDrift = (@($shas | Sort-Object -Unique).Count -gt 1)
        if ($mvidDrift -ne $shaDrift) { $failures.Add(("等价性分歧：{0}（mvid={1} / sha256={2}）" -f $name, $mvidDrift, $shaDrift)) }
    }
    if ($compared -lt 1) { $failures.Add('正对照坍缩：可对照的同名组数 = 0') }

    $picked = @($byName.Keys | Select-Object -First 2)
    if ($picked.Count -eq 2) {
        $a = Get-AssemblyModuleId -Path $byName[$picked[0]][0].FullName
        $b = Get-AssemblyModuleId -Path $byName[$picked[1]][0].FullName
        if (-not [string]::IsNullOrEmpty($a) -and $a -eq $b) {
            $failures.Add(("区分力失效：{0} 与 {1} MVID 相同" -f $picked[0], $picked[1]))
        }
    }
    foreach ($n in $picked) {
        $p = $byName[$n][0].FullName
        if ((Get-AssemblyModuleId -Path $p) -ne (Get-AssemblyModuleId -Path $p)) {
            $failures.Add(("稳定性失效：{0} 两次读取指纹不同" -f $n))
        }
    }

    $modulePath = [string]$MyInvocation.MyCommand.Module.Path
    if (-not [string]::IsNullOrEmpty($modulePath) -and (Test-Path -LiteralPath $modulePath)) {
        if (-not [string]::IsNullOrEmpty([string](Get-AssemblyModuleId -Path $modulePath))) {
            $failures.Add('出口失效：非 PE 文件读出了 MVID（回退面不可用）')
        }
    }

    return [pscustomobject]@{
        Pass     = ($failures.Count -eq 0)
        Compared = $compared
        Failures = @($failures)
    }
}

function Get-ClosureThreeFaceDiff {
    <#
    .SYNOPSIS
        三面一致（D3）：declared(代清单) == built(产物实文件) == loaded(宿主自述)。

    .DESCRIPTION
        判据载体 = 三张「name → sha256」表；差异集合的并集即违规项，逐项给 name + face + expected + actual。
          · declared 唯一来源 = BuildOutput\.build-gate\generation.json（构建收尾单写）
          · built    = 按 declared 名单在各声明产物根定位文件后求内容指纹（不做全目录扫描）
          · loaded   = 宿主自述（build-graph faces 声明的 attestation 位）的 loaded 面
        任一面缺失 ⇒ 该面 state=<face>:absent / unparsable（判据不可得 ≠ 通过，禁静默）。

    .OUTPUTS
        PSCustomObject：DeclaredState / BuiltState / LoadedState / DeclaredCount / BuiltCount / LoadedCount
                       / Diffs[]（Face/Name/Expected/Actual）/ Unrecorded[]（自述含而代清单无）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string]$GenerationRelative = 'BuildOutput\.build-gate\generation.json',
        [string]$AttestationRelative = ''
    )

    $declaredState = 'absent'
    $builtState = 'absent'
    $loadedState = 'absent'
    $declared = [ordered]@{}
    $rootPaths = [System.Collections.Generic.List[string]]::new()
    $loaded = [ordered]@{}
    $diffs = [System.Collections.Generic.List[object]]::new()
    $unrecorded = [System.Collections.Generic.List[string]]::new()

    $generationPath = Join-Path $RepoRoot $GenerationRelative
    if (Test-Path -LiteralPath $generationPath -PathType Leaf) {
        $generationDoc = $null
        try { $generationDoc = Get-Content -LiteralPath $generationPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $generationDoc = $null }
        if ($null -eq $generationDoc) { $declaredState = 'unparsable' }
        else {
            $declaredState = 'ok'
            foreach ($a in @($generationDoc.assemblies)) {
                if ($null -eq $a) { continue }
                $n = [string]$a.name; $s = [string]$a.sha256
                if (-not [string]::IsNullOrWhiteSpace($n) -and -not [string]::IsNullOrWhiteSpace($s)) { $declared[$n] = $s }
            }
            foreach ($r in @($generationDoc.roots)) {
                if ($null -eq $r) { continue }
                # built 面按「声明根全集」定位（生产者根优先：generation.roots 的写入序即 producer → consumer）；
                # 跨根复制件不同版由 A5 与 generation.collisions 判，不在本面重复计。
                $p = ([string]$r.path).Replace('$(Configuration)', $Configuration)
                if ([string]::IsNullOrWhiteSpace($p)) { continue }
                $rootPaths.Add([IO.Path]::GetFullPath((Join-Path $RepoRoot $p)))
            }
        }
    }

    # built 面：每个 declared 件在声明产物根里找（首个命中即其唯一来源）
    if ($declaredState -eq 'ok' -and $rootPaths.Count -gt 0) {
        $builtState = 'ok'
        foreach ($name in @($declared.Keys)) {
            $hit = ''
            foreach ($root in $rootPaths) {
                $candidate = Join-Path $root ($name + '.dll')
                if (Test-Path -LiteralPath $candidate -PathType Leaf) { $hit = $candidate; break }
            }
            if ([string]::IsNullOrWhiteSpace($hit)) {
                $diffs.Add([pscustomobject]@{ Face = 'built'; Name = $name; Expected = [string]$declared[$name]; Actual = 'missing' })
                continue
            }
            $actual = Get-ContentHash -Path $hit -Algorithm SHA256
            if ($actual -ne [string]$declared[$name]) {
                $diffs.Add([pscustomobject]@{ Face = 'built'; Name = $name; Expected = [string]$declared[$name]; Actual = $actual })
            }
        }
    }

    # loaded 面：自述位由 build-graph 声明（单源），本函数不自选路径
    if ([string]::IsNullOrWhiteSpace($AttestationRelative)) {
        $graphPath = Join-Path $RepoRoot 'Projects\BuildFramework\Graph\build-graph.psd1'
        if (Test-Path -LiteralPath $graphPath -PathType Leaf) {
            try {
                $graph = Import-PowerShellDataFile -LiteralPath $graphPath
                if ($null -ne $graph.faces) {
                    foreach ($k in @($graph.faces.Keys | Sort-Object)) {
                        $rel = [string]$graph.faces[$k].attestation
                        if (-not [string]::IsNullOrWhiteSpace($rel)) { $AttestationRelative = $rel; break }
                    }
                }
            }
            catch { $AttestationRelative = '' }
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($AttestationRelative)) {
        $attestationPath = Join-Path $RepoRoot $AttestationRelative
        if (Test-Path -LiteralPath $attestationPath -PathType Leaf) {
            $doc = $null
            try { $doc = Get-Content -LiteralPath $attestationPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $doc = $null }
            if ($null -eq $doc) { $loadedState = 'unparsable' }
            else {
                $loadedState = 'ok'
                $loadedFace = $doc.loaded
                if ($null -ne $loadedFace) {
                    foreach ($p in @($loadedFace.PSObject.Properties)) { $loaded[[string]$p.Name] = [string]$p.Value }
                }
                foreach ($name in @($loaded.Keys)) {
                    if (-not $declared.Contains($name)) { $unrecorded.Add($name); continue }
                    if ([string]$loaded[$name] -ne [string]$declared[$name]) {
                        $diffs.Add([pscustomobject]@{ Face = 'loaded'; Name = $name; Expected = [string]$declared[$name]; Actual = [string]$loaded[$name] })
                    }
                }
            }
        }
    }

    return [pscustomobject]@{
        DeclaredState = $declaredState
        BuiltState    = $builtState
        LoadedState   = $loadedState
        DeclaredCount = $declared.Count
        BuiltCount    = $rootPaths.Count
        LoadedCount   = $loaded.Count
        Diffs         = @($diffs)
        Unrecorded    = @($unrecorded)
    }
}

function Get-ClosureFaceReconciliation {
    <#
    .SYNOPSIS
        副本面双清单对齐（D9）：装配闭包组 vs 派生生产域。
    .DESCRIPTION
        「同一程序集在几个输出根里存在副本」这件事由两份清单描述，且本就不等：
          · 装配闭包组（Get-AssemblyClosureStates，配置驱动）—— 计划层 loadGroupDrift 的取样面；
          · 派生生产域（ProvenanceSets.props，Role=Producer，由引用边 + TargetPath 派生）—— 烘焙同源刷新的取样面。
        差集即「副本漂移在计划层不可见」的域（D9 量级差 20 倍的直接原因）。
        本函数只对齐与量化，不改变任一侧职责：谁为规范源由施工单裁决，裁决后再收缩到一处。
    #>
    param(
        [string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string]$ScopeTable,
        [AllowNull()][object[]]$States = $null
    )

    $statesList = if ($null -ne $States) { @($States) } else { @(Get-AssemblyClosureStates -RepoRoot $RepoRoot -Configuration $Configuration) }

    $toFull = {
        param([string]$p)
        if ([string]::IsNullOrWhiteSpace($p)) { return '' }
        return ([IO.Path]::GetFullPath($p)).TrimEnd('\', '/')
    }

    $closureSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($s in $statesList) {
        $hasFlag = ($null -ne $s.PSObject.Properties['RootExists'])
        if ($hasFlag -and -not [bool]$s.RootExists) { continue }
        $full = & $toFull ([string]$s.Root)
        if ($full -ne '') { [void]$closureSet.Add($full) }
    }

    if ([string]::IsNullOrWhiteSpace($ScopeTable)) {
        $ScopeTable = Join-Path $RepoRoot 'Projects\BuildFramework\Graph\props\ProvenanceSets.props'
    }
    $producerSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $tableReadable = $false
    if (Test-Path -LiteralPath $ScopeTable -PathType Leaf) {
        try {
            [xml]$scopeDoc = Get-Content -LiteralPath $ScopeTable -Raw -Encoding UTF8
            foreach ($node in @($scopeDoc.Project.ItemGroup.ProvenanceScope)) {
                if ($null -eq $node -or [string]$node.Role -ne 'Producer') { continue }
                $rel = ([string]$node.OutputRoot).Replace('$(Configuration)', $Configuration)
                if ([string]::IsNullOrWhiteSpace($rel)) { continue }
                $abs = if ([IO.Path]::IsPathRooted($rel)) { $rel } else { Join-Path $RepoRoot $rel }
                if (-not (Test-Path -LiteralPath $abs -PathType Container)) { continue }
                $full = & $toFull $abs
                if ($full -ne '') { [void]$producerSet.Add($full) }
            }
            $tableReadable = $true
        }
        catch { $tableReadable = $false }
    }

    $onlyProducer = @($producerSet | Where-Object { -not $closureSet.Contains($_) } | Sort-Object)
    $onlyClosure = @($closureSet | Where-Object { -not $producerSet.Contains($_) } | Sort-Object)

    return [pscustomobject]@{
        Schema          = 'closure-face-reconciliation-v1'
        ScopeTable      = $ScopeTable
        TableReadable   = $tableReadable
        ClosureGroups   = $closureSet.Count
        ProducerDomains = $producerSet.Count
        Intersect       = @($closureSet | Where-Object { $producerSet.Contains($_) }).Count
        OnlyProducer    = @($onlyProducer | ForEach-Object { [IO.Path]::GetRelativePath($RepoRoot, $_) })
        OnlyClosure     = @($onlyClosure | ForEach-Object { [IO.Path]::GetRelativePath($RepoRoot, $_) })
        Reconciled      = (($onlyProducer.Count -eq 0) -and ($onlyClosure.Count -eq 0) -and $tableReadable)
    }
}

Export-ModuleMember -Function Get-ClosureRepoRoot, Get-AssemblyClosureConfig, Get-ClosureGroups,
    Get-ClosureGroupState, Get-AssemblyClosureStates, Expand-ClosureRoot, Get-ClosureFunctionLibraryOwnership,
    Get-ClosureDuplicateAssemblyDrift, Test-AssemblyFingerprintSelfTest, Get-ClosureThreeFaceDiff,
    New-ClosureArtifactSnapshot, Read-ClosureArtifactSnapshot, Get-ClosureArtifactSnapshotPath,
    Get-ClosureFaceReconciliation

