#requires -Version 5.1
<#
.SYNOPSIS
    世代身份（Generation Identity）—— 摘要 + 世代标识的唯一实现。

.DESCRIPTION
    身份判据（B2b）：
      Generation(scope) = H(sourceDigest, configuration, toolchain)
      SameGen(a,b)      ⇔ Generation(a) = Generation(b)
    产物字节降级为「装载面证据」(Reproducible)，不参与身份。

    摘要载体 = 内容哈希（排序 + 相对路径 + '\n' 规范化）；禁时间戳/机器名/绝对路径
    （«axioms:SEP.JudgmentCarrierStructural»，INV-P2）。
#>

# 内容身份单源：本件只保留公开名与域语义，哈希/路径/摘要实现 = Fingerprint.psm1。
# 无 -Force：复用 facade 已加载的同一实例，禁重载顶掉调用方（D-08）。
Import-Module (Join-Path $PSScriptRoot 'Fingerprint.psm1') -DisableNameChecking

# 内容索引的进程内记忆（唯一读点 = Read-ProvenanceIndex；写入方刷新）：路径 → { Stamp; Index }。
$script:ProvenanceIndexMemo = @{}

function Get-ProvenanceSha256Text {
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string]$Text)

    return (Get-FingerprintTextHash -Text $Text)
}

function Get-ProvenanceRelativePath {
    param(
        [Parameter(Mandatory = $true)][string]$BasePath,
        [Parameter(Mandatory = $true)][string]$FullPath
    )

    # 越根文件只保留叶名：绝对路径参与摘要即跨机不可复算（INV-P2）。
    return (Get-FingerprintRelativePath -BasePath $BasePath -FullPath $FullPath)
}

function ConvertTo-ProvenanceMtimeTicks {
    <#
    .SYNOPSIS
        时间戳归一（唯一实现）：把索引/快照里读回的 mtime 统一成 UTC ticks 再比较。
    .DESCRIPTION
        判据载体必须是同一类型：`ConvertFrom-Json` 会把 ISO 串自动转成 [DateTime]，
        直接 `[string]` 化后与 `ToString('o')` 永不相等（实测 9099/9099 全不等 ⇒ 快路径失效）。
        本函数接受 [DateTime] / 数值 ticks / ISO 字符串，统一返回 UTC ticks；不可解析 ⇒ -1。
    #>
    param([AllowNull()]$Value)

    if ($null -eq $Value) { return [int64]-1 }
    if ($Value -is [datetime]) { return ([datetime]$Value).ToUniversalTime().Ticks }
    if ($Value -is [int64] -or $Value -is [int] -or $Value -is [long] -or $Value -is [double] -or $Value -is [decimal]) {
        return [int64]$Value
    }
    $text = ([string]$Value).Trim()
    if ($text -eq '') { return [int64]-1 }
    $parsed = [datetime]::MinValue
    if ([datetime]::TryParse($text, [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind, [ref]$parsed)) {
        return $parsed.ToUniversalTime().Ticks
    }
    return [int64]-1
}

function Get-ProvenanceDigest {
    <#
    .SYNOPSIS
        内容哈希摘要（唯一摘要实现）。
    .PARAMETER BasePath
        相对路径基准（摘要内不含绝对路径）。
    .PARAMETER Path
        显式文件/目录集合；目录按 -Filter 展开（-Recurse 可递归）。缺省 = BasePath 全量递归。
    .PARAMETER Filter
        目录展开过滤器（默认 '*'）。
    .PARAMETER Recurse
        目录递归展开。
    .OUTPUTS
        小写十六进制 SHA256；文件集为空 ⇒ ''（不可判定，调用方不得当作「相等」）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$BasePath,
        [AllowEmptyCollection()][string[]]$Path = @(),
        [string[]]$Filter = @('*'),
        [switch]$Recurse
    )

    return (Get-FingerprintSetDigest -BasePath $BasePath -Path $Path -Filter $Filter -Recurse:$Recurse)
}

