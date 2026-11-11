#requires -Version 5.1
<#
.SYNOPSIS
    全基线「失效键清扫」—— 与具体基线无关的一层（registry-sweep-v1）。

.DESCRIPTION
    动机：一天内出现五批「按完整路径登记、文件已被 git mv 移走」的失效条目，每次靠人工发现。
    逐个基线各写一套销账不是解法；本模块把「登记面 → 键 → 原指向 → 今天还在不在」抽成通用原语：

      · 登记面**自动发现**（目录扫描 + schema 识别），不靠人工清单；
      · 每个键给出状态：存活 / 已移走（附新路径）/ 已删除 / 同名歧义 / 销账 / 符号键 / 非路径键；
      · 无法识别 schema 的登记面 ⇒ Fatal（新增登记面必须显式声明适配器，禁静默漏扫）；
      · 生成侧产物与手写基线分开标注（generated / handwritten），生成物由生成流程刷新。

    状态语义（fail-closed）：
      · 已删除 / 同名歧义 / 无法识别 schema ⇒ 该登记面的键不可判定 ⇒ 调用方 exit 2；
      · 存活 / 销账 / 符号键 / 非路径键 ⇒ 正常；
      · 已移走 ⇒ 不是错误，而是「可批量转 ns:」的候选（给出新路径与建议键）。

    复用（不新造并行体系）：
      · 文件存在性/同名索引：git ls-files（含 untracked）+ 磁盘复核；
      · namespace 提取：PathKeys.Get-PathKeyFileNamespaces（与 ns: 解析同一正则）；
      · 语义键解析：PathKeys.Resolve-PathKeyRoot（mod:/dir: 根）。
#>

$script:NsCache = @{}

function Get-SweepObjValue
{
    param($Obj, [string]$Name, $Default = $null)
    if ($null -eq $Obj) { return $Default }
    if ($Obj -is [System.Collections.IDictionary]) { if ($Obj.Contains($Name)) { return $Obj[$Name] } return $Default }
    $p = $Obj.PSObject.Properties[$Name]
    if ($p) { return $p.Value }
    return $Default
}

function Get-SweepRepoFiles
{
    <#
    .SYNOPSIS
        仓库内可登记文件清单（Frame/Projects 为子仓，根仓为 Environment/Docs 等）。
        含 untracked（并行线 git mv 后的新路径先以 untracked 出现）。
    #>
    param([Parameter(Mandatory = $true)][string]$Root)

    $result = [System.Collections.Generic.List[string]]::new()
    foreach ($sub in @('Frame', 'Projects'))
    {
        $dir = Join-Path $Root $sub
        if (-not (Test-Path -LiteralPath (Join-Path $dir '.git'))) { continue }
        foreach ($rel in @(& git -C $dir ls-files --cached --others --exclude-standard 2>$null))
        {
            if ([string]::IsNullOrWhiteSpace($rel)) { continue }
            if ($rel -match '(?i)(^|/)(bin|obj|BuildOutput|node_modules|\.git|_deprecated)/') { continue }
            $result.Add("$sub/$rel")
        }
    }
    foreach ($rel in @(& git -C $Root ls-files --cached --others --exclude-standard 2>$null))
    {
        if ([string]::IsNullOrWhiteSpace($rel)) { continue }
        if ($rel -match '^(Frame|Projects)/') { continue }
        if ($rel -match '(?i)(^|/)(bin|obj|BuildOutput|node_modules|\.git|_deprecated)/') { continue }
        $result.Add($rel)
    }
    return $result.ToArray()
}

function New-RegistryFileIndex
{
    <#
    .SYNOPSIS
        全仓文件索引：存在性集合 + 文件名索引 + .cs 词干索引（磁盘复核，git 索引里的已删文件不算存活）。
    #>
    param([Parameter(Mandatory = $true)][string]$Root)

    $set = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $byName = @{}
    $csByStem = @{}

    foreach ($rel in @(Get-SweepRepoFiles -Root $Root))
    {
        $full = Join-Path $Root ($rel -replace '/', '\')
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }
        $null = $set.Add($rel)

        $name = [IO.Path]::GetFileName($rel)
        if (-not $byName.ContainsKey($name)) { $byName[$name] = [System.Collections.Generic.List[string]]::new() }
        $byName[$name].Add($rel)

        if ($rel -match '(?i)\.cs$')
        {
            $stem = [IO.Path]::GetFileNameWithoutExtension($rel)
            if (-not $csByStem.ContainsKey($stem)) { $csByStem[$stem] = [System.Collections.Generic.List[string]]::new() }
            $csByStem[$stem].Add($rel)
        }
    }

    return [pscustomobject]@{ Root = $Root; Set = $set; ByName = $byName; CsByStem = $csByStem }
}

