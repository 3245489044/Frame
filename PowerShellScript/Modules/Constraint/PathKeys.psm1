#requires -Version 5.1
<#
.SYNOPSIS
    PathKeys —— 门禁/约束/棘轮的**语义路径键**解析单一真源（path-key-v1）。

.DESCRIPTION
    解决的问题：棘轮基线以「文件精确路径」为登记键，目录一移，旧键匹配不到 ⇒ 存量债被静默豁免，
    门禁照绿但不判。本模块把登记键改为语义身份，并由**一个解析器**解析成当前物理路径。

    键语法（path-key-v1）：
      · ns:<Namespace>/<FileStem>.cs   —— 棘轮基线条目的默认键。namespace 不随目录移动变化，
        故它对目录重分类天然稳定；解析靠「namespace + 文件名」索引，缺失/歧义均 fail-closed。
      · mod:<Project>/<rel>            —— 模块内相对路径。模块根由 Frame\CsharpPrj\modules.json 解析
        （整模块搬家只需改 modules.json 一处，不必改登记面）。
      · dir:<MapKey>/<rel>             —— 目录作用域，根由 DirectoryMap（directory-map.json）解析。
      · any:<dir-scope>/**/*.<ext>      —— 目录内按类型枚举。
      · 无前缀 <repo-relative>          —— 兼容旧登记；**必须存在**，缺失即失败（不留静默过渡期）。

    失败语义（fail-closed）：
      · 解析不到 / 解析出多个候选 / 销账后复活 / 销账条目缺字段 ⇒ 返回 Fatal，
        调用门禁必须 exit 2（不可判定），不得 exit 0 或 1。
      · 真实违规仍由原门禁判据产出 exit 1。

    销账：
      · 基线的 WriteOffs 按**原物理路径**登记，必须写全 OriginalPath / Kind(GONE|DEPRECATED_ONLY) /
        Gate / Date / Reason。
      · 销账后不得复活：原路径重新出现，或任一当前基线键解析回原路径 ⇒ Fatal。
      · _pathkey-ledger.json 记录「曾登记过的键」；基线键减少但未销账 ⇒ Fatal（防悄悄删键）。

    复用（未新造并行体系）：
      · 目录映射：DirectoryMap.Get-MappedPath（directory-map.json 单源）。
      · 模块根：Frame\CsharpPrj\modules.json（既有模块清单单源）。
      · 源文件枚举/注释剥离：调用方传入文件清单（ConstraintWall / GateFileIndex 既有面）。
#>

$script:ModuleRootCache = @{}
$script:IndexCache = @{}

function Import-PathKeyDirectoryMap
{
    if (Get-Command Get-MappedPath -ErrorAction SilentlyContinue) { return }
    $p = Join-Path $PSScriptRoot '..\..\PScriptManager\Framework\DirectoryMap.psm1'
    if (-not (Test-Path -LiteralPath $p)) { throw "PathKeys: 缺目录映射模块 $p" }
    Import-Module -Name $p -Force -DisableNameChecking
}

function ConvertTo-PathKeyPosix
{
    param([Parameter(Mandatory = $true)][string]$Path)
    return ($Path -replace '\\', '/')
}