function Get-ProvenanceQuickFingerprint {
    <#
    .SYNOPSIS
        快速指纹（首尾各 64KB + 长度）—— 只用于「是否值得复算 sha256」的判定，不参与摘要。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [int]$WindowBytes = 65536
    )

    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    try {
        $length = $stream.Length
        $take = [int][Math]::Min([int64]$WindowBytes, $length)
        $buffer = [byte[]]::new($take * 2)
        if ($take -gt 0) {
            [void]$stream.Read($buffer, 0, $take)
            if ($length -gt $take) {
                [void]$stream.Seek(-[int64]$take, [System.IO.SeekOrigin]::End)
                [void]$stream.Read($buffer, $take, $take)
            }
        }
        $prefix = [System.Text.Encoding]::ASCII.GetBytes(("{0}:{1}:" -f $length, $take))
        $mem = [System.IO.MemoryStream]::new()
        try {
            $mem.Write($prefix, 0, $prefix.Length)
            $mem.Write($buffer, 0, $take * 2)
            $sha = [System.Security.Cryptography.SHA256]::Create()
            try { $hash = $sha.ComputeHash($mem.ToArray()) }
            finally { $sha.Dispose() }
        }
        finally { $mem.Dispose() }
    }
    finally { $stream.Dispose() }
    return (-join ($hash | ForEach-Object { $_.ToString('x2') }))
}

function Read-ProvenanceIndex {
    <#
    .SYNOPSIS
        读取内容索引（缓存）；缺件/不可解析 ⇒ 空表（命中失败即全量重算，索引不承担判定）。
    .DESCRIPTION
        3.86MB / 10k 条目的索引解析实测 ~1.2s，而同一构建里会被读 2–3 次（本函数自身 + 写回前的合并 + 调用方再合并）。
        按「路径 + 长度 + mtimeTicks」做进程内记忆：文件未变即复用已解析表；写入方（Write-ProvenanceIndex）负责刷新记忆，
        记忆失效判据与文件系统一致 ⇒ 不会把旧索引当成当前索引。
    #>
    param([Parameter(Mandatory = $true)][string]$Path)

    $full = [IO.Path]::GetFullPath($Path)
    $stamp = Get-ProvenanceIndexStamp -Path $full
    $memo = $script:ProvenanceIndexMemo[$full]
    if ($null -ne $memo -and [string]$memo.Stamp -eq $stamp) { return $memo.Index }

    $index = @{}
    if ($stamp -ne 'missing') {
        # -AsHashtable：同一 3.8MB 索引实测 476ms vs 738ms（且 mtimeTicks 保持 Int64，免 DateTime 归一）。
        try { $doc = Get-Content -LiteralPath $full -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable }
        catch { $doc = $null }
        if ($null -ne $doc -and [string]$doc['schema'] -eq 'provenance-index-v1' -and $null -ne $doc['entries']) {
            $entries = $doc['entries']
            if ($entries -is [System.Collections.IDictionary]) {
                foreach ($k in @($entries.Keys)) { $index[[string]$k] = $entries[$k] }
            }
            else {
                foreach ($p in @($entries.PSObject.Properties)) { $index[[string]$p.Name] = $p.Value }
            }
        }
    }
    $script:ProvenanceIndexMemo[$full] = [pscustomobject]@{ Stamp = $stamp; Index = $index }
    return $index
}

function Get-ProvenanceIndexStamp {
    # 索引记忆的失效判据唯一实现（长度 + mtimeTicks）；缺件/不可读 = 'missing'。
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        $info = [IO.FileInfo]::new($Path)
        if (-not $info.Exists) { return 'missing' }
        return ('{0}|{1}' -f [int64]$info.Length, [int64]$info.LastWriteTimeUtc.Ticks)
    }
    catch { return 'unknown' }
}

