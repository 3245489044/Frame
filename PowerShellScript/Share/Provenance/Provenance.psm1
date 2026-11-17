#requires -Version 5.1
<#
.SYNOPSIS
    来源代际判据内核（唯一实现）—— 回答「A 侧记录的摘要与 B 侧当前的摘要是否同源」。

.DESCRIPTION
    同一谓词 `digest(记录侧) == digest(当前侧)` 被三种角色绑定复用：
      SourceToProduct   源集摘要   vs 构建产物自述
      ProductToConsumed 上游产物摘要 vs 消费方记录的 upstream
      ProductToFace     构建产物摘要 vs 运行期装载自述
    本模块只承载「摘要 / 记录读写 / 四态判定 / 声明解析 / 自测」，零业务词：
    禁出现产品名、程序集名、领域路径（域泄漏判 ANTI-FRAME-DOMAIN-LEAK）。

    判据载体 = 内容哈希（排序 + 相对路径 + '\n' 规范化）；禁时间戳/机器名/绝对路径参与摘要
    （INV-P2，判据载体违反 SEP.JudgmentCarrierStructural 即不可复核）。

    四态（⊥ 不压平为 Fresh）：
      Fresh       两侧可得 ∧ 摘要相等
      Stale       两侧可得 ∧ 摘要不等（附 changed[] 前 N 项 + 总项数 + 两侧摘要）
      Unrecorded  任一侧缺失/不可解析（附缺失侧 + provider + 期望生产者）
      Degenerate  两侧解析到同一 provider（判据无区分力 ⇒ 拒绝出结论）

    权威：«axioms:Strategy.SingleImplementation»（同一事实单一实现）
          «axioms:AX.NoSilentOutlet»（⊥ 须可见，禁静默 pass）
          «axioms:SEP.JudgmentCarrierStructural»（判据载体只用结构事实）
#>

$ErrorActionPreference = 'Stop'

$script:ProvenanceSchemaProducer = 'provenance-v1'
$script:ProvenanceSchemaConsumed = 'consumed-v1'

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

function Read-ProvenanceRecord {
    <#
    .SYNOPSIS
        读取并校验来源记录（缺文件/不可解析/缺字段/ schema 不符 ⇒ $null，不猜）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [string]$Schema = '',
        [string[]]$RequiredField = @()
    )

    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path)) { return $null }
    try { $doc = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { return $null }
    if ($null -eq $doc) { return $null }

    if (-not [string]::IsNullOrWhiteSpace($Schema) -and [string]$doc.schema -ne $Schema) { return $null }
    foreach ($field in @($RequiredField)) {
        if ($null -eq $doc.PSObject.Properties[$field]) { return $null }
    }
    return $doc
}

function Write-ProvenanceRecord {
    <#
    .SYNOPSIS
        原子写来源记录（临时文件 + 替换）；唯一写者约定由调用方保证（INV-P1）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Record
    )

    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }

    $json = ($Record | ConvertTo-Json -Depth 8) + "`n"
    $tmp = "$Path.tmp-" + [guid]::NewGuid().ToString('N')
    [System.IO.File]::WriteAllText($tmp, $json, (New-Object System.Text.UTF8Encoding($false)))
    # 覆盖写用 Move-Item -Force（原子替换；File.Replace 的 3 参重载在 pwsh 7 下对 null 备份名报 path empty）
    Move-Item -LiteralPath $tmp -Destination $Path -Force
}

