#requires -Version 5.1
<#
.SYNOPSIS
    内容身份通用内核 —— 内容哈希 / 仓库相对路径 / 剪枝枚举 / 文件集指纹（含增量缓存）。

.DESCRIPTION
    同一事实（内容身份）的唯一实现：
      · 文件/文本 SHA256（小写 hex；禁 mtime/机器名/绝对路径进入摘要）；
      · 仓库相对路径（越根取叶名，统一 '/' 分隔）；
      · 目录剪枝枚举（排除段名命中即不入栈）；
      · 文件集指纹（`rel=hash` 排序聚合，可带增量缓存）。

    缓存只省重算，不承担判据：命中依据 = (相对路径, 长度, 最后写入 UTC ticks)；
    未命中才读内容算 SHA256。缓存格式 version=2（setFp/aggregate/files），兼容读取旧扁平表。

    约束：本件零领域词（守卫 Check-FrameDomainLeak / Check-ProvenanceSingle）。
#>

function Get-FingerprintTextHash {
    <#
    .SYNOPSIS
        文本 → 小写十六进制 SHA256。
    #>
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string]$Text)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Text)) }
    finally { $sha.Dispose() }

    $sb = New-Object System.Text.StringBuilder 64
    foreach ($b in $hash) { [void]$sb.Append($b.ToString('x2')) }
    return $sb.ToString()
}

function Get-FingerprintFileHash {
    <#
    .SYNOPSIS
        文件内容 → 小写十六进制 SHA256（共享读打开，允许并发写/删）。
    #>
    param([Parameter(Mandatory = $true)][string]$Path)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::Open(
            $Path,
            [System.IO.FileMode]::Open,
            [System.IO.FileAccess]::Read,
            ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
        try { $bytes = $sha.ComputeHash($stream) } finally { $stream.Dispose() }
    }
    finally { $sha.Dispose() }

    $sb = New-Object System.Text.StringBuilder 64
    foreach ($b in $bytes) { [void]$sb.Append($b.ToString('x2')) }
    return $sb.ToString()
}

function Get-FingerprintRelativePath {
    <#
    .SYNOPSIS
        绝对路径 → 相对 BasePath 的路径（'/' 分隔）；越根只保留叶名（跨机可复算）。
    #>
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
        $rel = [System.IO.Path]::GetFileName($full)
    }
    return $rel.Replace('\', '/')
}

function Get-FingerprintFiles {
    <#
    .SYNOPSIS
        目录递归枚举（剪枝）：排除段名命中即不入栈；只保留扩展名白名单。
    .PARAMETER Extensions
        扩展名（带不带 '.' 均可，统一归一为 '.ext'）。
    .PARAMETER ExcludeDirectoryNames
        目录段名黑名单（不区分大小写）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string[]]$Extensions,
        [string[]]$ExcludeDirectoryNames = @()
    )

    if (-not (Test-Path -LiteralPath $Root)) { return @() }

    $allowed = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($e in @($Extensions)) {
        if ([string]::IsNullOrWhiteSpace([string]$e)) { continue }
        $v = [string]$e
        if (-not $v.StartsWith('.')) { $v = '.' + $v }
        [void]$allowed.Add($v)
    }
    $excluded = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($d in @($ExcludeDirectoryNames)) {
        if (-not [string]::IsNullOrWhiteSpace([string]$d)) { [void]$excluded.Add([string]$d) }
    }

    $result = New-Object 'System.Collections.Generic.List[System.IO.FileInfo]'
    $stack = New-Object 'System.Collections.Generic.Stack[System.IO.DirectoryInfo]'
    $stack.Push((New-Object System.IO.DirectoryInfo $Root))
    while ($stack.Count -gt 0) {
        $dir = $stack.Pop()
        try {
            foreach ($sub in $dir.EnumerateDirectories()) {
                if ($excluded.Contains($sub.Name)) { continue }
                $stack.Push($sub)
            }
        }
        catch { }
        try {
            foreach ($f in $dir.EnumerateFiles()) {
                if (-not $allowed.Contains($f.Extension)) { continue }
                $result.Add($f)
            }
        }
        catch { }
    }
    return $result.ToArray()
}