function Write-ProvenanceIndex {
    <#
    .SYNOPSIS
        原子写内容索引（临时文件 + 替换）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Entries
    )

    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $doc = [ordered]@{
        schema       = 'provenance-index-v1'
        generatedUtc = [DateTime]::UtcNow.ToString('o')
        count        = $Entries.Count
        entries      = $Entries
    }
    $json = ($doc | ConvertTo-Json -Depth 6) + "`n"
    $tmp = "$Path.tmp-" + [guid]::NewGuid().ToString('N')
    [System.IO.File]::WriteAllText($tmp, $json, (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $tmp -Destination $Path -Force
    # 记忆随写刷新（同一进程内后续读取直接命中，不再解析 3.8MB）。
    $full = [IO.Path]::GetFullPath($Path)
    $script:ProvenanceIndexMemo[$full] = [pscustomobject]@{
        Stamp = (Get-ProvenanceIndexStamp -Path $full); Index = $Entries
    }
}

function Get-ProvenanceIndexedFileHashes {
    <#
    .SYNOPSIS
        内容索引加速的**逐文件**摘要表（与 Get-ProvenanceDigest 同一阶梯、同一 sha256）。
    .DESCRIPTION
        判定阶梯：length+mtimeTicks 未变 → 复用 sha256；否则重新计算完整 sha256。
        quick（首尾 64KB + 长度）只保留为观测字段，不能证明文件中间内容未变，
        因而不得作为免全量哈希或复用旧 sha256 的依据。
        -FullHash 绕过缓存（怀疑索引与内容不一致时的唯一复算手段），并重建索引。
    .OUTPUTS
        PSCustomObject { Entries = 有序表(rel → {length,mtimeUtc,quick,sha256}); Count }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$BasePath,
        [AllowEmptyCollection()][string[]]$Path = @(),
        [Parameter(Mandatory = $true)][string]$IndexPath,
        [switch]$FullHash
    )

    $files = [System.Collections.Generic.List[string]]::new()
    foreach ($p in @($Path)) {
        if ([string]::IsNullOrWhiteSpace($p)) { continue }
        if ([System.IO.File]::Exists($p)) { $files.Add([System.IO.Path]::GetFullPath($p)) }
        elseif ([System.IO.Directory]::Exists($p)) {
            foreach ($f in [System.IO.Directory]::GetFiles($p, '*', [System.IO.SearchOption]::AllDirectories)) {
                $files.Add([System.IO.Path]::GetFullPath($f))
            }
        }
    }

    $next = [ordered]@{}
    # 命中账（判据载体：用于「索引键/时间戳是否仍一致」的可见化；统计只增不改判定）。
    $hits = 0
    $quickHits = 0
    $hashed = 0
    if ($files.Count -eq 0) {
        return [pscustomobject]@{ Entries = $next; Count = 0; Hits = 0; QuickHits = 0; Hashed = 0; Misses = 0 }
    }

    $index = @{}
    if (-not $FullHash) { $index = Read-ProvenanceIndex -Path $IndexPath }

    foreach ($f in ($files | Sort-Object -Unique)) {
        $rel = Get-ProvenanceRelativePath -BasePath $BasePath -FullPath $f
        # 直接用构造器（New-Object 走 cmdlet 绑定，5514 件实测多付 ~55ms）。
        $info = [System.IO.FileInfo]::new($f)
        $length = [int64]$info.Length
        $mtimeTicks = [int64]$info.LastWriteTimeUtc.Ticks
        $mtime = $info.LastWriteTimeUtc.ToString('o')
        $cached = $index[$rel]
        $hash = ''
        $quick = ''
        $fromIndex = $false
        if (-not $FullHash -and $null -ne $cached -and [int64]$cached.length -eq $length) {
            # 时间戳按 ticks 比较（ConvertFrom-Json 会把 ISO 串转成 DateTime；字符串比较恒不等）。
            # 数值已是 ticks（v3 索引形态）⇒ 直取；非数值（旧索引 mtimeUtc 串）才走归一函数。
            $rawTicks = $cached.mtimeTicks
            $cachedTicks = ConvertTo-ProvenanceMtimeTicks -Value $rawTicks
            if ($cachedTicks -lt 0) { $cachedTicks = ConvertTo-ProvenanceMtimeTicks -Value $cached.mtimeUtc }
            if ($cachedTicks -eq $mtimeTicks -and -not [string]::IsNullOrWhiteSpace([string]$cached.sha256)) {
                $hash = [string]$cached.sha256
                $quick = [string]$cached.quick
                $fromIndex = $true
            }
        }
        # quick 只是观测字段（不参与判定：见本文档「quick 不能证明中间内容未变」）：
        # 索引命中且未记录 quick 时不为此重新读文件（272 次首尾读取实测数百 ms，纯观测无收益）。
        if ([string]::IsNullOrWhiteSpace($quick) -and -not $fromIndex) { $quick = Get-ProvenanceQuickFingerprint -Path $f }
        if ([string]::IsNullOrWhiteSpace($hash)) { $hash = Get-ContentHash -Path $f }
        if ($fromIndex) { $hits++ } else { $hashed++ }

        $next[$rel] = [ordered]@{ length = $length; mtimeUtc = $mtime; mtimeTicks = $mtimeTicks; quick = $quick; sha256 = $hash }
    }

    # 索引是缓存：写入失败不得改变判定结果（回落到本次全量结果）。
    # 合并写（子集不得截断既有条目）：本函数在计划链路里会被不同粒度调用
    # （探针 161 件 / 快照 3655 件 / 烘焙清单全量），覆盖式写会把同批文件的既有摘要整片抹掉
    # ⇒ 下一次调用全量重算（实测 2026-11-29：hits=11 / misses=3655 / hashed=3655）。
    # -FullHash 的语义 = 重建索引（独占写），保持覆盖。
    # 新算条目极少时不写回：合并写 = 解析 3.8MB + 序列化 3.8MB（实测 ~2.9s），
    # 而重算这几十个小文件只要几十 ms ⇒ 只在小批量时跳过（判据只看 hashed 计数，不涉判定）。
    try {
        if ($FullHash) {
            Write-ProvenanceIndex -Path $IndexPath -Entries $next
        }
        elseif ($hashed -ge 64 -or -not (Test-Path -LiteralPath $IndexPath -PathType Leaf)) {
            $merged = Read-ProvenanceIndex -Path $IndexPath
            foreach ($k in @($next.Keys)) { $merged[[string]$k] = $next[$k] }
            Write-ProvenanceIndex -Path $IndexPath -Entries $merged
        }
    }
    catch { }
    return [pscustomobject]@{
        Entries   = $next
        Count     = $next.Count
        Hits      = $hits
        QuickHits = $quickHits
        Hashed    = $hashed
        # miss = 未能按 ticks 复用而执行全量 SHA256；QuickHits 保留为兼容观测字段，恒为 0。
        Misses    = $hashed
    }
}