function Get-PathKeyFileNamespaces
{
    <#
    .SYNOPSIS
        提取源文件的全部 namespace（排序去重）。索引与非 CF-W 登记面清扫共用同一实现，防两份正则漂移。
    #>
    param([Parameter(Mandatory = $true)][string]$Path)
    $text = [IO.File]::ReadAllText($Path)
    return @([regex]::Matches($text, '(?m)^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)\s*[;{]') |
            ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
}

function Get-PathKeyRelative
{
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Path
    )
    $full = [IO.Path]::GetFullPath($Path)
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if (-not $full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { return (ConvertTo-PathKeyPosix $full) }
    return (ConvertTo-PathKeyPosix $full.Substring($rootFull.Length))
}

<#
.SYNOPSIS
    模块清单（Project → 仓库相对目录，posix、无尾斜杠）；源 = Frame\CsharpPrj\modules.json。
#>
function Get-PathKeyModuleRoots
{
    param([Parameter(Mandatory = $true)][string]$Root)

    $key = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    if ($script:ModuleRootCache.ContainsKey($key)) { return $script:ModuleRootCache[$key] }

    $manifest = Join-Path $Root 'Frame\CsharpPrj\modules.json'
    if (-not (Test-Path -LiteralPath $manifest)) { throw "PathKeys: 缺模块清单 $manifest（模块根不可解析 ⇒ 拒绝假绿）" }
    $data = Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json

    $map = @{}
    $list = [System.Collections.Generic.List[object]]::new()
    foreach ($prop in $data.projects.PSObject.Properties)
    {
        $csproj = ([string]$prop.Value) -replace '\\', '/'
        $dir = ($csproj -split '/')[0..(($csproj -split '/').Count - 2)] -join '/'
        $relRoot = "Frame/CsharpPrj/$dir"
        $map[[string]$prop.Name] = $relRoot
        $list.Add([pscustomobject]@{ Project = [string]$prop.Name; RelRoot = $relRoot })
    }
    $ordered = @($list | Sort-Object { $_.RelRoot.Length } -Descending)
    $result = [pscustomobject]@{ ByProject = $map; ByLongestRoot = $ordered }
    $script:ModuleRootCache[$key] = $result
    return $result
}

function Resolve-PathKeyRoot
{
    <#
    .SYNOPSIS
        解析 dir: / mod: / 旧物理路径 的**目录或文件**绝对路径（不做存在性判断以外的事）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Key
    )

    if ($Key -match '^dir:(?<map>[A-Za-z0-9_]+)(?:/(?<rel>.+))?$')
    {
        Import-PathKeyDirectoryMap
        $mapKey = $Matches['map']
        $rel = [string]$Matches['rel']
        $base = Get-MappedPath -Key $mapKey
        $full = if ($rel) { Join-Path $base ($rel -replace '/', '\') } else { $base }
        return [pscustomobject]@{ Kind = 'dir'; FullPath = $full; RelativePath = (Get-PathKeyRelative -Root $Root -Path $full) }
    }

    if ($Key -match '^mod:(?<project>[A-Za-z0-9_.]+)(?:/(?<rel>.+))?$')
    {
        $modules = Get-PathKeyModuleRoots -Root $Root
        $project = $Matches['project']
        if (-not $modules.ByProject.ContainsKey($project)) { throw "PathKeys: modules.json 无此模块 '$project'（$Key）" }
        $relRoot = $modules.ByProject[$project]
        $rel = if ($Matches['rel']) { "$relRoot/$($Matches['rel'])" } else { $relRoot }
        $full = Join-Path $Root ($rel -replace '/', '\')
        return [pscustomobject]@{ Kind = 'mod'; FullPath = $full; RelativePath = $rel }
    }

    if ($Key -match '^[a-z]+:')
    {
        throw "PathKeys: 不可用于目录作用域的键 '$Key'（ns:/any: 只能用于文件/枚举解析）"
    }

    # 旧式仓库相对路径：必须存在（由调用方判存在性；此处只给出坐标）。
    $full = Join-Path $Root ($Key -replace '/', '\')
    return [pscustomobject]@{ Kind = 'path'; FullPath = $full; RelativePath = (ConvertTo-PathKeyPosix $Key) }
}

<#
.SYNOPSIS
    枚举 any:<dir-scope>/**/*.<ext> 的文件（不存在/空集 ⇒ 抛，禁空转通过）。
#>
function Resolve-PathKeyScope
{
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Key
    )

    if ($Key -notmatch '^any:(?<scope>.+?)/\*\*/\*\.(?<ext>[A-Za-z0-9]+)$')
    {
        $resolved = Resolve-PathKeyRoot -Root $Root -Key $Key
        if (-not (Test-Path -LiteralPath $resolved.FullPath -PathType Container))
        {
            throw "PathKeys: 扫描目录不存在 '$Key' → $($resolved.RelativePath)（判据无标的 ⇒ 拒绝假绿）"
        }
        return @([pscustomobject]@{
                Key          = $Key
                RelativePath = $resolved.RelativePath
                FullPath     = $resolved.FullPath
                IsScope      = $false
            })
    }

    $scopeKey = 'dir:' + $Matches['scope']
    $ext = '.' + $Matches['ext']
    $resolved = Resolve-PathKeyRoot -Root $Root -Key $scopeKey
    if (-not (Test-Path -LiteralPath $resolved.FullPath -PathType Container))
    {
        throw "PathKeys: 枚举根不存在 '$scopeKey' → $($resolved.RelativePath)（判据无标的 ⇒ 拒绝假绿）"
    }
    return @([pscustomobject]@{
            Key          = $Key
            RelativePath = $resolved.RelativePath
            FullPath     = $resolved.FullPath
            IsScope      = $true
            Extension    = $ext
        })
}

<#
.SYNOPSIS
    从一组源文件构造「物理路径 ↔ 语义键」索引（一个文件一条记录）。
.DESCRIPTION
    · NsKey = ns:<文件首个/唯一 namespace>/<文件名>；namespace 缺失或多值 ⇒ NsKey=$null（不可用）。
    · ModKey = mod:<Project>/<模块内相对路径>；不在任何模块根下 ⇒ ModKey=$null。
    · 调用方必须传入**扫描面文件清单**（与门禁实际扫描同源），避免索引面与判据面漂移。
#>
function New-PathKeyIndex
{
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Files
    )

    $modules = Get-PathKeyModuleRoots -Root $Root
    $entries = @{}
    $ns = @{}
    $dupes = @{}

    foreach ($file in @($Files))
    {
        if ([string]::IsNullOrWhiteSpace($file)) { continue }
        $full = if ([IO.Path]::IsPathRooted($file)) { $file } else { Join-Path $Root ($file -replace '/', '\') }
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }
        $rel = Get-PathKeyRelative -Root $Root -Path $full
        if ($entries.ContainsKey($rel)) { continue }

        $stem = [IO.Path]::GetFileName($rel)
        $namespaces = @(Get-PathKeyFileNamespaces -Path $full)

        $nsKey = $null
        if ($namespaces.Count -eq 1) { $nsKey = "ns:$($namespaces[0])/$stem" }

        $modKey = $null
        foreach ($m in @($modules.ByLongestRoot))
        {
            if ($rel.StartsWith($m.RelRoot + '/', [StringComparison]::OrdinalIgnoreCase))
            {
                $modRel = $rel.Substring($m.RelRoot.Length + 1)
                $modKey = "mod:$($m.Project)/$modRel"
                break
            }
        }

        $entry = [pscustomobject]@{
            Relative   = $rel
            FullPath   = $full
            Namespace  = if ($namespaces.Count -eq 1) { $namespaces[0] } else { '' }
            NsKey      = $nsKey
            ModKey     = $modKey
            Namespaces = $namespaces
        }
        $entries[$rel] = $entry

        if ($nsKey)
        {
            if (-not $ns.ContainsKey($nsKey)) { $ns[$nsKey] = [System.Collections.Generic.List[string]]::new() }
            $ns[$nsKey].Add($rel)
        }
    }

    foreach ($k in @($ns.Keys))
    {
        if ($ns[$k].Count -gt 1) { $dupes[$k] = @($ns[$k]) }
    }

    return [pscustomobject]@{
        Root      = $Root
        Entries   = $entries
        Ns        = $ns
        Ambiguous = $dupes
    }
}

<#
.SYNOPSIS
    物理文件 → 规范键（优先 ns:，其次 mod:；都不行 ⇒ 抛，禁静默降级）。
#>
function ConvertTo-PathKey
{
    param(
        [Parameter(Mandatory = $true)]$Index,
        [Parameter(Mandatory = $true)][string]$RelativePath
    )
    $rel = ConvertTo-PathKeyPosix $RelativePath
    if (-not $Index.Entries.ContainsKey($rel)) { throw "PathKeys: 文件不在本次扫描面索引内 '$rel'（索引面与判据面漂移）" }
    $e = $Index.Entries[$rel]
    if ($e.NsKey)
    {
        if ($Index.Ambiguous.ContainsKey($e.NsKey)) { throw "PathKeys: 语义键歧义 '$($e.NsKey)'（候选：$(@($Index.Ambiguous[$e.NsKey]) -join ' / ')）" }
        return $e.NsKey
    }
    if ($e.ModKey) { return $e.ModKey }
    throw "PathKeys: 文件既无唯一 namespace 也不在模块根下 '$rel'（无法建立稳定语义键）"
}

<#
.SYNOPSIS
    解析单个基线键（ns: / mod: / dir: / 旧物理路径），返回 Status ∈ Ok|Missing|Ambiguous|Invalid。
#>
function Resolve-PathKey
{
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Key,
        [Parameter(Mandatory = $true)]$Index
    )

    if ($Key -match '^ns:')
    {
        if (-not $Index.Ns.ContainsKey($Key))
        {
            return [pscustomobject]@{ Key = $Key; Status = 'Missing'; Kind = 'ns'; RelativePath = ''; FullPath = ''; Candidates = @() }
        }
        $cands = @($Index.Ns[$Key])
        if ($cands.Count -gt 1)
        {
            return [pscustomobject]@{ Key = $Key; Status = 'Ambiguous'; Kind = 'ns'; RelativePath = ''; FullPath = ''; Candidates = $cands }
        }
        $e = $Index.Entries[$cands[0]]
        return [pscustomobject]@{ Key = $Key; Status = 'Ok'; Kind = 'ns'; RelativePath = $e.Relative; FullPath = $e.FullPath; Candidates = $cands }
    }

    if ($Key -match '^(dir|mod):')
    {
        try { $r = Resolve-PathKeyRoot -Root $Root -Key $Key }
        catch { return [pscustomobject]@{ Key = $Key; Status = 'Invalid'; Kind = 'root'; RelativePath = ''; FullPath = ''; Candidates = @(); Error = $_.Exception.Message } }
        $exists = Test-Path -LiteralPath $r.FullPath
        return [pscustomobject]@{
            Key          = $Key
            Status       = if ($exists) { 'Ok' } else { 'Missing' }
            Kind         = $r.Kind
            RelativePath = $r.RelativePath
            FullPath     = $r.FullPath
            Candidates   = @()
        }
    }

    if ($Key -match '^any:')
    {
        try { $scopes = @(Resolve-PathKeyScope -Root $Root -Key $Key) }
        catch { return [pscustomobject]@{ Key = $Key; Status = 'Invalid'; Kind = 'any'; RelativePath = ''; FullPath = ''; Candidates = @(); Error = $_.Exception.Message } }
        return [pscustomobject]@{ Key = $Key; Status = 'Ok'; Kind = 'any'; RelativePath = $scopes[0].RelativePath; FullPath = $scopes[0].FullPath; Candidates = @() }
    }

    $rel = ConvertTo-PathKeyPosix $Key
    if ($Index.Entries.ContainsKey($rel))
    {
        $e = $Index.Entries[$rel]
        return [pscustomobject]@{ Key = $Key; Status = 'Ok'; Kind = 'path'; RelativePath = $e.Relative; FullPath = $e.FullPath; Candidates = @($rel) }
    }
    $full = Join-Path $Root ($rel -replace '/', '\')
    if (Test-Path -LiteralPath $full)
    {
        return [pscustomobject]@{ Key = $Key; Status = 'Ok'; Kind = 'path'; RelativePath = $rel; FullPath = $full; Candidates = @($rel) }
    }
    return [pscustomobject]@{ Key = $Key; Status = 'Missing'; Kind = 'path'; RelativePath = $rel; FullPath = $full; Candidates = @() }
}

<#
.SYNOPSIS
    基线键闭合校验：解析失败 / 歧义 / 销账复活 / 销账缺字段 ⇒ Fatal（调用方 exit 2）。
.OUTPUTS
    { Gate; Total; Resolved; Unresolved; Ambiguous; Stale; Invalid; Fatal; FatalMessages }
#>
function Test-PathKeyClosure
{
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Keys,
        [Parameter(Mandatory = $true)]$Index,
        [AllowNull()][object[]]$WriteOffs = @(),
        [string]$Gate = ''
    )

    $unresolved = [System.Collections.Generic.List[string]]::new()
    $ambiguous = [System.Collections.Generic.List[string]]::new()
    $stale = [System.Collections.Generic.List[string]]::new()
    $invalid = [System.Collections.Generic.List[string]]::new()
    $resolved = 0
    $keySet = @{}

    foreach ($k in @($Keys))
    {
        if ([string]::IsNullOrWhiteSpace($k)) { continue }
        $keySet[[string]$k] = $true
        $r = Resolve-PathKey -Root $Root -Key $k -Index $Index
        switch ($r.Status)
        {
            'Ok' { $resolved++ }
            'Ambiguous' { $ambiguous.Add("$k（候选：$(@($r.Candidates) -join ' / ')）") }
            'Invalid' { $unresolved.Add("$k（$($r.Error)）") }
            default { $unresolved.Add([string]$k) }
        }
    }

    $writeOffPaths = @{}
    $seen = @{}
    foreach ($w in @($WriteOffs))
    {
        if ($null -eq $w) { continue }
        $isDict = $w -is [System.Collections.IDictionary]
        $get = { param($n) if ($isDict) { if ($w.Contains($n)) { return [string]$w[$n] } return '' } $p = $w.PSObject.Properties[$n]; if ($p) { return [string]$p.Value } return '' }
        $orig = & $get 'OriginalPath'
        $kind = & $get 'Kind'
        $woGate = & $get 'Gate'
        $date = & $get 'Date'
        $reason = & $get 'Reason'

        if ([string]::IsNullOrWhiteSpace($orig)) { $invalid.Add('销账条目缺 OriginalPath'); continue }
        if ($seen.ContainsKey($orig)) { $invalid.Add("$orig 重复销账"); continue }
        $seen[$orig] = $true
        $writeOffPaths[$orig] = $kind

        if ($kind -notin @('GONE', 'DEPRECATED_ONLY')) { $invalid.Add("$orig 销账类型非法 '$kind'（须 ∈ GONE/DEPRECATED_ONLY）") }
        if ([string]::IsNullOrWhiteSpace($woGate)) { $invalid.Add("$orig 销账缺 Gate") }
        elseif ($Gate -and $woGate -ne $Gate) { $invalid.Add("$orig 销账归属 '$woGate' 与当前门 '$Gate' 不一致") }
        if ($date -notmatch '^\d{4}-\d{2}-\d{2}$') { $invalid.Add("$orig 销账缺合法日期（yyyy-MM-dd）") }
        if ([string]::IsNullOrWhiteSpace($reason)) { $invalid.Add("$orig 销账缺理由") }

        # 复活判定 1：原物理路径重新出现。
        $full = Join-Path $Root ($orig -replace '/', '\')
        if (Test-Path -LiteralPath $full)
        {
            if ($kind -eq 'DEPRECATED_ONLY' -and $orig -match '/_deprecated/') { }
            else { $stale.Add("$orig 销账后重新出现（$kind）") }
        }

        # 复活判定 2：当前任一基线键解析回该原路径。
        foreach ($k in @($Keys))
        {
            if ([string]::IsNullOrWhiteSpace($k)) { continue }
            $r = Resolve-PathKey -Root $Root -Key $k -Index $Index
            if ($r.Status -eq 'Ok' -and $r.RelativePath -eq (ConvertTo-PathKeyPosix $orig))
            {
                $stale.Add("$orig 已被重新登记为 '$k'（销账后不得复活）")
                break
            }
        }
    }

    # 基线与销账不得同时登记同一键。
    foreach ($k in @($Keys))
    {
        if ($writeOffPaths.ContainsKey((ConvertTo-PathKeyPosix $k))) { $invalid.Add("$k 同时出现在基线与销账（必须二选一）") }
    }

    $fatal = [System.Collections.Generic.List[string]]::new()
    foreach ($x in $unresolved) { $fatal.Add("解析失败：$x") }
    foreach ($x in $ambiguous) { $fatal.Add("解析歧义：$x") }
    foreach ($x in $stale) { $fatal.Add("销账复活：$x") }
    foreach ($x in $invalid) { $fatal.Add("销账/登记非法：$x") }

    return [pscustomobject]@{
        Gate          = $Gate
        Total         = @($Keys).Count
        Resolved      = $resolved
        Unresolved    = $unresolved
        Ambiguous     = $ambiguous
        Stale         = $stale
        Invalid       = $invalid
        WriteOffCount = @($WriteOffs).Count
        Fatal         = $fatal
        FatalCount    = $fatal.Count
    }
}

<#
.SYNOPSIS
    键清册对账：当前基线键 ⊆ 清册；清册键减少但未销账 ⇒ Fatal（防悄悄删键）。
#>
function Get-PathKeyLedgerKey
{
    <#
    .SYNOPSIS
        取清册条目里的键名（兼容两种形态：裸字符串 = 旧条目；对象 = 带 owner/exitCondition/count 的棘轮条目）。
    #>
    param([AllowNull()]$Entry)
    if ($null -eq $Entry) { return '' }
    if ($Entry -is [string]) { return [string]$Entry }
    if ($Entry -is [System.Collections.IDictionary]) { if ($Entry.Contains('key')) { return [string]$Entry['key'] }; return '' }
    $p = $Entry.PSObject.Properties['key']
    if ($p) { return [string]$p.Value }
    return ''
}

function Test-PathKeyLedger
{
    param(
        [Parameter(Mandatory = $true)]$Ledger,
        [Parameter(Mandatory = $true)][string]$Gate,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Keys,
        [AllowNull()][object[]]$WriteOffs = @()
    )

    $fatal = [System.Collections.Generic.List[string]]::new()
    $prop = $Ledger.gates.PSObject.Properties[$Gate]
    if (-not $prop)
    {
        $fatal.Add("门 '$Gate' 未入 _pathkey-ledger.json（新增语义键门必须入册）")
        return [pscustomobject]@{ Gate = $Gate; Added = @(); Removed = @(); Fatal = $fatal; FatalCount = $fatal.Count }
    }

    $ledgerKeys = @($prop.Value.keys | ForEach-Object { Get-PathKeyLedgerKey $_ } | Where-Object { $_ })
    $current = @($Keys | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object { [string]$_ })
    $writeOffPaths = @($WriteOffs | ForEach-Object {
            if ($_ -is [System.Collections.IDictionary]) { [string]$_['OriginalPath'] } else { [string]$_.OriginalPath }
        } | Where-Object { $_ })

    $added = @($current | Where-Object { $ledgerKeys -notcontains $_ })
    $removed = @($ledgerKeys | Where-Object { $current -notcontains $_ -and $writeOffPaths -notcontains $_ })

    foreach ($k in $added) { $fatal.Add("新键未入册：$k（改基线必须同步 _pathkey-ledger.json）") }
    foreach ($k in $removed) { $fatal.Add("键被移除但未销账：$k（防悄悄删键）") }

    return [pscustomobject]@{ Gate = $Gate; Added = $added; Removed = $removed; Fatal = $fatal; FatalCount = $fatal.Count }
}

<#
.SYNOPSIS
    基线键存活率常驻输出（每次跑都打印，防「悄悄烂掉」）。
#>
function Write-PathKeySurvival
{
    param(
        [Parameter(Mandatory = $true)]$Closure
    )
    $total = [int]$Closure.Total
    $ok = [int]$Closure.Resolved
    $fail = $total - $ok
    $color = if ($fail -gt 0) { 'Yellow' } else { 'Gray' }
    Write-Host ("[path-key] 基线键存活：解析成功 {0} / 总 {1} / 失败 {2}（歧义 {3}，销账 {4}）" -f `
            $ok, $total, $fail, @($Closure.Ambiguous).Count, [int]$Closure.WriteOffCount) -ForegroundColor $color
}

function Test-PathKeyFieldForms
{
    <#
    .SYNOPSIS
        字段形态校验：字段的**消费语义**决定它能接受哪种形态（path-key-form-v1）。
    .DESCRIPTION
        动机（事故）：KernelDirs 被 leveling.json 的 external 当物理目录前缀消费（不经 PathKeys），
        却被写成 dir:/mod: 语义键 ⇒ 10/10 匹配不到任何文件 ⇒ 分级 external 静默 0 贡献、且不报错。
        「静默 0」比报错更糟：门禁在跑，判的是空集。本函数把「形态与消费方一致」变成可判事实。

        形态（由登记表 FieldForms 声明，缺省读 ConstraintWall.settings.psd1 的 FieldForms）：
          Key         → 值必须是 ns:/mod:/dir:/any: 语义键（仅限经 PathKeys 解析的字段）
          Physical    → 值必须是无前缀物理相对路径（消费方直接当路径/前缀用）
          PhysicalDir → Physical 且目录必须存在（不存在 ⇒ 消费方得到 0 贡献）
    .OUTPUTS
        [pscustomobject] Fatal / Checked / SettingsPath
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [string]$SettingsPath = '',
        [hashtable]$FieldForms = $null
    )

    $fatal = [System.Collections.Generic.List[string]]::new()
    $checked = [System.Collections.Generic.List[object]]::new()
    if ([string]::IsNullOrWhiteSpace($SettingsPath))
    {
        $SettingsPath = Join-Path $Root 'Frame\PowerShellScript\Modules\Constraint\ConstraintWall.settings.psd1'
    }
    if (-not (Test-Path -LiteralPath $SettingsPath))
    {
        $fatal.Add("字段形态校验：登记表不存在 $SettingsPath")
        return [pscustomobject]@{ Fatal = $fatal.ToArray(); Checked = $checked.ToArray(); SettingsPath = $SettingsPath }
    }

    $data = Import-PowerShellDataFile -LiteralPath $SettingsPath
    $forms = if ($null -ne $FieldForms) { $FieldForms }
             elseif ($data.ContainsKey('FieldForms')) { $data['FieldForms'] }
             else { $null }
    if ($null -eq $forms -or @($forms.Keys).Count -eq 0)
    {
        # 无契约即不可判定：不猜默认形态（默认会把「没声明」静默当成任意形态都行）。
        $fatal.Add('字段形态校验：登记表缺 FieldForms（字段形态契约缺失 ⇒ 无法判断形态是否被放错）')
        return [pscustomobject]@{ Fatal = $fatal.ToArray(); Checked = $checked.ToArray(); SettingsPath = $SettingsPath }
    }

    $keyPrefixes = @('ns:', 'mod:', 'dir:', 'any:')
    foreach ($field in @($forms.Keys | Sort-Object))
    {
        $form = [string]$forms[$field]
        if ($form -notin @('Key', 'Physical', 'PhysicalDir'))
        {
            $fatal.Add("字段形态登记非法：$field = '$form'（仅 Key | Physical | PhysicalDir）")
            continue
        }
        if (-not $data.ContainsKey($field))
        {
            $fatal.Add("字段形态登记指向不存在的字段：$field（契约与登记表脱节）")
            continue
        }

        $values = @($data[$field] | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        foreach ($raw in $values)
        {
            $s = [string]$raw
            $prefix = $null
            foreach ($p in $keyPrefixes)
            {
                if ($s.StartsWith($p, [StringComparison]::OrdinalIgnoreCase)) { $prefix = $p; break }
            }

            if ($form -eq 'Key')
            {
                if (-not $prefix)
                {
                    $fatal.Add("字段 $field 按语义键消费，但值不是 ns:/mod:/dir:/any: 形态：$s")
                }
            }
            else
            {
                if ($prefix)
                {
                    $fatal.Add("字段 $field 按物理路径消费，但值含语义键：$s（语义键只能出现在经 PathKeys 解析的字段）")
                }
                elseif ($form -eq 'PhysicalDir')
                {
                    $full = Join-Path $Root ($s -replace '/', '\')
                    if (-not (Test-Path -LiteralPath $full -PathType Container))
                    {
                        $fatal.Add("字段 $field 按物理目录前缀消费，但目录不存在：$s（消费方会得到 0 贡献且不报错）")
                    }
                }
            }
        }
        $checked.Add([pscustomobject]@{ Field = $field; Form = $form; Count = $values.Count })
    }

    return [pscustomobject]@{ Fatal = $fatal.ToArray(); Checked = $checked.ToArray(); SettingsPath = $SettingsPath }
}

function Assert-PathKeyFieldForms
{
    <#
    .SYNOPSIS
        字段形态 fail-closed 断言：不符即打印明细并 exit 2（不可判定，不是违规）。
    .NOTES
        调用点 = 门禁启动路径（Get-ConstraintWallCatalog / CF-T-01 入口），保证任何消费墙表的门禁
        都不会在「形态放错 ⇒ 判空集」的状态下给出 0/1。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [string]$SettingsPath = '',
        [hashtable]$FieldForms = $null
    )
    $result = Test-PathKeyFieldForms -Root $Root -SettingsPath $SettingsPath -FieldForms $FieldForms
    if (@($result.Fatal).Count -gt 0)
    {
        foreach ($m in @($result.Fatal)) { Write-Host "[FAIL] $m" -ForegroundColor Red }
        Write-Host '结论：字段形态与消费语义不符（exit 2），不是通过。' -ForegroundColor Red
        exit 2
    }
    return $result
}

<#
.SYNOPSIS
    基线完备性：扫描面里的每个命中项，必须在基线上或显式豁免；否则 = 未登记存量（Fatal ⇒ exit 2）。
.DESCRIPTION
    守恒判据（Sum == 键值和）只保证「改计数时同步改 Sum」，**不保证作用域里的命中都进了基线**：
    某个文件从基线建立起就有命中、却从未登记，Sum 与键和仍然相等 ⇒ 守恒看不见。
    本函数补这一维：命中键 ∉ FileCounts 且 ∉ Exemptions ⇒ 报「未登记存量」，调用方必须 exit 2。

    处置二选一（都是显式动作）：
      · 补登为存量债：写入 FileCounts + 同步 Sum + 入 _pathkey-ledger.json；
      · 登记为显式豁免：写进基线的 Exemptions（Reason 必填），表示「已复核，不计入棘轮」。
.PARAMETER Hits
    门禁判据命中的原始项（每条含 File = 仓库相对路径）。
.PARAMETER Index
    与判据同源的 New-PathKeyIndex 索引。
.PARAMETER BaselineKeys
    当前基线的 FileCounts 键（不含 Sum）。
.PARAMETER Exemptions
    基线 Exemptions 条目（含 Key / Reason）。
.OUTPUTS
    { Gate; HitTotal; Registered; Exempt; Unregistered; UnregisteredKeys; Fatal; FatalCount }
#>
function Test-PathKeyCompleteness
{
    param(
        [Parameter(Mandatory = $true)][string]$Gate,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$Hits,
        [Parameter(Mandatory = $true)]$Index,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$BaselineKeys,
        [AllowNull()][object[]]$Exemptions = @()
    )

    $fatal = [System.Collections.Generic.List[string]]::new()
    $registered = 0
    $exempt = 0
    $unregistered = [System.Collections.Generic.List[string]]::new()
    $invalid = [System.Collections.Generic.List[string]]::new()

    $baselineSet = @{}
    foreach ($k in @($BaselineKeys)) { if (-not [string]::IsNullOrWhiteSpace($k)) { $baselineSet[[string]$k] = $true } }

    $exemptSet = @{}
    foreach ($e in @($Exemptions))
    {
        if ($null -eq $e) { continue }
        $key = if ($e -is [System.Collections.IDictionary]) { [string]$e['Key'] } else { [string]$e.Key }
        $reason = if ($e -is [System.Collections.IDictionary]) { [string]$e['Reason'] } else { [string]$e.Reason }
        if ([string]::IsNullOrWhiteSpace($key)) { continue }
        if ([string]::IsNullOrWhiteSpace($reason))
        {
            $fatal.Add("[$Gate] 豁免登记 '$key' 缺 Reason（显式豁免必须带理由）")
            continue
        }
        $exemptSet[$key] = $true
    }

    $counts = @{}
    foreach ($h in @($Hits))
    {
        if ($null -eq $h) { continue }
        $rel = [string]$h.File
        try { $key = ConvertTo-PathKey -Index $Index -RelativePath $rel }
        catch { $invalid.Add("$rel（$($_.Exception.Message)）"); continue }
        if ($counts.ContainsKey($key)) { $counts[$key] = [int]$counts[$key] + 1 } else { $counts[$key] = 1 }
    }

    foreach ($key in @($counts.Keys | Sort-Object))
    {
        if ($baselineSet.ContainsKey($key)) { $registered += [int]$counts[$key]; continue }
        if ($exemptSet.ContainsKey($key)) { $exempt += [int]$counts[$key]; continue }
        $unregistered.Add($key)
        $fatal.Add("[$Gate] 未登记存量：$key = $([int]$counts[$key]) 处（不在 FileCounts 且未豁免；补登为存量债 或 写 Exemptions 带理由）")
    }
    foreach ($x in $invalid) { $fatal.Add("[$Gate] 命中文件无法建立语义键：$x（索引面与判据面漂移）") }

    return [pscustomobject]@{
        Gate            = $Gate
        HitTotal        = @($Hits).Count
        Registered      = $registered
        Exempt          = $exempt
        Unregistered    = $unregistered.ToArray()
        UnregisteredKeys = $unregistered.Count
        Fatal           = $fatal
        FatalCount      = $fatal.Count
    }
}

<#
.SYNOPSIS
    棘轮登记策略：清册条目必须能回答「谁在还、什么时候减」，且同一文件不得连续两轮以「登棘轮」处置。
.DESCRIPTION
    规则（ratchet-registry-v1，口径登记在 Baselines\README.md）：
      ① 策略门（ratchetPolicy.requireMetaGates）的每条键必须是对象形态，带 owner / exitCondition（一句话、可判定）；
      ② 每条键必须记 count（登记时的基线值）；
      ③ 当前基线值 > 清册 count ⇒ 视为「同一文件第二轮登棘轮」：
         必须给 reductionPlan（减量计划）或改判据，否则 Fatal（棘轮不得成为唯一出路）。
    未列入策略门的历史门（裸字符串条目）不受 ①② 约束，行为不变。
.OUTPUTS
    { Gate; Checked; Fatal; FatalCount }
#>
function Test-PathKeyRatchetPolicy
{
    param(
        [Parameter(Mandatory = $true)]$Ledger,
        [Parameter(Mandatory = $true)][string]$Gate,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$FileCounts
    )

    $fatal = [System.Collections.Generic.List[string]]::new()
    $prop = $Ledger.gates.PSObject.Properties[$Gate]
    if (-not $prop) { return [pscustomobject]@{ Gate = $Gate; Checked = 0; Fatal = $fatal; FatalCount = 0 } }

    $policy = $Ledger.PSObject.Properties['ratchetPolicy']
    $requireMeta = @()
    if ($policy -and $policy.Value) {
        $p = $policy.Value.PSObject.Properties['requireMetaGates']
        if ($p -and $p.Value) { $requireMeta = @($p.Value | ForEach-Object { [string]$_ }) }
    }
    $isPolicyGate = $requireMeta -contains $Gate

    if ($isPolicyGate -and -not $policy)
    {
        $fatal.Add("清册缺 ratchetPolicy（棘轮策略门 '$Gate' 无法判定 owner/exitCondition）")
        return [pscustomobject]@{ Gate = $Gate; Checked = 0; Fatal = $fatal; FatalCount = $fatal.Count }
    }

    $entries = @($prop.Value.keys)
    $seen = @{}
    $checked = 0
    foreach ($e in $entries)
    {
        $key = Get-PathKeyLedgerKey $e
        if ([string]::IsNullOrWhiteSpace($key)) { continue }
        $seen[$key] = $true
        $isObject = $e -isnot [string]
        $get = {
            param($n)
            if ($e -is [System.Collections.IDictionary]) { if ($e.Contains($n)) { return $e[$n] } return $null }
            $pp = $e.PSObject.Properties[$n]
            if ($pp) { return $pp.Value }
            return $null
        }
        $owner = [string](& $get 'owner')
        $exit = [string](& $get 'exitCondition')
        $plan = [string](& $get 'reductionPlan')
        $countRaw = & $get 'count'

        if ($isPolicyGate)
        {
            if (-not $isObject)
            {
                $fatal.Add("[$Gate] 棘轮条目 '$key' 缺 owner/exitCondition（必须是对象形态，禁裸键）")
                continue
            }
            if ([string]::IsNullOrWhiteSpace($owner)) { $fatal.Add("[$Gate] 棘轮条目 '$key' 缺 owner（谁在还）") }
            if ([string]::IsNullOrWhiteSpace($exit)) { $fatal.Add("[$Gate] 棘轮条目 '$key' 缺 exitCondition（什么时候减，须可判定）") }
            if ($null -eq $countRaw) { $fatal.Add("[$Gate] 棘轮条目 '$key' 缺 count（无法判定是否第二轮登棘轮）") }
        }

        if ($null -ne $countRaw -and $FileCounts.Contains($key))
        {
            $checked++
            $prev = [int]$countRaw
            $cur = [int]$FileCounts[$key]
            if ($cur -gt $prev -and [string]::IsNullOrWhiteSpace($plan))
            {
                $fatal.Add("[$Gate] 同一文件第二轮以「登棘轮」处置：$key 当前 $cur > 上轮 $prev（必须给 reductionPlan 或改判据）")
            }
        }
    }

    if ($isPolicyGate)
    {
        foreach ($k in @($FileCounts.Keys))
        {
            if ([string]$k -eq 'Sum') { continue }
            if (-not $seen.ContainsKey([string]$k)) { $fatal.Add("[$Gate] 基线键未入册（棘轮条目缺失）：$k") }
        }
    }

    return [pscustomobject]@{ Gate = $Gate; Checked = $checked; Fatal = $fatal; FatalCount = $fatal.Count }
}

<#
.SYNOPSIS
    基线真实性：基线值 > 实测 ⇒ 债务已还但未销账（棘轮比现实更松）。
.DESCRIPTION
    「只减不增」只判两件事：当前命中键未登记（未登记存量）、计数高于基线（新增）。
    两者都看不见反方向——**基线高于实测**。后果：修好的债不销账，门禁更宽，
    后续新欠的债可以填进这段空隙而无人发现，与「只减不增」的初衷相反。

    判据口径（与「新增散落点」严格区分，两者方向相反）：
        基线高于实测：<key> 基线 N / 实测 M ⇒ 应销账或登记豁免
    处置：把基线改到实测值（0 也保留键，防悄悄删键）；不得以「豁免」代替销账。
.OUTPUTS
    { Gate; Inflated（键清单）; InflatedKeys; OverCount; Fatal; FatalCount }
#>
function Test-PathKeyInflation
{
    param(
        [Parameter(Mandatory = $true)][string]$Gate,
        [AllowNull()][hashtable]$Counts,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Baselines
    )

    $fatal = [System.Collections.Generic.List[string]]::new()
    $inflated = [System.Collections.Generic.List[string]]::new()
    $over = 0

    foreach ($k in @($Baselines.Keys | Sort-Object))
    {
        $key = [string]$k
        if ([string]::IsNullOrWhiteSpace($key)) { continue }
        $base = [int]$Baselines[$k]
        $actual = if ($null -ne $Counts -and $Counts.ContainsKey($key)) { [int]$Counts[$key] } else { 0 }
        if ($base -le $actual) { continue }
        $over += ($base - $actual)
        $inflated.Add($key)
        $fatal.Add("[$Gate] 基线高于实测：$key 基线 $base / 实测 $actual ⇒ 应销账或登记豁免")
    }

    return [pscustomobject]@{
        Gate        = $Gate
        Inflated    = $inflated.ToArray()
        InflatedKeys = $inflated.Count
        OverCount   = $over
        Fatal       = $fatal
        FatalCount  = $fatal.Count
    }
}

Export-ModuleMember -Function @(
    'Get-PathKeyModuleRoots',
    'Get-PathKeyFileNamespaces',
    'Resolve-PathKeyRoot',
    'Resolve-PathKeyScope',
    'New-PathKeyIndex',
    'ConvertTo-PathKey',
    'Resolve-PathKey',
    'Test-PathKeyClosure',
    'Test-PathKeyLedger',
    'Test-PathKeyCompleteness',
    'Test-PathKeyInflation',
    'Test-PathKeyRatchetPolicy',
    'Write-PathKeySurvival',
    'Test-PathKeyFieldForms',
    'Assert-PathKeyFieldForms'
)
