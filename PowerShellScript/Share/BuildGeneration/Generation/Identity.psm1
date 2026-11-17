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

function Get-ProvenanceSha256Text {
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string]$Text)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Text)) }
    finally { $sha.Dispose() }
    return (-join ($hash | ForEach-Object { $_.ToString('x2') }))
}

function Get-ProvenanceFileHash {
    param([Parameter(Mandatory = $true)][string]$Path)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        try { $hash = $sha.ComputeHash($stream) }
        finally { $stream.Dispose() }
    }
    finally { $sha.Dispose() }
    return (-join ($hash | ForEach-Object { $_.ToString('x2') }))
}

function Get-ProvenanceRelativePath {
    param(
        [Parameter(Mandatory = $true)][string]$BasePath,
        [Parameter(Mandatory = $true)][string]$FullPath
    )

    $base = [System.IO.Path]::GetFullPath($BasePath).TrimEnd([char[]]@('\', '/'))
    $full = [System.IO.Path]::GetFullPath($FullPath)
    $prefix = $base + [System.IO.Path]::DirectorySeparatorChar
    if ($full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        $rel = $full.Substring($prefix.Length)
    }
    else {
        # 越根文件只保留叶名：绝对路径参与摘要即跨机不可复算（INV-P2）。
        $rel = [System.IO.Path]::GetFileName($full)
    }
    return $rel.Replace('\', '/')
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

    $files = [System.Collections.Generic.List[string]]::new()
    $roots = if ($Path.Count -gt 0) { @($Path) } elseif ([System.IO.Directory]::Exists($BasePath)) { @($BasePath) } else { @() }

    foreach ($p in $roots) {
        if ([string]::IsNullOrWhiteSpace($p)) { continue }
        if ([System.IO.Directory]::Exists($p)) {
            $options = [System.IO.SearchOption]::TopDirectoryOnly
            if ($Recurse) { $options = [System.IO.SearchOption]::AllDirectories }
            foreach ($f in @($Filter | ForEach-Object { [System.IO.Directory]::GetFiles($p, $_, $options) })) {
                if ($f) { $files.Add([System.IO.Path]::GetFullPath($f)) }
            }
        }
        elseif ([System.IO.File]::Exists($p)) {
            $files.Add([System.IO.Path]::GetFullPath($p))
        }
    }

    if ($files.Count -eq 0) { return '' }

    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($f in ($files | Sort-Object -Unique)) {
        $lines.Add((Get-ProvenanceRelativePath -BasePath $BasePath -FullPath $f) + '|' + (Get-ProvenanceFileHash -Path $f))
    }
    $lines.Sort([System.StringComparer]::Ordinal)
    return (Get-ProvenanceSha256Text -Text ($lines -join "`n"))
}

function Get-ProvenanceQuickHash {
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
    #>
    param([Parameter(Mandatory = $true)][string]$Path)

    $index = @{}
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $index }
    try { $doc = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { return $index }
    if ($null -eq $doc -or [string]$doc.schema -ne 'provenance-index-v1' -or $null -eq $doc.entries) { return $index }
    foreach ($p in @($doc.entries.PSObject.Properties)) { $index[[string]$p.Name] = $p.Value }
    return $index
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
}

function Get-ProvenanceIndexedFileHashes {
    <#
    .SYNOPSIS
        内容索引加速的**逐文件**摘要表（与 Get-ProvenanceDigest 同一阶梯、同一 sha256）。
    .DESCRIPTION
        判定阶梯：length+mtimeUtc 未变 → 复用 sha256；否则算 quick（首尾 64KB + 长度）；
        quick 未变 → 复用 sha256；quick 变 → 唯一全量读（算 sha256）。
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
    if ($files.Count -eq 0) { return [pscustomobject]@{ Entries = $next; Count = 0 } }

    $index = @{}
    if (-not $FullHash) { $index = Read-ProvenanceIndex -Path $IndexPath }

    foreach ($f in ($files | Sort-Object -Unique)) {
        $rel = Get-ProvenanceRelativePath -BasePath $BasePath -FullPath $f
        $info = New-Object System.IO.FileInfo($f)
        $length = [int64]$info.Length
        $mtime = $info.LastWriteTimeUtc.ToString('o')
        $cached = $index[$rel]
        $hash = ''
        $quick = ''
        if (-not $FullHash -and $null -ne $cached -and [int64]$cached.length -eq $length) {
            if ([string]$cached.mtimeUtc -eq $mtime -and -not [string]::IsNullOrWhiteSpace([string]$cached.sha256)) {
                $hash = [string]$cached.sha256
                $quick = [string]$cached.quick
            }
        }
        if ([string]::IsNullOrWhiteSpace($quick)) { $quick = Get-ProvenanceQuickHash -Path $f }
        if ([string]::IsNullOrWhiteSpace($hash) -and -not $FullHash -and $null -ne $cached -and
            [string]$cached.quick -eq $quick -and -not [string]::IsNullOrWhiteSpace([string]$cached.sha256)) {
            $hash = [string]$cached.sha256
        }
        if ([string]::IsNullOrWhiteSpace($hash)) { $hash = Get-ProvenanceFileHash -Path $f }

        $next[$rel] = [ordered]@{ length = $length; mtimeUtc = $mtime; quick = $quick; sha256 = $hash }
    }

    # 索引是缓存：写入失败不得改变判定结果（回落到本次全量结果）。
    try { Write-ProvenanceIndex -Path $IndexPath -Entries $next } catch { }
    return [pscustomobject]@{ Entries = $next; Count = $next.Count }
}

function Get-ProvenanceIndexedDigest {
    <#
    .SYNOPSIS
        内容索引加速的摘要（与 Get-ProvenanceDigest 逐字同构：同一行格式 / 同一排序 / 同一 sha256）。
    .DESCRIPTION
        阶梯唯一实现 = Get-ProvenanceIndexedFileHashes（本函数只做行归一与总摘要）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$BasePath,
        [AllowEmptyCollection()][string[]]$Path = @(),
        [Parameter(Mandatory = $true)][string]$IndexPath,
        [switch]$FullHash
    )

    $hashes = Get-ProvenanceIndexedFileHashes -BasePath $BasePath -Path $Path -IndexPath $IndexPath -FullHash:$FullHash
    if ($null -eq $hashes -or [int]$hashes.Count -eq 0) { return '' }

    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($rel in @($hashes.Entries.Keys)) { $lines.Add(([string]$rel) + '|' + [string]$hashes.Entries[$rel].sha256) }
    $lines.Sort([System.StringComparer]::Ordinal)
    return (Get-ProvenanceSha256Text -Text ($lines -join "`n"))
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

Export-ModuleMember -Function Get-ProvenanceSha256Text, Get-ProvenanceFileHash, Get-ProvenanceRelativePath,
    Get-ProvenanceDigest, Get-ProvenanceQuickHash, Read-ProvenanceIndex, Write-ProvenanceIndex,
    Get-ProvenanceIndexedFileHashes, Get-ProvenanceIndexedDigest, New-ProvenanceBuildId,
    Get-GenerationToolchainId, Get-GenerationIdentityHash, Test-GenerationSame