function ConvertTo-ProvenanceDigestFromEntries {
    <#
    .SYNOPSIS
        摘要表 → 集合摘要（零 IO；与 Get-ProvenanceDigest 逐字同构：rel|sha 行 + Ordinal 排序 + SHA256）。
    .DESCRIPTION
        行归一唯一实现：Get-ProvenanceIndexedDigest（整表）与 Get-ProvenanceDigestFromHashes（子集）都走这里，
        禁在批量场景另写一套字符串拼接（否则摘要口径漂移）。
    #>
    param([Parameter(Mandatory = $true)][System.Collections.IDictionary]$Entries)

    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($rel in @($Entries.Keys)) {
        $entry = $Entries[$rel]
        if ($null -eq $entry -or [string]::IsNullOrWhiteSpace([string]$entry.sha256)) { continue }
        $lines.Add([string]$rel + '|' + [string]$entry.sha256)
    }
    if ($lines.Count -eq 0) { return '' }
    $lines.Sort([System.StringComparer]::Ordinal)
    return (Get-ProvenanceSha256Text -Text ($lines -join "`n"))
}

function Get-ProvenanceDigestFromHashes {
    <#
    .SYNOPSIS
        用「已算好的逐文件摘要表」对指定文件子集归一为集合摘要（零 IO）。
    .DESCRIPTION
        批量场景（烘焙清单按程序集聚合）：索引只读一次、哈希只算一次，随后每个子集纯内存归一。
        禁为每个子集重复 Read-ProvenanceIndex（167 个子集 × 整表读写会成为新的瓶颈）。
    .PARAMETER Hashes
        rel → { sha256 } 字典（键口径 = Get-ProvenanceRelativePath）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$BasePath,
        [AllowEmptyCollection()][string[]]$Path = @(),
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Hashes
    )

    $selected = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($p in @($Path)) {
        if ([string]::IsNullOrWhiteSpace([string]$p)) { continue }
        $full = [System.IO.Path]::GetFullPath([string]$p)
        if (-not [System.IO.File]::Exists($full)) { continue }
        [void]$selected.Add((Get-ProvenanceRelativePath -BasePath $BasePath -FullPath $full))
    }
    $subset = @{}
    # 遍历子集查表（O(|Path|)）；禁遍历整表筛子集（167 子集 × 数千条目会成为新瓶颈）。
    foreach ($rel in @($selected)) {
        if ($Hashes.Contains([string]$rel)) { $subset[[string]$rel] = $Hashes[[string]$rel] }
    }
    return (ConvertTo-ProvenanceDigestFromEntries -Entries $subset)
}