function Get-SweepFileNamespaces
{
    param([string]$FullPath)
    if ($script:NsCache.ContainsKey($FullPath)) { return $script:NsCache[$FullPath] }
    $ns = @()
    if (Test-Path -LiteralPath $FullPath -PathType Leaf) { $ns = @(Get-PathKeyFileNamespaces -Path $FullPath) }
    $script:NsCache[$FullPath] = $ns
    return $ns
}

function Resolve-SweepKeyStatus
{
    <#
    .SYNOPSIS
        判定单个键的现状。返回 Status ∈ 存活/已移走/已删除/同名歧义/符号键/非路径键。
    #>
    param(
        [Parameter(Mandatory = $true)]$Index,
        [Parameter(Mandatory = $true)][string]$Key,
        [switch]$NameOnly
    )

    $alive = { param($p) [pscustomobject]@{ Status = '存活'; ResolvedPath = $p; Candidates = @() } }

    if ($Key -match '^ns:(?<ns>.+)/(?<file>[^/]+)$')
    {
        $ns = $Matches['ns']
        $file = $Matches['file']
        $stem = [IO.Path]::GetFileNameWithoutExtension($file)
        $cands = @()
        if ($Index.CsByStem.ContainsKey($stem)) { $cands = @($Index.CsByStem[$stem]) }
        $match = @()
        foreach ($c in $cands)
        {
            $full = Join-Path $Index.Root ($c -replace '/', '\')
            if (@(Get-SweepFileNamespaces -FullPath $full) -contains $ns) { $match += $c }
        }
        if ($match.Count -eq 1) { return [pscustomobject]@{ Status = '存活'; ResolvedPath = $match[0]; Candidates = $match } }
        if ($match.Count -gt 1) { return [pscustomobject]@{ Status = '同名歧义'; ResolvedPath = ''; Candidates = $match } }
        if ($cands.Count -gt 0) { return [pscustomobject]@{ Status = '已删除'; ResolvedPath = ''; Candidates = $cands; Note = "同名文件存在但 namespace 已变（候选：$($cands -join ' / ')）" } }
        return [pscustomobject]@{ Status = '已删除'; ResolvedPath = ''; Candidates = @() }
    }

    if ($Key -match '^(mod|dir|any):')
    {
        try { $r = Resolve-PathKeyRoot -Root $Index.Root -Key $Key }
        catch { return [pscustomobject]@{ Status = '已删除'; ResolvedPath = ''; Candidates = @(); Note = $_.Exception.Message } }
        if (Test-Path -LiteralPath $r.FullPath) { return (& $alive $r.RelativePath) }
        return [pscustomobject]@{ Status = '已删除'; ResolvedPath = ''; Candidates = @(); Note = "作用域根不存在：$($r.RelativePath)" }
    }

    $rel = (($Key -replace '\\', '/') -replace '^\./', '')

    if (-not $NameOnly -and $Index.Set.Contains($rel)) { return (& $alive $rel) }

    # 登记面常用「相对 Frame / 相对 CsharpPrj」的写法（如 CsharpPrj/BasicMethod/...）。
    # 先按已知根补前缀做精确判定，再退到后缀唯一匹配，最后才是词干匹配（会把同名词干误判成歧义）。
    if (-not $NameOnly)
    {
        foreach ($prefix in @('Frame/', 'Projects/', ''))
        {
            $cand = if ($prefix) { $prefix + $rel } else { $rel }
            if ($Index.Set.Contains($cand)) { return (& $alive $cand) }
        }
        $needle = '/' + $rel
        $suffix = @($Index.Set | Where-Object { $_.EndsWith($needle, [StringComparison]::OrdinalIgnoreCase) })
        if ($suffix.Count -eq 1) { return (& $alive $suffix[0]) }
        if ($suffix.Count -gt 1) { return [pscustomobject]@{ Status = '同名歧义'; ResolvedPath = ''; Candidates = $suffix } }
    }

    $file = [IO.Path]::GetFileName($rel)
    $stem = [IO.Path]::GetFileNameWithoutExtension($file)
    $ext = [IO.Path]::GetExtension($file)

    $cands = @()
    if ($NameOnly)
    {
        if ($Index.ByName.ContainsKey($file)) { $cands = @($Index.ByName[$file]) }
    }
    elseif ($ext -ieq '.cs')
    {
        if ($Index.CsByStem.ContainsKey($stem)) { $cands = @($Index.CsByStem[$stem]) }
    }
    else
    {
        if ($Index.ByName.ContainsKey($file)) { $cands = @($Index.ByName[$file]) }
    }

    if ($cands.Count -eq 1)
    {
        # 只登记文件名的登记面（如 contract-consts.residual）：唯一同名即视为存活，不叫「已移走」。
        if ($NameOnly) { return [pscustomobject]@{ Status = '存活'; ResolvedPath = $cands[0]; Candidates = $cands; Note = '按文件名唯一命中' } }
        return [pscustomobject]@{ Status = '已移走'; ResolvedPath = $cands[0]; Candidates = $cands }
    }
    if ($cands.Count -gt 1)
    {
        # 同名词干多候选时按「尾部路径段重合度」判：目录重分类（X/Foo/Bar.cs → X/Core/Foo/Bar.cs）重合度高，
        # 无关同名文件重合度低。唯一最高分 ⇒ 已移走；并列 ⇒ 同名歧义（fail-closed）。
        $keySegs = @($rel.ToLowerInvariant() -split '/')
        $scored = foreach ($c in $cands)
        {
            $segs = @($c.ToLowerInvariant() -split '/')
            $n = 0
            for ($i = 1; $i -le [Math]::Min($keySegs.Count, $segs.Count); $i++)
            {
                if ($keySegs[$keySegs.Count - $i] -ne $segs[$segs.Count - $i]) { break }
                $n++
            }
            [pscustomobject]@{ Path = $c; Score = $n }
        }
        $max = ($scored | Measure-Object -Property Score -Maximum).Maximum
        $best = @($scored | Where-Object { $_.Score -eq $max })
        if ($best.Count -eq 1) { return [pscustomobject]@{ Status = '已移走'; ResolvedPath = $best[0].Path; Candidates = $cands } }
        return [pscustomobject]@{ Status = '同名歧义'; ResolvedPath = ''; Candidates = @($best | ForEach-Object { $_.Path }) }
    }
    return [pscustomobject]@{ Status = '已删除'; ResolvedPath = ''; Candidates = @() }
}

function Test-SweepPathKeyForm
{
    param([string]$Key)
    if ($Key -match '^(ns|mod|dir|any):') { return $true }
    if ($Key -match '\.(cs|csproj|ps1|psd1|json|txt|md|props|targets|sln)$') { return $true }
    if ($Key -match '^(Frame|Projects|Environment|Docs|\.clinerules)/') { return $true }
    return $false
}

function New-SweepItem
{
    param($Surface, [string]$Key, [string]$OriginalPath, $Resolved, [string]$Status = '')
    $s = if ($Status) { $Status } else { [string]$Resolved.Status }
    return [pscustomobject]@{
        Surface      = [string]$Surface.Name
        Kind         = [string]$Surface.Kind
        Owner        = [string]$Surface.Owner
        Key          = $Key
        OriginalPath = $OriginalPath
        Status       = $s
        ResolvedPath = [string]$Resolved.ResolvedPath
        Note         = [string]$(Get-SweepObjValue $Resolved 'Note' '')
    }
}

function Get-RegistrySurfaces
{
    <#
    .SYNOPSIS
        自动发现登记面并绑定适配器；未声明 schema ⇒ Fatal。
    #>
    param([Parameter(Mandatory = $true)][string]$Root)

    $surfaces = [System.Collections.Generic.List[object]]::new()
    $fatal = [System.Collections.Generic.List[string]]::new()

    $baselineDir = Join-Path $Root 'Frame\PowerShellScript\Baselines'
    $capDir = Join-Path $baselineDir 'Constraint'
    $dslReg = Join-Path $Root 'Frame\PowerShellScript\Operation\DSL\Registry'

    foreach ($p in @(Get-ChildItem -LiteralPath $capDir -File -Filter '*.psd1' -ErrorAction SilentlyContinue | Sort-Object Name))
    {
        if ($p.Name.StartsWith('_')) { continue }
        $surfaces.Add([pscustomobject]@{
                Name = $p.BaseName; Kind = 'ConstraintBaseline'; Path = $p.FullName; Owner = 'handwritten'
                Note = '约束基线 FileCounts 的键'
            })
    }

    $declared = @(
        @{ Name = '_pathkey-ledger'; Kind = 'PathKeyLedger'; Path = (Join-Path $capDir '_pathkey-ledger.json'); Owner = 'handwritten' }
        @{ Name = '_pending-writeoffs'; Kind = 'PendingWriteOffs'; Path = (Join-Path $capDir '_pending-writeoffs.json'); Owner = 'handwritten' }
        @{ Name = 'ConstraintWall.settings'; Kind = 'SettingsKeyFields'; Path = (Join-Path $Root 'Frame\PowerShellScript\Modules\Constraint\ConstraintWall.settings.psd1'); Owner = 'handwritten' }
        @{ Name = '_catalog'; Kind = 'CatalogPsd1'; Path = (Join-Path $baselineDir '_catalog.psd1'); Owner = 'handwritten' }
        @{ Name = '_generated-artifacts'; Kind = 'GeneratedArtifacts'; Path = (Join-Path $baselineDir '_generated-artifacts.psd1'); Owner = 'handwritten' }
        @{ Name = 'PublicApi'; Kind = 'PublicApiJson'; Path = (Join-Path $baselineDir 'PublicApi.json'); Owner = 'generated' }
        @{ Name = 'GateRegistry'; Kind = 'GateRegistryPsd1'; Path = (Join-Path $dslReg 'GateRegistry.psd1'); Owner = 'handwritten' }
        @{ Name = 'fallback-registry'; Kind = 'FallbackRegistry'; Path = (Join-Path $dslReg 'fallback-registry.json'); Owner = 'handwritten' }
        @{ Name = 'catch-triage'; Kind = 'CatchTriage'; Path = (Join-Path $dslReg 'catch-triage.json'); Owner = 'generated' }
        @{ Name = 'shader-gate-baseline'; Kind = 'ShaderBaseline'; Path = (Join-Path $Root 'Projects\Plug\Engine\GameEditor.ShaderDecl\shader-gate-baseline.json'); Owner = 'handwritten' }
        @{ Name = 'contract-consts.residual'; Kind = 'ResidualTxt'; Path = (Join-Path $Root 'Projects\Plug\Agent\Config\keyspaces\contract-consts.residual.txt'); Owner = 'generated' }
        @{ Name = 'fallback-baseline'; Kind = 'CountOnly'; Path = (Join-Path $dslReg 'fallback-baseline.json'); Owner = 'generated' }
        @{ Name = 'LogMessagesBaseline'; Kind = 'CountOnly'; Path = (Join-Path $dslReg 'LogMessagesBaseline.json'); Owner = 'generated' }
        @{ Name = 'zero-retry-baseline'; Kind = 'CountOnly'; Path = (Join-Path $dslReg 'zero-retry-baseline.json'); Owner = 'generated' }
    )
    foreach ($d in $declared)
    {
        if (-not (Test-Path -LiteralPath $d.Path))
        {
            $fatal.Add("登记面不存在：$($d.Name) → $($d.Path)（登记面消失必须显式处置，禁静默漏扫）")
            continue
        }
        $surfaces.Add([pscustomobject]@{ Name = $d.Name; Kind = $d.Kind; Path = $d.Path; Owner = $d.Owner; Note = '' })
    }

    # 未声明适配器的登记面：JSON 一律不可判（必须显式声明），psd1 只登记不判。
    $known = @{}
    foreach ($s in $surfaces) { $known[$s.Path] = $true }
    foreach ($p in @(Get-ChildItem -LiteralPath $dslReg -File -Filter '*.json' -ErrorAction SilentlyContinue))
    {
        if ($known.ContainsKey($p.FullName)) { continue }
        $fatal.Add("未声明适配器的登记面：$($p.Name)（新增登记面必须先在 RegistrySweep 声明 schema，否则其键不可判定）")
    }

    return [pscustomobject]@{ Surfaces = $surfaces.ToArray(); Fatal = $fatal.ToArray() }
}

function Read-RegistrySurfaceItems
{
    param($Surface, [string]$Root, $Index)

    $items = [System.Collections.Generic.List[object]]::new()
    $kind = [string]$Surface.Kind
    $name = [string]$Surface.Name

    switch ($kind)
    {
        'ConstraintBaseline'
        {
            $b = Import-PowerShellDataFile -LiteralPath $Surface.Path
            if (-not $b.ContainsKey('FileCounts')) { break }
            $writeOffs = @{}
            if ($b.ContainsKey('WriteOffs')) { foreach ($w in @($b.WriteOffs.Value)) { $writeOffs[([string](Get-SweepObjValue $w 'OriginalPath' ''))] = $true } }
            foreach ($k in @($b.FileCounts.Value.Keys))
            {
                if (-not (Test-SweepPathKeyForm -Key $k)) { $items.Add((New-SweepItem -Surface $Surface -Key $k -OriginalPath $k -Resolved $null -Status '非路径键')); continue }
                if ($writeOffs.ContainsKey($k)) { $items.Add((New-SweepItem -Surface $Surface -Key $k -OriginalPath $k -Resolved $null -Status '销账')); continue }
                $items.Add((New-SweepItem -Surface $Surface -Key $k -OriginalPath $k -Resolved (Resolve-SweepKeyStatus -Index $Index -Key $k)))
            }
        }
        'PathKeyLedger'
        {
            $j = Get-Content -LiteralPath $Surface.Path -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($g in $j.gates.PSObject.Properties)
            {
                $written = @{}
                foreach ($w in @((Get-SweepObjValue $g.Value 'writeOffs' @()))) { $written[([string](Get-SweepObjValue $w 'OriginalPath' ''))] = $true }
                foreach ($k in @((Get-SweepObjValue $g.Value 'keys' @())))
                {
                    # 清册条目两种形态：裸字符串（旧）/ 对象（棘轮条目，带 owner/exitCondition/count）
                    $key = if ($k -is [string]) { [string]$k } else { [string](Get-SweepObjValue $k 'key' '') }
                    if (-not $key) { continue }
                    if (-not (Test-SweepPathKeyForm -Key $key)) { $items.Add((New-SweepItem -Surface $Surface -Key $key -OriginalPath $key -Resolved $null -Status '非路径键')); continue }
                    if ($written.ContainsKey($key)) { $items.Add((New-SweepItem -Surface $Surface -Key $key -OriginalPath $key -Resolved $null -Status '销账')); continue }
                    $items.Add((New-SweepItem -Surface $Surface -Key $key -OriginalPath $key -Resolved (Resolve-SweepKeyStatus -Index $Index -Key $key)))
                }
            }
        }
        'CatalogPsd1'
        {
            $b = Import-PowerShellDataFile -LiteralPath $Surface.Path
            $baseDir = Split-Path -Parent $Surface.Path
            foreach ($e in @($b.Entries))
            {
                $f = [string](Get-SweepObjValue $e 'File' '')
                if ($f)
                {
                    $rel = 'Frame/PowerShellScript/Baselines/' + (($f -replace '\\', '/').TrimStart('/'))
                    $items.Add((New-SweepItem -Surface $Surface -Key ('File=' + $f) -OriginalPath $rel -Resolved (Resolve-SweepKeyStatus -Index $Index -Key $rel)))
                }
                $c = [string](Get-SweepObjValue $e 'Consumer' '')
                foreach ($tok in @($c -split '\s*∧\s*'))
                {
                    $t = $tok.Trim()
                    if (-not $t) { continue }
                    if ($t -notmatch '\.(ps1|psm1|psd1)$') { $items.Add((New-SweepItem -Surface $Surface -Key ('Consumer=' + $t) -OriginalPath $t -Resolved $null -Status '非路径键')); continue }
                    $items.Add((New-SweepItem -Surface $Surface -Key ('Consumer=' + $t) -OriginalPath $t -Resolved (Resolve-SweepKeyStatus -Index $Index -Key $t)))
                }
            }
        }
        'GeneratedArtifacts'
        {
            $b = Import-PowerShellDataFile -LiteralPath $Surface.Path
            foreach ($a in @($b.Artifacts))
            {
                foreach ($f in @('Artifact', 'Generator'))
                {
                    $v = [string](Get-SweepObjValue $a $f '')
                    if (-not $v) { continue }
                    $rel = ($v -replace '\\', '/')
                    # 生成物常被 .gitignore 排除（如 ps-function-index.json），git 索引里看不到实体；
                    # 这类条目直接以磁盘为准，否则会把「已生成但不入库」误判成已删除。
                    $full = Join-Path $Root ($rel -replace '/', '\')
                    if (Test-Path -LiteralPath $full -PathType Leaf)
                    {
                        $items.Add([pscustomobject]@{ Surface = $name; Kind = $kind; Owner = [string]$Surface.Owner; Key = ($f + '=' + $v); OriginalPath = $rel; Status = '存活'; ResolvedPath = $rel; Note = '' })
                        continue
                    }
                    $items.Add((New-SweepItem -Surface $Surface -Key ($f + '=' + $v) -OriginalPath $rel -Resolved (Resolve-SweepKeyStatus -Index $Index -Key $rel)))
                }
            }
        }
        'GateRegistryPsd1'
        {
            $b = Import-PowerShellDataFile -LiteralPath $Surface.Path
            foreach ($k in @($b.Keys))
            {
                if ($k -in @('Schema')) { continue }
                $impl = [string](Get-SweepObjValue $b[$k] 'Impl' '')
                if (-not $impl) { continue }
                $items.Add((New-SweepItem -Surface $Surface -Key $k -OriginalPath $impl -Resolved (Resolve-SweepKeyStatus -Index $Index -Key $impl)))
            }
        }
        'PublicApiJson'
        {
            $j = Get-Content -LiteralPath $Surface.Path -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($r in @($j.roots))
            {
                $rel = (([string]$r) -replace '\\', '/')
                $full = Join-Path $Root ($rel -replace '/', '\')
                $status = if (Test-Path -LiteralPath $full -PathType Container) { '存活' } else { '目录缺失' }
                $items.Add([pscustomobject]@{ Surface = $name; Kind = $kind; Owner = [string]$Surface.Owner; Key = ('root=' + $rel); OriginalPath = $rel; Status = $status; ResolvedPath = $rel; Note = '生成物根；根消失 ⇒ API 面静默缩水' })
            }
        }
        'FallbackRegistry'
        {
            $j = Get-Content -LiteralPath $Surface.Path -Raw -Encoding UTF8 | ConvertFrom-Json
            $written = @{}
            foreach ($w in @((Get-SweepObjValue $j 'writeOffs' @())))
            {
                $wid = [string](Get-SweepObjValue $w 'id' '')
                if ($wid) { $written[$wid] = [string](Get-SweepObjValue $w 'OriginalPath' '') }
            }
            foreach ($e in @($j.entries))
            {
                $f = [string](Get-SweepObjValue $e 'file' '')
                if (-not $f) { continue }
                $id = [string](Get-SweepObjValue $e 'id' $f)
                $path = ($f -replace ':\d+$', '') -replace '\\', '/'
                $nameOnly = ($path -notmatch '/')
                $res = Resolve-SweepKeyStatus -Index $Index -Key $path -NameOnly:$nameOnly
                if ($written.ContainsKey($id))
                {
                    # 销账后不得复活：原路径重新出现 ⇒ 不可判定。
                    $status = if ($res.Status -eq '存活') { '销账复活' } else { '销账' }
                    $items.Add((New-SweepItem -Surface $Surface -Key $id -OriginalPath $path -Resolved $res -Status $status))
                    continue
                }
                $items.Add((New-SweepItem -Surface $Surface -Key $id -OriginalPath $path -Resolved $res))
            }
            foreach ($v in @($j.valueVisibility))
            {
                $f = [string](Get-SweepObjValue $v 'file' '')
                if (-not $f) { continue }
                $items.Add((New-SweepItem -Surface $Surface -Key ('visibility:' + [string](Get-SweepObjValue $v 'dimension' '')) -OriginalPath $f -Resolved (Resolve-SweepKeyStatus -Index $Index -Key $f)))
            }
        }
        'CatchTriage'
        {
            $j = Get-Content -LiteralPath $Surface.Path -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($e in @($j.items))
            {
                $f = [string](Get-SweepObjValue $e 'file' '')
                if (-not $f) { continue }
                $res = Resolve-SweepKeyStatus -Index $Index -Key $f
                $items.Add((New-SweepItem -Surface $Surface -Key ($f + ':' + [string](Get-SweepObjValue $e 'line' '')) -OriginalPath $f -Resolved $res))
            }
        }
        'ShaderBaseline'
        {
            $j = Get-Content -LiteralPath $Surface.Path -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($e in @($j.entries))
            {
                $k = [string](Get-SweepObjValue $e 'key' '')
                if (-not $k) { continue }
                if ($k -match '^(?<file>.+\.cs)::')
                {
                    $items.Add((New-SweepItem -Surface $Surface -Key $k -OriginalPath $Matches['file'] -Resolved (Resolve-SweepKeyStatus -Index $Index -Key $Matches['file'])))
                }
                else
                {
                    $items.Add((New-SweepItem -Surface $Surface -Key $k -OriginalPath $k -Resolved $null -Status '符号键'))
                }
            }
        }
        'ResidualTxt'
        {
            $lineNo = 0
            foreach ($line in @(Get-Content -LiteralPath $Surface.Path -Encoding UTF8))
            {
                $lineNo++
                $t = $line.Trim()
                if (-not $t -or $t.StartsWith('#')) { continue }
                if ($t -match '^(?<file>[A-Za-z0-9_.\-]+\.cs):(?<ln>\d+)')
                {
                    $f = $Matches['file']
                    $items.Add((New-SweepItem -Surface $Surface -Key ($f + ':' + $Matches['ln']) -OriginalPath $f -Resolved (Resolve-SweepKeyStatus -Index $Index -Key $f -NameOnly)))
                }
                else
                {
                    $items.Add([pscustomobject]@{ Surface = $name; Kind = $kind; Owner = [string]$Surface.Owner; Key = ('line' + $lineNo); OriginalPath = $t; Status = '非路径键'; ResolvedPath = ''; Note = '无法解析为 文件:行' })
                }
            }
        }
        'PendingWriteOffs'
        {
            $j = Get-Content -LiteralPath $Surface.Path -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($c in @($j.candidates))
            {
                if ([string](Get-SweepObjValue $c 'status' 'pending') -eq 'Applied') { continue }
                $key = [string](Get-SweepObjValue $c 'key' '')
                if (-not $key) { continue }
                $res = Resolve-SweepKeyStatus -Index $Index -Key $key
                # 实体仍在 ⇒ 只登记不销账（现在销账会立刻触发「销账后复活」）；
                # 实体已消失 ⇒ 必须立刻执行销账，否则就是「键消失无人喊」。
                $status = if ($res.Status -eq '存活') { '销账待删除' } else { '待销账' }
                $items.Add((New-SweepItem -Surface $Surface -Key $key -OriginalPath ([string](Get-SweepObjValue $c 'originalPath' $key)) -Resolved $res -Status $status))
            }
        }
        'SettingsKeyFields'
        {
            # 字段形态契约 path-key-form-v1 的另一半：Key 字段里的键必须指向现存目录（否则判据空转），
            # PhysicalDir 字段必须是存在的物理目录（KernelDirs 事故的反向防线）。
            $b = Import-PowerShellDataFile -LiteralPath $Surface.Path
            $forms = Get-SweepObjValue $b 'FieldForms' @{}
            foreach ($fieldName in @($forms.Keys))
            {
                $form = [string]$forms[$fieldName]
                $values = @((Get-SweepObjValue $b $fieldName @()) | ForEach-Object { [string]$_ })
                foreach ($v in $values)
                {
                    if ([string]::IsNullOrWhiteSpace($v)) { continue }
                    $key = "$fieldName=$v"
                    if ($form -eq 'Key')
                    {
                        if ($v -notmatch '^(ns|mod|dir|any):')
                        {
                            $items.Add([pscustomobject]@{ Surface = $name; Kind = $kind; Owner = [string]$Surface.Owner; Key = $key; OriginalPath = $v; Status = '形态错位'; ResolvedPath = ''; Note = 'Key 字段接受了非语义键（应由 FieldForms 校验拦截）' })
                            continue
                        }
                        $res = Resolve-SweepKeyStatus -Index $Index -Key $v
                        $items.Add((New-SweepItem -Surface $Surface -Key $key -OriginalPath $v -Resolved $res))
                    }
                    elseif ($form -eq 'PhysicalDir')
                    {
                        $rel = ($v -replace '\\', '/')
                        $full = if ([IO.Path]::IsPathRooted($v)) { $v } else { Join-Path $Root ($v -replace '/', '\') }
                        $status = if (Test-Path -LiteralPath $full -PathType Container) { '存活' } else { '目录缺失' }
                        $items.Add([pscustomobject]@{ Surface = $name; Kind = $kind; Owner = [string]$Surface.Owner; Key = $key; OriginalPath = $rel; Status = $status; ResolvedPath = $rel; Note = '物理路径字段（不允许语义键）' })
                    }
                }
            }
        }
        'CountOnly' { }
        default { }
    }

    return $items.ToArray()
}

function Invoke-RegistryKeySweep
{
    <#
    .SYNOPSIS
        一条命令跑出全仓登记面现状：逐键状态 + 每登记面存活率。
    .OUTPUTS
        [pscustomobject] Items / Surfaces / Summary / Fatal
    #>
    param([Parameter(Mandatory = $true)][string]$Root)

    $discovered = Get-RegistrySurfaces -Root $Root
    $fatal = [System.Collections.Generic.List[string]]::new()
    foreach ($m in @($discovered.Fatal)) { $fatal.Add($m) }

    $index = New-RegistryFileIndex -Root $Root
    $all = [System.Collections.Generic.List[object]]::new()
    $summary = [System.Collections.Generic.List[object]]::new()

    foreach ($s in @($discovered.Surfaces))
    {
        $items = @(Read-RegistrySurfaceItems -Surface $s -Root $Root -Index $index)
        foreach ($i in $items) { $all.Add($i) }

        $pathItems = @($items | Where-Object { $_.Status -notin @('符号键', '非路径键') })
        $alive = @($pathItems | Where-Object { $_.Status -in @('存活', '销账', '销账待删除') }).Count
        $moved = @($pathItems | Where-Object { $_.Status -eq '已移走' }).Count
        $missing = @($pathItems | Where-Object { $_.Status -in @('已删除', '目录缺失', '形态错位', '销账复活', '待销账') }).Count
        $ambiguous = @($pathItems | Where-Object { $_.Status -eq '同名歧义' }).Count
        $symbol = @($items | Where-Object { $_.Status -in @('符号键', '非路径键') }).Count

        # 已接 PathKeys 的基线：死键可判（fatal）；未迁移基线：死键列为 B3–B8 待迁移（WARN），
        # 与 CF-T-02 的分期策略一致 —— 迁移当天自动升级为 exit 2。
        $migrated = $true
        if ($s.Kind -eq 'ConstraintBaseline')
        {
            $psd = Import-PowerShellDataFile -LiteralPath $s.Path
            $migrated = $psd.ContainsKey('PathKeys')
        }

        $summary.Add([pscustomobject]@{
                Surface = $s.Name; Kind = $s.Kind; Owner = $s.Owner; Migrated = $migrated
                Total = $pathItems.Count; Alive = $alive; Moved = $moved; Missing = $missing; Ambiguous = $ambiguous; Symbol = $symbol
            })
    }

    $totals = [pscustomobject]@{
        Surfaces  = @($discovered.Surfaces).Count
        Total     = @($all | Where-Object { $_.Status -notin @('符号键', '非路径键') }).Count
        Alive     = @($all | Where-Object { $_.Status -in @('存活', '销账', '销账待删除') }).Count
        Moved     = @($all | Where-Object { $_.Status -eq '已移走' }).Count
        Missing   = @($all | Where-Object { $_.Status -in @('已删除', '目录缺失', '形态错位', '销账复活', '待销账') }).Count
        Ambiguous = @($all | Where-Object { $_.Status -eq '同名歧义' }).Count
        Symbol    = @($all | Where-Object { $_.Status -in @('符号键', '非路径键') }).Count
    }

    return [pscustomobject]@{
        Root     = $Root
        Items    = $all.ToArray()
        Surfaces = $summary.ToArray()
        Summary  = $totals
        Fatal    = $fatal.ToArray()
    }
}

function Write-RegistrySweepReport
{
    <#
    .SYNOPSIS
        常驻输出：总存活率 + 每登记面一行 + （-Detail 时）逐键表「基线 | 键 | 原指向 | 状态」。
    #>
    param(
        [Parameter(Mandatory = $true)]$Sweep,
        [switch]$Detail,
        [switch]$OnlyProblems
    )

    $t = $Sweep.Summary
    $color = if ($t.Missing -gt 0 -or $t.Ambiguous -gt 0) { 'Yellow' } else { 'Gray' }
    Write-Host ("[registry-sweep] 登记面 {0} 个｜可判路径条目 {1}｜存活 {2}｜已移走 {3}｜已删除 {4}｜同名歧义 {5}｜符号/非路径 {6}" -f `
            $t.Surfaces, $t.Total, $t.Alive, $t.Moved, $t.Missing, $t.Ambiguous, $t.Symbol) -ForegroundColor $color

    foreach ($s in @($Sweep.Surfaces))
    {
        $c = if ($s.Missing -gt 0 -or $s.Ambiguous -gt 0) { 'Yellow' } elseif ($s.Moved -gt 0) { 'DarkYellow' } else { 'Gray' }
        Write-Host ("  {0,-34} {1,-8} 存活 {2}/{3}｜已移走 {4}｜已删除 {5}｜歧义 {6}" -f `
                $s.Surface, $s.Owner, $s.Alive, $s.Total, $s.Moved, $s.Missing, $s.Ambiguous) -ForegroundColor $c
    }

    if ($Detail)
    {
        Write-Host ''
        Write-Host '基线 | 键 | 原指向 | 状态 | 新指向' -ForegroundColor Gray
        $rows = @($Sweep.Items | Where-Object { $_.Status -notin @('符号键', '非路径键') })
        if ($OnlyProblems) { $rows = @($rows | Where-Object { $_.Status -notin @('存活', '销账') }) }
        foreach ($i in ($rows | Sort-Object Surface, Status, Key))
        {
            $line = "{0} | {1} | {2} | {3}" -f $i.Surface, $i.Key, $i.OriginalPath, $i.Status
            if ($i.ResolvedPath) { $line += " | $($i.ResolvedPath)" }
            if ($i.Note) { $line += " | $($i.Note)" }
            $col = switch ($i.Status) { '存活' { 'DarkGray' } '销账' { 'DarkGray' } '已移走' { 'Yellow' } '同名歧义' { 'Magenta' } default { 'Red' } }
            Write-Host $line -ForegroundColor $col
        }
    }
}

function Get-RegistrySweepFatal
{
    <#
    .SYNOPSIS
        把清扫结果翻译成 fail-closed 结论：手写登记面的「已删除/歧义」与 schema 未识别 ⇒ Fatal；
        生成侧产物的死条目 ⇒ 单列「需重生成」，不算通过。
    #>
    param([Parameter(Mandatory = $true)]$Sweep)

    $fatal = [System.Collections.Generic.List[string]]::new()
    $regen = [System.Collections.Generic.List[string]]::new()
    $pending = [System.Collections.Generic.List[string]]::new()

    $migrated = @{}
    foreach ($s in @($Sweep.Surfaces)) { $migrated[$s.Surface] = [bool]$s.Migrated }

    foreach ($m in @($Sweep.Fatal)) { $fatal.Add($m) }
    foreach ($i in @($Sweep.Items))
    {
        if ($i.Status -in @('已删除', '目录缺失', '同名歧义', '形态错位', '销账复活', '待销账'))
        {
            $msg = "[{0}] {1} → {2}：{3}" -f $i.Surface, $i.Key, $i.OriginalPath, $i.Status
            if ($i.Note) { $msg += "（$($i.Note)）" }
            if ($i.Owner -eq 'generated') { $regen.Add($msg) }
            elseif ($i.Kind -eq 'ConstraintBaseline' -and -not $migrated[$i.Surface]) { $pending.Add($msg) }
            else { $fatal.Add($msg) }
        }
    }

    return [pscustomobject]@{ Fatal = $fatal.ToArray(); Regenerate = $regen.ToArray(); Pending = $pending.ToArray() }
}

Export-ModuleMember -Function @(
    'Get-RegistrySurfaces',
    'New-RegistryFileIndex',
    'Resolve-SweepKeyStatus',
    'Read-RegistrySurfaceItems',
    'Invoke-RegistryKeySweep',
    'Write-RegistrySweepReport',
    'Get-RegistrySweepFatal'
)