function Test-ProvenanceFreshness {
    <#
    .SYNOPSIS
        四态谓词（纯函数：无 I/O、无写入）。
    .PARAMETER Provider
        两侧载体标识（如目录 / 记录路径）；两侧相等 ⇒ Degenerate（判据无区分力）。
    .OUTPUTS
        { Role; State; Reason; MissingSide; RecordedDigest; CurrentDigest; ChangedCount; Changed[] }
    #>
    param(
        [Parameter(Mandatory = $true)][ValidateSet('SourceToProduct', 'ProductToConsumed', 'ProductToFace')][string]$Role,
        [AllowEmptyString()][string]$RecordedDigest = '',
        [AllowEmptyString()][string]$CurrentDigest = '',
        [AllowEmptyString()][string]$RecordedProvider = '',
        [AllowEmptyString()][string]$CurrentProvider = '',
        [AllowEmptyCollection()][string[]]$Changed = @(),
        [int]$TotalCount = 0
    )

    $result = [ordered]@{
        Role           = $Role
        State          = 'Fresh'
        Reason         = 'aligned'
        MissingSide    = ''
        RecordedDigest = $RecordedDigest
        CurrentDigest  = $CurrentDigest
        ChangedCount   = 0
        Changed        = @()
    }

    if (-not [string]::IsNullOrWhiteSpace($RecordedProvider) -and
        -not [string]::IsNullOrWhiteSpace($CurrentProvider) -and
        [string]::Equals($RecordedProvider, $CurrentProvider, [System.StringComparison]::OrdinalIgnoreCase)) {
        $result.State = 'Degenerate'
        $result.Reason = "same-provider:$RecordedProvider"
        return [pscustomobject]$result
    }

    if ([string]::IsNullOrWhiteSpace($RecordedDigest) -and [string]::IsNullOrWhiteSpace($CurrentDigest)) {
        $result.State = 'Unrecorded'
        $result.Reason = 'both-sides-missing'
        $result.MissingSide = 'recorded,current'
        return [pscustomobject]$result
    }
    if ([string]::IsNullOrWhiteSpace($RecordedDigest)) {
        $result.State = 'Unrecorded'
        $result.Reason = 'recorded-side-missing'
        $result.MissingSide = 'recorded'
        return [pscustomobject]$result
    }
    if ([string]::IsNullOrWhiteSpace($CurrentDigest)) {
        $result.State = 'Unrecorded'
        $result.Reason = 'current-side-missing'
        $result.MissingSide = 'current'
        return [pscustomobject]$result
    }

    if ([string]::Equals($RecordedDigest, $CurrentDigest, [System.StringComparison]::OrdinalIgnoreCase)) {
        return [pscustomobject]$result
    }

    $items = @($Changed | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    $result.State = 'Stale'
    $result.Reason = 'digest-mismatch'
    $result.ChangedCount = if ($TotalCount -gt 0) { $TotalCount } else { $items.Count }
    $result.Changed = @($items | Select-Object -First 8)
    return [pscustomobject]$result
}

function Get-ProvenanceScopes {
    <#
    .SYNOPSIS
        解析声明面（域 / 输入集 / 记录位置 / 消费边来源 / ⊥ 策略）。
    .DESCRIPTION
        声明缺失或不可解析 ⇒ @()（调用方按 ⊥ 处理，禁静默降级为「无域即有域」）。
    #>
    param([Parameter(Mandatory = $true)][string]$DeclarationsPath)

    if (-not (Test-Path -LiteralPath $DeclarationsPath)) { return @() }
    try { $doc = [xml](Get-Content -LiteralPath $DeclarationsPath -Raw) }
    catch { return @() }

    $scopes = [System.Collections.Generic.List[object]]::new()
    foreach ($node in @($doc.Project.ItemGroup.ProvenanceScope)) {
        if ($null -eq $node -or [string]::IsNullOrWhiteSpace([string]$node.Include)) { continue }
        $scopes.Add([pscustomobject]@{
            Scope         = [string]$node.Include
            Role          = [string]$node.Role
            # 域 → 构建目标（可空）：构建编排据此把「陈旧域」收敛为可执行的窄集，不靠域名字面相等。
            BuildTarget   = [string]$node.BuildTarget
            OutputRoot    = [string]$node.OutputRoot
            ProductRoot   = [string]$node.ProductRoot
            Upstream      = [string]$node.Upstream
            Record        = [string]$node.Record
            RecordGlob    = [string]$node.RecordGlob
            InputRoot     = [string]$node.InputRoot
            InputGlob     = [string]$node.InputGlob
            ConsumersFrom = [string]$node.ConsumersFrom
            OnUnrecorded  = [string]$node.OnUnrecorded
        })
    }
    return @($scopes)
}

function New-ProvenanceBuildId {
    <#
    .SYNOPSIS
        构建标识（唯一生成实现）—— `yyyyMMddTHHmmssZ-<4hex>`；只作贯通键，不进摘要。
    #>
    return ([DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + ([guid]::NewGuid().ToString('N').Substring(0, 4)))
}

function Resolve-ProvenanceDeclaredPath {
    <#
    .SYNOPSIS
        展开声明面路径（仅 `$(Configuration)` 一个令牌；相对路径按仓库根解析）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [AllowEmptyString()][string]$Path = '',
        [string]$Configuration = 'Debug'
    )

    if ([string]::IsNullOrWhiteSpace($Path)) { return '' }
    $expanded = $Path.Replace('$(Configuration)', $Configuration)
    if ([System.IO.Path]::IsPathRooted($expanded)) { return $expanded }
    return [System.IO.Path]::GetFullPath((Join-Path $RepoRoot $expanded))
}

function Get-ProvenanceProducerTable {
    <#
    .SYNOPSIS
        解析全部生产者域 → { scope -> { RecordPath, Record, Digest } }（读并校验，缺件 ⇒ Digest=''）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$DeclarationsPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug'
    )

    $table = @{}
    foreach ($s in @(Get-ProvenanceScopes -DeclarationsPath $DeclarationsPath)) {
        $role = if ([string]::IsNullOrWhiteSpace($s.Role)) { 'Producer' } else { $s.Role }
        if ($role -ne 'Producer') { continue }
        $root = Resolve-ProvenanceDeclaredPath -RepoRoot $RepoRoot -Path $s.OutputRoot -Configuration $Configuration
        $recordPath = if ([string]::IsNullOrWhiteSpace($s.Record) -or [string]::IsNullOrWhiteSpace($root)) { '' } else { Join-Path $root $s.Record }
        $doc = $null
        if (-not [string]::IsNullOrWhiteSpace($recordPath)) {
            $doc = Read-ProvenanceRecord -Path $recordPath -Schema 'provenance-v1' -RequiredField @('scope', 'inputDigest')
        }
        $table[$s.Scope] = [pscustomobject]@{
            Scope            = $s.Scope
            RecordPath       = $recordPath
            Record           = $doc
            Digest           = if ($doc) { [string]$doc.inputDigest } else { '' }
            OnUnrecorded     = $s.OnUnrecorded
            DeclarationsPath = $DeclarationsPath
        }
    }
    return $table
}