function Get-ProvenanceIndexedDigest {
    <#
    .SYNOPSIS
        内容索引加速的摘要（与 Get-ProvenanceDigest 逐字同构：同一行格式 / 同一排序 / 同一 sha256）。
    .DESCRIPTION
        阶梯唯一实现 = Get-ProvenanceIndexedFileHashes（本函数只做行归一与总摘要）。
        -Hashes 给出时零 IO（调用方已一次性算好 union 摘要表，用于按程序集切子集）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$BasePath,
        [AllowEmptyCollection()][string[]]$Path = @(),
        # 无 -Hashes 时必给的索引路径；-Hashes 给出时不读盘。
        [string]$IndexPath = '',
        [switch]$FullHash,
        [AllowNull()][System.Collections.IDictionary]$Hashes = $null
    )

    if ($null -ne $Hashes) {
        return (Get-ProvenanceDigestFromHashes -BasePath $BasePath -Path $Path -Hashes $Hashes)
    }
    if ([string]::IsNullOrWhiteSpace($IndexPath)) {
        throw 'Get-ProvenanceIndexedDigest：未给 -Hashes 时必须提供 -IndexPath（禁静默降级为无缓存摘要）'
    }
    $bundle = Get-ProvenanceIndexedFileHashes -BasePath $BasePath -Path $Path -IndexPath $IndexPath -FullHash:$FullHash
    if ($null -eq $bundle -or [int]$bundle.Count -eq 0) { return '' }
    # 整表语义：索引已按 Path 展开（含目录），这里直接对结果表归一。
    return (ConvertTo-ProvenanceDigestFromEntries -Entries $bundle.Entries)
}