function Get-FingerprintSetDigest {
    <#
    .SYNOPSIS
        文件集摘要：`rel|hash` 行排序后取 SHA256（无缓存；供来源世代/清单判据复用）。
    .PARAMETER Path
        显式文件/目录集合；目录按 -Filter 展开（-Recurse 可递归）。缺省 = BasePath 全量递归。
    .OUTPUTS
        小写 hex；文件集为空 ⇒ ''（不可判定，调用方不得当作相等）。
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
        $lines.Add((Get-FingerprintRelativePath -BasePath $BasePath -FullPath $f) + '|' + (Get-FingerprintFileHash -Path $f))
    }
    $lines.Sort([System.StringComparer]::Ordinal)
    return (Get-FingerprintTextHash -Text ($lines -join "`n"))
}

function Get-FingerprintAggregate {
    <#
    .SYNOPSIS
        文件集指纹（增量缓存）：按「相对路径=文件SHA256」排序后取 SHA256。
    .PARAMETER CachePath
        增量哈希缓存路径（JSON）。空 ⇒ 全量重算。
    .OUTPUTS
        小写 hex；文件集为空 ⇒ ''。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][System.IO.FileInfo[]]$Files,
        [Parameter(Mandatory = $true)][string]$BasePath,
        [string]$CachePath = ''
    )

    if (@($Files).Count -eq 0) { return '' }

    $cache = @{}
    $cachedAggregate = ''
    $cachedSetFp = ''
    if ($CachePath -and (Test-Path -LiteralPath $CachePath)) {
        try {
            $raw = Get-Content -LiteralPath $CachePath -Raw | ConvertFrom-Json
            if ($null -ne $raw.PSObject.Properties['files']) {
                foreach ($p in $raw.files.PSObject.Properties) { $cache[$p.Name] = $p.Value }
                $cachedAggregate = [string]$raw.aggregate
                $cachedSetFp = [string]$raw.setFp
            }
            else {
                # 旧格式（扁平 map）：本次按缓存命中读取，写出时升级为 version=2。
                foreach ($p in $raw.PSObject.Properties) { $cache[$p.Name] = $p.Value }
            }
        }
        catch { $cache = @{}; $cachedAggregate = ''; $cachedSetFp = '' }
    }

    $dirty = $false
    $rels = New-Object 'System.Collections.Generic.List[string]'
    $entries = New-Object 'System.Collections.Generic.List[string]'
    foreach ($f in $Files) {
        $rel = Get-FingerprintRelativePath -BasePath $BasePath -FullPath $f.FullName
        $rels.Add($rel)
        $size = [long]$f.Length
        $ticks = [long]$f.LastWriteTimeUtc.Ticks
        $c = $cache[$rel]
        if ($null -ne $c -and [long]$c.size -eq $size -and [long]$c.ticks -eq $ticks) {
            $entries.Add($rel + '=' + [string]$c.hash)
        }
        else {
            $h = Get-FingerprintFileHash -Path $f.FullName
            $cache[$rel] = [pscustomobject]@{ size = $size; ticks = $ticks; hash = $h }
            $entries.Add($rel + '=' + $h)
            $dirty = $true
        }
    }

    # 文件集合指纹：集合未变 ∧ 无未命中 ⇒ 直接返回缓存聚合值（零排序、零拼装）。
    $setFp = Get-FingerprintTextHash -Text ((@($rels.ToArray()) | Sort-Object) -join "`n")
    if (-not $dirty -and $cachedAggregate -and [string]::Equals($cachedSetFp, $setFp, [StringComparison]::Ordinal)) {
        return $cachedAggregate
    }

    $fp = Get-FingerprintTextHash -Text ((@($entries.ToArray()) | Sort-Object) -join "`n")

    if ($CachePath -and ($dirty -or -not [string]::Equals($cachedAggregate, $fp, [StringComparison]::Ordinal))) {
        try {
            $dir = Split-Path -Parent $CachePath
            if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            $fileNode = [ordered]@{}
            foreach ($k in ($cache.Keys | Sort-Object)) {
                $fileNode[$k] = @{ size = $cache[$k].size; ticks = $cache[$k].ticks; hash = $cache[$k].hash }
            }
            $doc = [ordered]@{ version = 2; setFp = $setFp; aggregate = $fp; files = $fileNode }
            $tmp = '{0}.tmp-{1}' -f $CachePath, $PID
            ($doc | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath $tmp -Encoding UTF8
            Move-Item -LiteralPath $tmp -Destination $CachePath -Force
        }
        catch { Write-Warning ("[Fingerprint] 写文件哈希缓存失败（不阻断）：{0}" -f $_.Exception.Message) }
    }

    return $fp
}

Export-ModuleMember -Function Get-FingerprintTextHash, Get-FingerprintFileHash, Get-FingerprintRelativePath,
    Get-FingerprintFiles, Get-FingerprintSetDigest, Get-FingerprintAggregate