function Get-ProvenanceDependencyDrift {
    <#
    .SYNOPSIS
        消费记录的逐依赖漂移判定（判据粒度 = 实际链接的二进制，不是域级摘要）。
    .DESCRIPTION
        consumed-v1 的 deps{Name:{path,sha256}} 记录的是本次构建实际链接到的依赖件。
        逐件复算 ⇒ 只有「本消费方真正引用的二进制变了/缺失」才算陈旧；
        域级 inputDigest 的差异只表示上游换代（上游其它工程变了），不构成本消费方陈旧。
        无逐件证据（旧记录 / deps 为空）⇒ Judged=$false（调用方回落域级摘要判定，禁静默判 Fresh）。
    .OUTPUTS
        { Judged; Drift[] }
    #>
    param(
        [Parameter(Mandatory = $true)][AllowNull()]$Record,
        [Parameter(Mandatory = $true)][string]$RepoRoot
    )

    $entries = @()
    if ($null -ne $Record -and $null -ne $Record.deps) { $entries = @($Record.deps.PSObject.Properties) }
    if ($entries.Count -eq 0) { return [pscustomobject]@{ Judged = $false; Drift = @() } }

    $drift = [System.Collections.Generic.List[string]]::new()
    foreach ($prop in $entries) {
        $entry = $prop.Value
        $recorded = $null
        $rel = $null
        if ($entry -is [string]) { $recorded = [string]$entry }
        elseif ($null -ne $entry.sha256) { $recorded = [string]$entry.sha256; $rel = [string]$entry.path }
        if ([string]::IsNullOrWhiteSpace($recorded) -or [string]::IsNullOrWhiteSpace($rel)) { continue }
        # 越根件（框架/引用包 DLL）写侧只保留叶名（无仓库坐标）⇒ 不参与判定（否则恒判「缺失」）。
        if ($rel.IndexOf('/') -lt 0 -and $rel.IndexOf('\') -lt 0) { continue }
        $abs = if ([IO.Path]::IsPathRooted($rel)) { $rel } else { Join-Path $RepoRoot ($rel.Replace('/', '\')) }
        if (-not (Test-Path -LiteralPath $abs)) { $drift.Add(('{0} 缺失（记录指纹 {1}）' -f $rel, $recorded)); continue }
        $actual = Get-ProvenanceFileHash -Path $abs
        if ($actual -ne $recorded) { $drift.Add(('{0} 内容已变（记录 {1} / 实际 {2}）' -f $rel, $recorded, $actual)) }
    }
    return [pscustomobject]@{ Judged = $true; Drift = @($drift) }
}

function Test-ProvenanceConsumerAlignment {
    <#
    .SYNOPSIS
        消费者记录 ↔ 生产者当前记录 的对齐判定（唯一实现；启动门与验证门共用）。
    .DESCRIPTION
        对每个声明为 Consumer（有 Upstream）的域，扫描 RecordGlob（默认 *.consumed.json），
        逐条比对 `upstream[].digest` 与生产者记录 `inputDigest`；四态由 Test-ProvenanceFreshness 给出。
        无记录 / 记录不可解析 / 上游记录缺失 ⇒ Unrecorded（附缺失侧 + 期望写者）。
    .OUTPUTS
        { Producers; Rows[] }；Rows[] = { Scope, Name, RecordPath, State, Reason, MissingSide, RecordedDigest, CurrentDigest, Evidence[] }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$DeclarationsPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string[]]$Scope = @()
    )

    $producers = Get-ProvenanceProducerTable -DeclarationsPath $DeclarationsPath -RepoRoot $RepoRoot -Configuration $Configuration
    $rows = [System.Collections.Generic.List[object]]::new()

    foreach ($c in @(Get-ProvenanceScopes -DeclarationsPath $DeclarationsPath)) {
        if ([string]::IsNullOrWhiteSpace($c.Upstream)) { continue }
        if ($Scope.Count -gt 0 -and ($Scope -notcontains $c.Scope)) { continue }

        $productRoot = Resolve-ProvenanceDeclaredPath -RepoRoot $RepoRoot -Path $c.ProductRoot -Configuration $Configuration
        $glob = if ([string]::IsNullOrWhiteSpace($c.RecordGlob)) { '*.consumed.json' } else { $c.RecordGlob }
        $records = @()
        if (-not [string]::IsNullOrWhiteSpace($productRoot) -and (Test-Path -LiteralPath $productRoot)) {
            $records = @(Get-ChildItem -LiteralPath $productRoot -Filter $glob -File -Recurse -ErrorAction SilentlyContinue | Sort-Object FullName)
        }

        if ($records.Count -eq 0) {
            $rows.Add([pscustomobject]@{
                Scope = $c.Scope; Name = $c.Scope; RecordPath = $productRoot
                State = 'Unrecorded'; Reason = 'no-consumed-record'; MissingSide = 'recorded'
                RecordedDigest = ''; CurrentDigest = [string]$producers[$c.Upstream].Digest
                Evidence = @(('期望写者=消费方构建（{0}）; 声明面={1}' -f $glob, $DeclarationsPath))
            })
            continue
        }

        foreach ($rec in $records) {
            $doc = Read-ProvenanceRecord -Path $rec.FullName -Schema 'consumed-v1' -RequiredField @('assembly', 'upstream')
            if ($null -eq $doc) {
                $rows.Add([pscustomobject]@{
                    Scope = $c.Scope; Name = [System.IO.Path]::GetFileNameWithoutExtension($rec.Name); RecordPath = $rec.FullName
                    State = 'Unrecorded'; Reason = 'consumed-record-unparsable'; MissingSide = 'recorded'
                    RecordedDigest = ''; CurrentDigest = ''
                    Evidence = @(('记录不可解析/缺字段（schema=consumed-v1）: {0}' -f $rec.FullName))
                })
                continue
            }

            $upstreams = @($doc.upstream)
            if ($upstreams.Count -eq 0) {
                $rows.Add([pscustomobject]@{
                    Scope = $c.Scope; Name = [string]$doc.assembly; RecordPath = $rec.FullName
                    State = 'Unrecorded'; Reason = 'upstream-empty'; MissingSide = 'recorded'
                    RecordedDigest = ''; CurrentDigest = ''
                    Evidence = @('consumed.upstream 为空（未记录上游域）')
                })
                continue
            }

            foreach ($up in $upstreams) {
                $upScope = [string]$up.scope
                $producer = $producers[$upScope]
                if ($null -eq $producer -or [string]::IsNullOrWhiteSpace($producer.Digest)) {
                    $producerPath = if ($producer) { $producer.RecordPath } else { '(未声明)' }
                    $rows.Add([pscustomobject]@{
                        Scope = $c.Scope; Name = [string]$doc.assembly; RecordPath = $rec.FullName
                        State = 'Unrecorded'; Reason = 'producer-record-missing'; MissingSide = 'current'
                        RecordedDigest = [string]$up.digest; CurrentDigest = ''
                        Evidence = @(('生产者记录缺失/不可解析: scope={0} path={1} 期望写者=烘焙' -f $upScope, $producerPath))
                    })
                    continue
                }
                $fp = Test-ProvenanceFreshness -Role 'ProductToConsumed' `
                    -RecordedDigest ([string]$up.digest) -CurrentDigest ([string]$producer.Digest) `
                    -RecordedProvider $rec.FullName -CurrentProvider $producer.RecordPath
                $state = [string]$fp.State; $reason = [string]$fp.Reason
                $evidence = @($fp.Changed | ForEach-Object { [string]$_ })
                # 判据粒度 = 实际链接的二进制（deps 逐件摘要）：域级 inputDigest 换代不等于本消费方陈旧
                # （上游其它工程变了、本工程引用的件没变 ⇒ 旧判据会造出「假跨代」并触发无谓重建）。
                if ($state -in @('Fresh', 'Stale')) {
                    $dep = Get-ProvenanceDependencyDrift -Record $doc -RepoRoot $RepoRoot
                    if ($dep.Judged) {
                        $evidence = @($dep.Drift)
                        if (@($dep.Drift).Count -eq 0) { $state = 'Fresh'; $reason = 'deps-aligned' }
                        else { $state = 'Stale'; $reason = 'deps-digest-mismatch' }
                    }
                }
                $rows.Add([pscustomobject]@{
                    Scope = $c.Scope; Name = [string]$doc.assembly; RecordPath = $rec.FullName
                    State = $state; Reason = $reason; MissingSide = $fp.MissingSide
                    RecordedDigest = $fp.RecordedDigest; CurrentDigest = $fp.CurrentDigest
                    Evidence = $evidence
                })
            }
        }
    }

    return [pscustomobject]@{ Producers = $producers; Rows = @($rows) }
}

function Test-ProvenanceSourceToProduct {
    <#
    .SYNOPSIS
        源 → 产物 的对齐判定（唯一实现；替代 manifest 的 mtime `fresh` 标志）。
    .DESCRIPTION
        记录侧 = provenance.json 的 `inputDigest` / `entries`（构建时出具）；
        当前侧 = 按记录自述的 `inputFiles[]` 复算输入摘要，并按 `outputs{}` 逐件复算产物摘要。
        任一不符 ⇒ Stale（附 changed[]）；记录缺失 ⇒ Unrecorded（附期望写者）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$DeclarationsPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string]$Scope = 'frame-csharp',
        # 内容索引（缓存）路径；空 = 全量复算。
        [string]$IndexPath = '',
        [switch]$FullHash,
        # 显式记录路径（调用方已定位记录时用它，避免声明面与执行点各解一次）。
        [string]$ProvenancePath = ''
    )

    $producer = (Get-ProvenanceProducerTable -DeclarationsPath $DeclarationsPath -RepoRoot $RepoRoot -Configuration $Configuration)[$Scope]
    if ($null -eq $producer) {
        return [pscustomobject]@{
            Scope = $Scope; State = 'Unrecorded'; Reason = 'scope-undeclared'; MissingSide = 'recorded'
            RecordedDigest = ''; CurrentDigest = ''; ChangedCount = 0; Changed = @()
            Evidence = @(('声明面未登记域: {0}（{1}）' -f $Scope, $DeclarationsPath)); RecordPath = ''
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($ProvenancePath)) {
        $override = Read-ProvenanceRecord -Path $ProvenancePath -Schema 'provenance-v1' -RequiredField @('scope', 'inputDigest')
        if ($null -ne $override) {
            $producer = [pscustomobject]@{
                Scope            = $producer.Scope
                RecordPath       = $ProvenancePath
                Record           = $override
                Digest           = [string]$override.inputDigest
                OnUnrecorded     = $producer.OnUnrecorded
                DeclarationsPath = $producer.DeclarationsPath
            }
        }
    }
    if ($null -eq $producer.Record) {
        return [pscustomobject]@{
            Scope = $Scope; State = 'Unrecorded'; Reason = 'producer-record-missing'; MissingSide = 'recorded'
            RecordedDigest = ''; CurrentDigest = ''; ChangedCount = 0; Changed = @()
            Evidence = @(('期望写者=烘焙；路径={0}' -f $producer.RecordPath)); RecordPath = $producer.RecordPath
        }
    }

    $doc = $producer.Record
    $inputRel = @($doc.inputFiles)
    $currentInput = ''
    if ($inputRel.Count -gt 0) {
        $abs = foreach ($rel in $inputRel) {
            if ([string]::IsNullOrWhiteSpace([string]$rel)) { continue }
            Join-Path $RepoRoot ([string]$rel).Replace('/', '\')
        }
        $currentInput = if ([string]::IsNullOrWhiteSpace($IndexPath)) {
            Get-ProvenanceDigest -BasePath $RepoRoot -Path @($abs)
        }
        else {
            Get-ProvenanceIndexedDigest -BasePath $RepoRoot -Path @($abs) -IndexPath $IndexPath -FullHash:$FullHash
        }
    }

    $fp = Test-ProvenanceFreshness -Role 'SourceToProduct' -RecordedDigest ([string]$doc.inputDigest) -CurrentDigest $currentInput `
        -RecordedProvider $producer.RecordPath -CurrentProvider ($RepoRoot + '::inputs')

    $changed = [System.Collections.Generic.List[string]]::new()
    foreach ($c in @($fp.Changed)) { $changed.Add([string]$c) }

    # 产物侧：按记录自述的 name→相对路径 复算，逐件比对 entries（被替换/回退即换代）。
    $outputRel = $doc.outputs
    if ($null -ne $outputRel) {
        foreach ($p in @($outputRel.PSObject.Properties)) {
            $name = [string]$p.Name
            $path = Join-Path $RepoRoot ([string]$p.Value).Replace('/', '\')
            $expected = ''
            if ($null -ne $doc.entries -and $null -ne $doc.entries.PSObject.Properties[$name]) {
                $expected = [string]$doc.entries.PSObject.Properties[$name].Value
            }
            if ([string]::IsNullOrWhiteSpace($expected)) { continue }
            $actual = ''
            if (Test-Path -LiteralPath $path) { $actual = Get-ProvenanceFileHash -Path $path }
            if ($actual -ne $expected) { $changed.Add($name) }
        }
    }

    $state = $fp.State
    $reason = $fp.Reason
    if ($state -eq 'Fresh' -and $changed.Count -gt 0) {
        $state = 'Stale'
        $reason = 'output-digest-mismatch'
    }

    return [pscustomobject]@{
        Scope = $Scope; State = $state; Reason = $reason; MissingSide = $fp.MissingSide
        RecordedDigest = [string]$doc.inputDigest; CurrentDigest = $currentInput
        ChangedCount = $changed.Count; Changed = @($changed | Select-Object -First 8)
        Evidence = @(); RecordPath = $producer.RecordPath
    }
}

function Invoke-ProvenanceSelfTest {
    <#
    .SYNOPSIS
        判据自证：摘要稳定性 + 四态各 1 正 / 1 负（注入违规必红）。
    .OUTPUTS
        { Passed; Failed; Cases[] }
    #>
    param([string]$FixtureRoot = '')

    $cases = [System.Collections.Generic.List[object]]::new()
    $ownFixture = [string]::IsNullOrWhiteSpace($FixtureRoot)
    $root = if ($ownFixture) { Join-Path ([System.IO.Path]::GetTempPath()) ('provenance-selftest-' + [guid]::NewGuid().ToString('N')) } else { $FixtureRoot }
    if (-not (Test-Path -LiteralPath $root)) { New-Item -ItemType Directory -Path $root -Force | Out-Null }

    function Add-ProvenanceCase([string]$Id, [bool]$Ok, [string]$Note) {
        $cases.Add([pscustomobject]@{ Id = $Id; Ok = $Ok; Note = $Note })
    }

    try {
        $dirA = Join-Path $root 'a'
        $dirB = Join-Path $root 'b'
        foreach ($d in @($dirA, $dirB)) { if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null } }
        [System.IO.File]::WriteAllText((Join-Path $dirA 'x.dll'), 'alpha')
        [System.IO.File]::WriteAllText((Join-Path $dirB 'x.dll'), 'alpha')

        # D1 摘要只由内容决定：同内容同摘要（相对路径基准不同也必须相同）。
        $dA = Get-ProvenanceDigest -BasePath $dirA
        $dB = Get-ProvenanceDigest -BasePath $dirB
        Add-ProvenanceCase 'D1-same-content-same-digest' ([bool]($dA -and $dA -eq $dB)) "a=$dA b=$dB"

        # D2 负对照：内容变化必换摘要。
        [System.IO.File]::WriteAllText((Join-Path $dirB 'x.dll'), 'beta')
        $dB2 = Get-ProvenanceDigest -BasePath $dirB
        Add-ProvenanceCase 'D2-content-change-changes-digest' ([bool]($dA -ne $dB2)) "a=$dA b2=$dB2"

        # D3 不读时间戳：只改 mtime 摘要不变。
        [System.IO.File]::WriteAllText((Join-Path $dirB 'x.dll'), 'alpha')
        (Get-Item -LiteralPath (Join-Path $dirB 'x.dll')).LastWriteTimeUtc = [DateTime]::UtcNow.AddDays(2)
        $dB3 = Get-ProvenanceDigest -BasePath $dirB
        Add-ProvenanceCase 'D3-mtime-ignored' ([bool]($dA -eq $dB3)) "a=$dA b3=$dB3"

        # I1..I3 内容索引：与全量摘要逐字一致；内容变化必换摘要（索引只加速，不承担判定）。
        $indexPath = Join-Path $root 'index.json'
        $indexed1 = Get-ProvenanceIndexedDigest -BasePath $dirB -Path @(Join-Path $dirB 'x.dll') -IndexPath $indexPath
        Add-ProvenanceCase 'I1-indexed-equals-full' ([bool]($indexed1 -and $indexed1 -eq $dB3)) "indexed=$indexed1 full=$dB3"
        [System.IO.File]::WriteAllText((Join-Path $dirB 'x.dll'), 'gamma')
        $indexed2 = Get-ProvenanceIndexedDigest -BasePath $dirB -Path @(Join-Path $dirB 'x.dll') -IndexPath $indexPath
        Add-ProvenanceCase 'I2-indexed-change-detected' ([bool]($indexed2 -ne $indexed1)) "i1=$indexed1 i2=$indexed2"
        $indexed3 = Get-ProvenanceIndexedDigest -BasePath $dirB -Path @(Join-Path $dirB 'x.dll') -IndexPath $indexPath -FullHash
        Add-ProvenanceCase 'I3-fullhash-equals-indexed' ([bool]($indexed3 -eq $indexed2)) "i2=$indexed2 i3=$indexed3"

        # F1..F4 四态各 1 正 + 1 负。
        $fresh = Test-ProvenanceFreshness -Role 'SourceToProduct' -RecordedDigest 'aa' -CurrentDigest 'aa' -RecordedProvider 'p1' -CurrentProvider 'p2'
        Add-ProvenanceCase 'F1-fresh-positive' ([bool]($fresh.State -eq 'Fresh')) "state=$($fresh.State)"
        $freshNegative = Test-ProvenanceFreshness -Role 'SourceToProduct' -RecordedDigest 'aa' -CurrentDigest 'bb' -RecordedProvider 'p1' -CurrentProvider 'p2'
        Add-ProvenanceCase 'F1-fresh-negative' ([bool]($freshNegative.State -eq 'Stale')) "state=$($freshNegative.State)"

        $stale = Test-ProvenanceFreshness -Role 'ProductToConsumed' -RecordedDigest 'aa' -CurrentDigest 'bb' -Changed @('A', 'B') -TotalCount 2
        Add-ProvenanceCase 'F2-stale-positive' ([bool]($stale.State -eq 'Stale' -and $stale.ChangedCount -eq 2)) "state=$($stale.State) changed=$($stale.ChangedCount)"
        $staleNegative = Test-ProvenanceFreshness -Role 'ProductToConsumed' -RecordedDigest 'aa' -CurrentDigest 'aa'
        Add-ProvenanceCase 'F2-stale-negative' ([bool]($staleNegative.State -eq 'Fresh')) "state=$($staleNegative.State)"

        $unrecorded = Test-ProvenanceFreshness -Role 'ProductToConsumed' -RecordedDigest '' -CurrentDigest 'bb'
        Add-ProvenanceCase 'F3-unrecorded-positive' ([bool]($unrecorded.State -eq 'Unrecorded' -and $unrecorded.MissingSide -eq 'recorded')) "state=$($unrecorded.State) side=$($unrecorded.MissingSide)"
        $unrecordedNegative = Test-ProvenanceFreshness -Role 'ProductToConsumed' -RecordedDigest 'bb' -CurrentDigest 'bb'
        Add-ProvenanceCase 'F3-unrecorded-negative' ([bool]($unrecordedNegative.State -ne 'Unrecorded')) "state=$($unrecordedNegative.State)"

        $degenerate = Test-ProvenanceFreshness -Role 'ProductToFace' -RecordedDigest 'aa' -CurrentDigest 'aa' -RecordedProvider 'same' -CurrentProvider 'same'
        Add-ProvenanceCase 'F4-degenerate-positive' ([bool]($degenerate.State -eq 'Degenerate')) "state=$($degenerate.State)"
        $degenerateNegative = Test-ProvenanceFreshness -Role 'ProductToFace' -RecordedDigest 'aa' -CurrentDigest 'aa' -RecordedProvider 'a' -CurrentProvider 'b'
        Add-ProvenanceCase 'F4-degenerate-negative' ([bool]($degenerateNegative.State -ne 'Degenerate')) "state=$($degenerateNegative.State)"

        # R1/R2 记录读写往返 + 缺字段不可解析。
        $recordPath = Join-Path $root 'record.json'
        Write-ProvenanceRecord -Path $recordPath -Record ([ordered]@{ schema = $script:ProvenanceSchemaProducer; scope = 'selftest'; inputDigest = 'aa' })
        $readBack = Read-ProvenanceRecord -Path $recordPath -Schema $script:ProvenanceSchemaProducer -RequiredField @('scope', 'inputDigest')
        Add-ProvenanceCase 'R1-record-roundtrip' ([bool]($null -ne $readBack -and [string]$readBack.inputDigest -eq 'aa')) 'write/read'
        $missingField = Read-ProvenanceRecord -Path $recordPath -Schema $script:ProvenanceSchemaProducer -RequiredField @('outputDigest')
        Add-ProvenanceCase 'R2-missing-field-null' ([bool]($null -eq $missingField)) '缺字段必须 $null'

        # A1..A3 对齐判据（声明驱动）正/负对照：同代 ⇒ Fresh；换代 ⇒ Stale；删记录 ⇒ Unrecorded。
        $prodDir = Join-Path $root 'prod'
        $consDir = Join-Path $root 'cons'
        foreach ($d in @($prodDir, $consDir)) { if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null } }
        $declPath = Join-Path $root 'ProvenanceSets.props'
        $decl = @"
<Project>
  <ItemGroup>
    <ProvenanceScope Include="p" Role="Producer">
      <OutputRoot>$(Join-Path $root 'prod')</OutputRoot>
      <Record>provenance.json</Record>
      <OnUnrecorded>Fail</OnUnrecorded>
    </ProvenanceScope>
    <ProvenanceScope Include="c" Role="Consumer" Upstream="p">
      <ProductRoot>$(Join-Path $root 'cons')</ProductRoot>
      <RecordGlob>*.consumed.json</RecordGlob>
      <ConsumersFrom>BuildTargetMap</ConsumersFrom>
      <OnUnrecorded>Fail</OnUnrecorded>
    </ProvenanceScope>
  </ItemGroup>
</Project>
"@
        [System.IO.File]::WriteAllText($declPath, $decl)
        Write-ProvenanceRecord -Path (Join-Path $prodDir 'provenance.json') -Record ([ordered]@{
            schema = $script:ProvenanceSchemaProducer; scope = 'p'; buildId = 'b1'; inputDigest = 'aa'; outputDigest = 'oo'
            entryCount = 0; entries = [ordered]@{}; inputFiles = @(); outputs = [ordered]@{}
        })
        $consPath = Join-Path $consDir 'x.consumed.json'
        Write-ProvenanceRecord -Path $consPath -Record ([ordered]@{
            schema = $script:ProvenanceSchemaConsumed; assembly = 'x'; buildId = 'b1'
            upstream = @([ordered]@{ scope = 'p'; digest = 'aa'; recordPath = 'r' }); deps = [ordered]@{}; depCount = 0
        })
        $aligned = Test-ProvenanceConsumerAlignment -DeclarationsPath $declPath -RepoRoot $root
        Add-ProvenanceCase 'A1-alignment-fresh' ([bool](@($aligned.Rows | Where-Object { $_.State -eq 'Fresh' }).Count -ge 1)) '同代 ⇒ Fresh'
        Write-ProvenanceRecord -Path $consPath -Record ([ordered]@{
            schema = $script:ProvenanceSchemaConsumed; assembly = 'x'; buildId = 'b1'
            upstream = @([ordered]@{ scope = 'p'; digest = 'bb'; recordPath = 'r' }); deps = [ordered]@{}; depCount = 0
        })
        $staleAlign = Test-ProvenanceConsumerAlignment -DeclarationsPath $declPath -RepoRoot $root
        Add-ProvenanceCase 'A2-alignment-stale' ([bool](@($staleAlign.Rows | Where-Object { $_.State -eq 'Stale' }).Count -ge 1)) '换代 ⇒ Stale'
        Remove-Item -LiteralPath $consPath -Force
        $unrecordedAlign = Test-ProvenanceConsumerAlignment -DeclarationsPath $declPath -RepoRoot $root
        Add-ProvenanceCase 'A3-alignment-unrecorded' ([bool](@($unrecordedAlign.Rows | Where-Object { $_.State -eq 'Unrecorded' }).Count -ge 1)) '无记录 ⇒ Unrecorded'
    }
    finally {
        if ($ownFixture -and (Test-Path -LiteralPath $root)) { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
    }

    $failed = @($cases | Where-Object { -not $_.Ok })
    return [pscustomobject]@{
        Passed = ($failed.Count -eq 0)
        Failed = $failed.Count
        Cases  = @($cases)
    }
}

Export-ModuleMember -Function Get-ProvenanceSha256Text, Get-ProvenanceFileHash, Get-ProvenanceDigest,
    Get-ProvenanceQuickHash, Read-ProvenanceIndex, Write-ProvenanceIndex, Get-ProvenanceIndexedFileHashes,
    Get-ProvenanceIndexedDigest,
    Read-ProvenanceRecord, Write-ProvenanceRecord, Test-ProvenanceFreshness, Get-ProvenanceScopes,
    Get-ProvenanceRelativePath, New-ProvenanceBuildId, Resolve-ProvenanceDeclaredPath,
    Get-ProvenanceProducerTable, Test-ProvenanceConsumerAlignment, Test-ProvenanceSourceToProduct,
    Invoke-ProvenanceSelfTest