function New-ProvenanceBuildId {
    <#
    .SYNOPSIS
        构建标识（唯一生成实现）—— `yyyyMMddTHHmmssZ-<4hex>`；只作贯通键，不进摘要。
    #>
    return ([DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + ([guid]::NewGuid().ToString('N').Substring(0, 4)))
}

function Get-GenerationToolchainId {
    <#
    .SYNOPSIS
        工具链标识（结构化、跨机一致）：取 global.json 声明的 SDK 版本。
    .DESCRIPTION
        不读本机 dotnet 版本（跨机不可复算）；未声明 ⇒ 'unspecified'（仍是确定值，不猜）。
    #>
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $globalJson = Join-Path $RepoRoot 'global.json'
    if (-not (Test-Path -LiteralPath $globalJson -PathType Leaf)) { return 'unspecified' }
    try { $doc = Get-Content -LiteralPath $globalJson -Raw -Encoding UTF8 | ConvertFrom-Json } catch { return 'unspecified' }
    $version = [string]$doc.sdk.version
    if ([string]::IsNullOrWhiteSpace($version)) { return 'unspecified' }
    $rollForward = [string]$doc.sdk.rollForward
    if ([string]::IsNullOrWhiteSpace($rollForward)) { return ('sdk:' + $version) }
    return ('sdk:{0}/{1}' -f $version, $rollForward)
}

function Get-GenerationIdentityHash {
    <#
    .SYNOPSIS
        世代标识（唯一实现）：H(sourceDigest, configuration, toolchain)。
    .OUTPUTS
        小写十六进制 SHA256；sourceDigest 为空 ⇒ ''（不可判定，禁当作「同代」）。
    #>
    param(
        [AllowEmptyString()][string]$SourceDigest = '',
        [string]$Configuration = 'Debug',
        [string]$ToolchainId = 'unspecified'
    )

    if ([string]::IsNullOrWhiteSpace($SourceDigest)) { return '' }
    $material = 'generation-identity-v1|{0}|{1}|{2}' -f $SourceDigest, $Configuration, $ToolchainId
    return (Get-ProvenanceSha256Text -Text $material)
}

function Test-GenerationSame {
    <#
    .SYNOPSIS
        身份判据（纯函数）：两侧世代标识相等且均非空。
    #>
    param(
        [AllowEmptyString()][string]$RecordedGeneration = '',
        [AllowEmptyString()][string]$CurrentGeneration = ''
    )

    if ([string]::IsNullOrWhiteSpace($RecordedGeneration) -or [string]::IsNullOrWhiteSpace($CurrentGeneration)) { return $false }
    return [string]::Equals($RecordedGeneration, $CurrentGeneration, [System.StringComparison]::OrdinalIgnoreCase)
}

function New-GenerationRecord {
    <#
    .SYNOPSIS
        生产代记录（唯一构造点）：schema 字面量只在本函数出现，其余写者一律复用它。
    .DESCRIPTION
        为什么：来源域记录由多个域写者产出，若各写一份 schema 字面量 ⇒ 「同事实多实现」，
        且 schema 升级必然漂移（门禁 S3 会判「generation-v2 写点 > 1」）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Scope,
        [AllowEmptyString()][string]$Generation = '',
        [AllowEmptyString()][string]$SourceDigest = '',
        [string]$Toolchain = 'unspecified',
        [AllowEmptyString()][string]$BuildId = '',
        [System.Collections.IDictionary]$Artifacts = $null,
        [AllowEmptyCollection()][string[]]$Inputs = @(),
        [System.Collections.IDictionary]$Extra = $null
    )

    $doc = [ordered]@{
        schema       = 'generation-v2'
        scope        = [string]$Scope
        generation   = [string]$Generation
        sourceDigest = [string]$SourceDigest
        toolchain    = [string]$Toolchain
        buildId      = [string]$BuildId
        artifacts    = $(if ($null -ne $Artifacts) { $Artifacts } else { [ordered]@{} })
        inputs       = @($Inputs)
    }
    if ($null -ne $Extra) {
        foreach ($key in @($Extra.Keys)) {
            if ([string]::IsNullOrWhiteSpace([string]$key)) { continue }
            $doc[[string]$key] = $Extra[$key]
        }
    }
    return $doc
}

Export-ModuleMember -Function Get-ProvenanceSha256Text, Get-ProvenanceRelativePath,
    New-GenerationRecord,
    ConvertTo-ProvenanceMtimeTicks,
    Get-ProvenanceDigest, Get-ProvenanceQuickFingerprint, Read-ProvenanceIndex, Write-ProvenanceIndex,
    Get-ProvenanceIndexedFileHashes, Get-ProvenanceIndexedDigest, Get-ProvenanceDigestFromHashes, New-ProvenanceBuildId,
    Get-GenerationToolchainId, Get-GenerationIdentityHash, Test-GenerationSame
