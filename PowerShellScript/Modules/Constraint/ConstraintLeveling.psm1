# ConstraintLeveling.psm1
# 分级（Leveling）静态判据 —— 墙侧单源。
#
# 分工：
#   · 声明数据 = Projects/Plug/Agent/leveling.json（rules / external / waivers）
#   · 目录清单 = ConstraintWall.settings.psd1（CoreDirs / KernelDirs …）——**值由墙侧维护**，
#     本模块只经 leveling.json 的 external 键读取，不复制任何一份清单。
#   · 判据实现 = 本文件；C# Modules.Leveling 承担装配期/运行期（同一份声明，不同消费面）。
#
# 与 C# 对齐的口径（改这里必须同步 Modules.Leveling/LevelPath.cs、LevelSpecValidator.cs）：
#   · 规则二选一：dir（前缀命中）或 glob（** / * / ?，大小写不敏感）
#   · 命中多条 ⇒ 取 literal 字符数最多者；同分且级别不同 ⇒ 冲突（判红，不猜）
#   · 一条都不命中 ⇒ 未定级（G-001，不降级为 other）
#   · 级别秩：core=2 > semi-core=1 > other=0；from 秩 > to 秩 = 反向依赖（G-003）
#
# 失败姿态：声明文件缺失、schema 不符、external 键缺失/空 ⇒ 抛（禁静默空集）。

Set-StrictMode -Version 2.0

$script:LevelRanks = @{
    'core'      = 2
    'semi-core' = 1
    'other'     = 0
}

function Get-ConstraintLevelRank {
    param([string]$Level, [hashtable]$Ranks = $null)
    if ([string]::IsNullOrWhiteSpace($Level)) { return -1 }
    $key = $Level.Trim().ToLowerInvariant()
    $table = if ($null -ne $Ranks) { $Ranks } else { $script:LevelRanks }
    if (-not $table.ContainsKey($key)) { return -1 }
    return [int]$table[$key]
}

function ConvertTo-ConstraintLevelPath {
    param([string]$Path)
    if ($null -eq $Path) { return '' }
    $p = $Path.Replace('\', '/')
    while ($p.Contains('//')) { $p = $p.Replace('//', '/') }
    $p = $p.Trim()
    if ($p.EndsWith('/')) { $p = $p.TrimEnd('/') }
    return $p
}

function Get-ConstraintLevelRelativePath {
    param([string]$Root, [string]$Path)
    $full = [System.IO.Path]::GetFullPath($Path)
    $rootFull = [System.IO.Path]::GetFullPath($Root)
    if (-not $rootFull.EndsWith([System.IO.Path]::DirectorySeparatorChar)) {
        $rootFull = $rootFull + [System.IO.Path]::DirectorySeparatorChar
    }
    if ($full.StartsWith($rootFull, [System.StringComparison]::OrdinalIgnoreCase)) {
        return ConvertTo-ConstraintLevelPath $full.Substring($rootFull.Length)
    }
    return ConvertTo-ConstraintLevelPath $full
}

function Test-ConstraintLevelSegment {
    param([string]$Text, [string]$Pattern)
    $rx = '^' + ([regex]::Escape($Pattern).Replace('\*\*', '.*').Replace('\*', '[^/]*').Replace('\?', '[^/]')) + '$'
    return [regex]::IsMatch($Text, $rx, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
}

function Test-ConstraintLevelGlobAt {
    param([string[]]$Segments, [int]$Index, [string[]]$Pattern, [int]$PatternIndex)
    if ($PatternIndex -ge $Pattern.Count) { return ($Index -eq $Segments.Count) }
    $p = $Pattern[$PatternIndex]
    if ($p -eq '**') {
        if ($PatternIndex -eq $Pattern.Count - 1) { return $true }
        for ($i = $Index; $i -le $Segments.Count; $i++) {
            if (Test-ConstraintLevelGlobAt -Segments $Segments -Index $i -Pattern $Pattern -PatternIndex ($PatternIndex + 1)) { return $true }
        }
        return $false
    }
    if ($Index -ge $Segments.Count) { return $false }
    if (-not (Test-ConstraintLevelSegment -Text $Segments[$Index] -Pattern $p)) { return $false }
    return (Test-ConstraintLevelGlobAt -Segments $Segments -Index ($Index + 1) -Pattern $Pattern -PatternIndex ($PatternIndex + 1))
}

function Test-ConstraintLevelGlob {
    param([string]$Path, [string]$Pattern)
    $segs = @((ConvertTo-ConstraintLevelPath $Path).Split('/') | Where-Object { $_ -ne '' })
    $pats = @((ConvertTo-ConstraintLevelPath $Pattern).Split('/') | Where-Object { $_ -ne '' })
    if ($pats.Count -eq 0) { return $false }
    return (Test-ConstraintLevelGlobAt -Segments $segs -Index 0 -Pattern $pats -PatternIndex 0)
}

function Get-ConstraintLevelLiteralScore {
    param([string]$Target)
    return (($Target.ToCharArray() | Where-Object { $_ -ne '*' -and $_ -ne '?' -and $_ -ne '/' }).Count)
}

function Read-ConstraintLevelWallArray {
    param([string]$Path, [string]$Key)
    if (-not (Test-Path -LiteralPath $Path)) {
        throw "分级声明引用的既有登记表不存在：$Path（缺失即抛，禁静默空集）"
    }
    $data = Import-PowerShellDataFile -LiteralPath $Path
    if (-not $data.ContainsKey($Key)) {
        throw "登记表 '$Path' 缺数组键 '$Key'（分级声明不得引用不存在的键）"
    }
    $values = @($data[$Key] | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    if ($values.Count -eq 0) {
        throw "登记表 '$Path' 的数组键 '$Key' 为空（空清单不可作为分级依据）"
    }
    return $values
}

<#
.SYNOPSIS
    解析分级声明（唯一读声明处）。
.DESCRIPTION
    external 键在此展开为普通规则；键缺失/为空即抛——这正是「分级框架建好但没接线」的暴露点。
#>
function Get-ConstraintLevelingSpec {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [string]$SpecPath = 'Projects/Plug/Agent/leveling.json'
    )
    $relative = ConvertTo-ConstraintLevelPath $SpecPath
    $full = if ([System.IO.Path]::IsPathRooted($SpecPath)) { $SpecPath } else { Join-Path $Root ($relative -replace '/', '\') }
    if (-not (Test-Path -LiteralPath $full)) {
        throw "分级声明不存在：$full"
    }

    $json = Get-Content -LiteralPath $full -Raw -Encoding UTF8 | ConvertFrom-Json
    $schema = [string]$json.schema
    if ($schema -ne 'leveling-spec-v1') {
        throw "分级声明 schema 不支持：'$schema'（仅支持 'leveling-spec-v1'）：$full"
    }

    $baseDir = Split-Path -Parent $full
    $rootText = [string]$json.root
    $declaredRoot = if ([string]::IsNullOrWhiteSpace($rootText)) { $baseDir }
                    elseif ([System.IO.Path]::IsPathRooted($rootText)) { [System.IO.Path]::GetFullPath($rootText) }
                    else { [System.IO.Path]::GetFullPath((Join-Path $baseDir $rootText)) }

    # 多层定义：levels（可选）。未声明 ⇒ 内置三级（core=2 / semi-core=1 / other=0）。
    $ranks = @{}
    $hasLevels = ($null -ne $json) -and (@($json.PSObject.Properties.Name) -contains 'levels')
    if ($hasLevels) {
        foreach ($lv in @($json.levels)) {
            $name = [string]$lv.name
            if ([string]::IsNullOrWhiteSpace($name)) { throw "级别定义缺 name：$full" }
            $rankProp = @($lv.PSObject.Properties.Name) -contains 'rank'
            if (-not $rankProp -or $null -eq $lv.rank) { throw "级别 '$name' 缺 rank：$full" }
            $key = $name.Trim().ToLowerInvariant()
            if ($ranks.ContainsKey($key)) { throw "级别名重复：'$name'（$full）" }
            $ranks[$key] = [int]$lv.rank
        }
        if ($ranks.Count -eq 0) { throw "'levels' 不能为空数组（至少一层）：$full" }
    }
    else {
        $ranks = @{ 'core' = 2; 'semi-core' = 1; 'other' = 0 }
    }

    $rules = New-Object System.Collections.Generic.List[object]
    foreach ($r in @($json.rules)) {
        $prop = { param($n) if (@($r.PSObject.Properties.Name) -contains $n) { return [string]$r.$n } else { return '' } }
        $hasDir = -not [string]::IsNullOrWhiteSpace((& $prop 'dir'))
        $hasGlob = -not [string]::IsNullOrWhiteSpace((& $prop 'glob'))
        if ($hasDir -eq $hasGlob) { throw "规则 '$(& $prop 'id')' 必须且只能声明 'dir' 或 'glob' 之一：$full" }
        $target = if ($hasDir) { & $prop 'dir' } else { & $prop 'glob' }
        $target = ConvertTo-ConstraintLevelPath $target
        $levelText = & $prop 'level'
        $rank = Get-ConstraintLevelRank $levelText -Ranks $ranks
        if ($rank -lt 0) {
            throw "规则 '$(& $prop 'id')' 的 level 非法：'$levelText'（允许：$($ranks.Keys -join ' / ')）：$full"
        }
        $rules.Add([pscustomobject]@{
            Id     = (& $prop 'id')
            Level  = $levelText.Trim().ToLowerInvariant()
            Rank   = $rank
            Kind   = if ($hasDir) { 'dir' } else { 'glob' }
            Target = $target
            Score  = (Get-ConstraintLevelLiteralScore $target)
            Origin = $relative
        })
    }

    $externals = New-Object System.Collections.Generic.List[object]
    foreach ($e in @($json.external)) {
        if ($null -eq $e) { continue }
        $eProp = { param($n) if (@($e.PSObject.Properties.Name) -contains $n) { return [string]$e.$n } else { return '' } }
        $extId = & $eProp 'id'
        $fileRel = ConvertTo-ConstraintLevelPath (& $eProp 'file')
        $key = & $eProp 'key'
        if ([string]::IsNullOrWhiteSpace($extId) -or [string]::IsNullOrWhiteSpace($fileRel) -or [string]::IsNullOrWhiteSpace($key)) {
            throw "'external' 元素缺 id/file/key：$full"
        }
        $rank = Get-ConstraintLevelRank (& $eProp 'level') -Ranks $ranks
        if ($rank -lt 0) { throw "'external'（$extId）缺合法 level：$full（允许：$($ranks.Keys -join ' / ')）" }

        $fileFull = Join-Path $declaredRoot ($fileRel -replace '/', '\')
        $values = Read-ConstraintLevelWallArray -Path $fileFull -Key $key
        for ($i = 0; $i -lt $values.Count; $i++) {
            $target = ConvertTo-ConstraintLevelPath ([string]$values[$i])
            $rules.Add([pscustomobject]@{
                Id     = ('{0}:{1}:{2}' -f $extId, $key, $i)
                Level  = ([string]$e.level).Trim().ToLowerInvariant()
                Rank   = $rank
                Kind   = 'dir'
                Target = $target
                Score  = (Get-ConstraintLevelLiteralScore $target)
                Origin = ('{0}({1})' -f $fileFull, $key)
            })
        }
        $externals.Add([pscustomobject]@{
            Id      = $extId
            File    = $fileFull
            Key     = $key
            Level   = (& $eProp 'level').Trim().ToLowerInvariant()
            Count   = $values.Count
            Values  = @($values)
        })
    }

    $waivers = New-Object System.Collections.Generic.List[object]
    foreach ($w in @($json.waivers)) {
        if ($null -eq $w) { continue }
        $wProp = { param($n) if (@($w.PSObject.Properties.Name) -contains $n) { return [string]$w.$n } else { return '' } }
        $waivers.Add([pscustomobject]@{
            RuleId  = (& $wProp 'ruleId')
            From    = ConvertTo-ConstraintLevelPath (& $wProp 'from')
            To      = ConvertTo-ConstraintLevelPath (& $wProp 'to')
            Reason  = (& $wProp 'reason')
            MaxUses = if ([string]::IsNullOrWhiteSpace((& $wProp 'maxUses'))) { 1 } else { [int](& $wProp 'maxUses') }
        })
    }

    return [pscustomobject]@{
        Root      = $declaredRoot
        SpecPath  = $full
        Relative  = $relative
        Schema    = $schema
        Rules     = $rules.ToArray()
        Externals = $externals.ToArray()
        Waivers   = $waivers.ToArray()
        Policy    = $json.policy
        Ranks     = $ranks
    }
}

<#
.SYNOPSIS
    文件 → 级别（dir 前缀 / glob；取 literal 最长；同分异级 = 冲突）。
#>
function Resolve-ConstraintLevel {
    param(
        [Parameter(Mandatory = $true)]$Spec,
        [Parameter(Mandatory = $true)][string]$Path
    )
    $rel = ConvertTo-ConstraintLevelPath $Path
    $specRanks = if (@($Spec.PSObject.Properties.Name) -contains 'Ranks') { $Spec.Ranks } else { $null }
    $best = -1
    $hits = New-Object System.Collections.Generic.List[object]
    foreach ($rule in $Spec.Rules) {
        $matched = $false
        if ($rule.Kind -eq 'dir') {
            $d = $rule.Target
            $matched = ($rel -eq $d) -or $rel.StartsWith($d + '/', [System.StringComparison]::OrdinalIgnoreCase)
        }
        else {
            $matched = Test-ConstraintLevelGlob -Path $rel -Pattern $rule.Target
        }
        if (-not $matched) { continue }
        if ($rule.Score -gt $best) {
            $best = $rule.Score
            $hits.Clear()
            $hits.Add($rule)
        }
        elseif ($rule.Score -eq $best) {
            $hits.Add($rule)
        }
    }

    if ($hits.Count -eq 0) {
        return [pscustomobject]@{ Level = ''; Rank = -1; RuleId = ''; Ambiguous = $false; Hits = @() }
    }

    $levels = @($hits | ForEach-Object { $_.Level } | Sort-Object -Unique)
    return [pscustomobject]@{
        Level     = $levels[0]
        Rank      = (Get-ConstraintLevelRank $levels[0] -Ranks $specRanks)
        RuleId    = ($hits | ForEach-Object { $_.Id }) -join '|'
        Ambiguous = ($levels.Count -gt 1)
        Hits      = $hits.ToArray()
    }
}

<#
.SYNOPSIS
    声明自证（不碰工作树内容，只核结构）：id 重复 / 同目标异级 / dir 不存在。
#>
function Test-ConstraintLevelingDeclaration {
    param([Parameter(Mandatory = $true)]$Spec)
    $issues = New-Object System.Collections.Generic.List[string]

    if ($Spec.Rules.Count -eq 0) { $issues.Add('(rules) 至少需要一条级别声明规则；无规则即所有文件未定级') }

    $byId = @{}
    $byTarget = @{}
    foreach ($rule in $Spec.Rules) {
        if ([string]::IsNullOrWhiteSpace($rule.Id)) { $issues.Add('(rules) 存在空 id 规则'); continue }
        if ($byId.ContainsKey($rule.Id)) { $issues.Add("规则 id 重复：'$($rule.Id)'") } else { $byId[$rule.Id] = $rule }

        if ($rule.Rank -lt 0) {
            $allowed = if (@($Spec.PSObject.Properties.Name) -contains 'Ranks') { $Spec.Ranks.Keys -join ' / ' } else { 'core / semi-core / other' }
            $issues.Add("规则 '$($rule.Id)' 的 level 非法（允许：$allowed）")
        }

        $key = '{0}:{1}' -f $rule.Kind, $rule.Target
        if ($byTarget.ContainsKey($key) -and $byTarget[$key] -ne $rule.Level) {
            $issues.Add("同一目标被判成不同级别：'$($rule.Target)' → $($byTarget[$key]) / $($rule.Level)")
        }
        else { $byTarget[$key] = $rule.Level }

        if ($rule.Kind -eq 'dir') {
            $dir = Join-Path $Spec.Root ($rule.Target -replace '/', '\')
            if (-not (Test-Path -LiteralPath $dir)) {
                $issues.Add("规则 '$($rule.Id)' 的目录不存在：$($rule.Target)（G-011：声明的扫描面必须有盘上实体）")
            }
        }
    }

    foreach ($ext in $Spec.Externals) {
        if ($ext.Count -le 0) {
            $issues.Add("external '$($ext.Id)' 解析出 0 条目录（键 '$($ext.Key)' 在 $($ext.File)）：分级不生效")
        }
    }

    return $issues.ToArray()
}

<#
.SYNOPSIS
    枚举声明根下的待判文件（排除生成物/退役目录）。
#>
function Get-ConstraintLevelingFiles {
    param(
        [Parameter(Mandatory = $true)]$Spec,
        [string]$RelativeBase = 'Projects/Plug/Agent',
        [string[]]$Filter = @('*.cs')
    )
    $baseDir = Join-Path $Spec.Root ($RelativeBase -replace '/', '\')
    if (-not (Test-Path -LiteralPath $baseDir)) { return @() }
    $files = @()
    foreach ($f in $Filter) {
        $files += Get-ChildItem -LiteralPath $baseDir -Recurse -File -Filter $f -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\(obj|bin|_deprecated|\.vs)\\' }
    }
    return @($files | ForEach-Object { Get-ConstraintLevelRelativePath -Root $Spec.Root -Path $_.FullName })
}

<#
.SYNOPSIS
    工程图：csproj → ProjectReference 的越级边（编译期真依赖，非词法近似）。
#>
function Get-ConstraintLevelingProjectEdges {
    param(
        [Parameter(Mandatory = $true)]$Spec,
        [string]$RelativeBase = 'Projects/Plug/Agent'
    )
    $baseDir = Join-Path $Spec.Root ($RelativeBase -replace '/', '\')
    if (-not (Test-Path -LiteralPath $baseDir)) { return @() }

    $edges = New-Object System.Collections.Generic.List[object]
    $projects = @(Get-ChildItem -LiteralPath $baseDir -Recurse -File -Filter *.csproj -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' })

    foreach ($proj in $projects) {
        $fromRel = Get-ConstraintLevelRelativePath -Root $Spec.Root -Path $proj.FullName
        $from = Resolve-ConstraintLevel -Spec $Spec -Path $fromRel
        if ($from.Rank -lt 0) { continue }

        $text = Get-Content -LiteralPath $proj.FullName -Raw -Encoding UTF8
        foreach ($m in [regex]::Matches($text, '<ProjectReference\s+[^>]*Include\s*=\s*"([^"]+)"')) {
            $inc = $m.Groups[1].Value -replace '\\', '/'
            $targetFull = [System.IO.Path]::GetFullPath((Join-Path $proj.DirectoryName ($m.Groups[1].Value -replace '/', '\')))
            $toRel = Get-ConstraintLevelRelativePath -Root $Spec.Root -Path $targetFull
            $to = Resolve-ConstraintLevel -Spec $Spec -Path $toRel
            $edges.Add([pscustomobject]@{
                From       = $fromRel
                To         = $toRel
                FromLevel  = $from.Level
                FromRank   = $from.Rank
                ToLevel    = $to.Level
                ToRank     = $to.Rank
                IncludeRaw = $inc
            })
        }
    }
    return $edges.ToArray()
}

<#
.SYNOPSIS
    词法图：Agent 树内 `using` → 目标命名空间声明目录的越级边。
.DESCRIPTION
    代理口径：命名空间不是文件，故先建 namespace→目录 索引，再按目标目录定级。
    目标命名空间若声明在**多个级别**的目录下 ⇒ 该边记为 Ambiguous（不计红，单列），
    避免把「同名命名空间跨层」误判成越级。只扫 Agent 树，Frame 侧目标由 KernelDirs 前缀定级，不入本索引。
#>
function Get-ConstraintLevelingUsingEdges {
    param(
        [Parameter(Mandatory = $true)]$Spec,
        [string]$RelativeBase = 'Projects/Plug/Agent'
    )
    $files = Get-ConstraintLevelingFiles -Spec $Spec -RelativeBase $RelativeBase -Filter @('*.cs')
    $specRanks = if (@($Spec.PSObject.Properties.Name) -contains 'Ranks') { $Spec.Ranks } else { $null }

    $nsIndex = @{}
    $fileUsings = @{}
    $fileLevel = @{}

    $usingRx = [regex]::new('(?m)^\s*using\s+(?:static\s+)?(?:[A-Za-z_][\w]*\s*=\s*)?([A-Za-z_][\w\.]*)\s*;')
    $nsRx = [regex]::new('(?m)^\s*namespace\s+([A-Za-z_][\w\.]*)')

    foreach ($rel in $files) {
        $level = Resolve-ConstraintLevel -Spec $Spec -Path $rel
        $fileLevel[$rel] = $level
        $full = Join-Path $Spec.Root ($rel -replace '/', '\')
        $text = [System.IO.File]::ReadAllText($full)
        $usings = New-Object System.Collections.Generic.List[string]
        foreach ($m in $usingRx.Matches($text)) { $usings.Add($m.Groups[1].Value) }
        $fileUsings[$rel] = $usings
        $nsM = $nsRx.Match($text)
        if ($nsM.Success) {
            $ns = $nsM.Groups[1].Value
            $dir = $rel
            if ($dir.Contains('/')) { $dir = $dir.Substring(0, $dir.LastIndexOf('/')) } else { $dir = '' }
            if (-not $nsIndex.ContainsKey($ns)) { $nsIndex[$ns] = New-Object System.Collections.Generic.List[string] }
            if (-not $nsIndex[$ns].Contains($dir)) { $nsIndex[$ns].Add($dir) }
        }
    }

    $edges = New-Object System.Collections.Generic.List[object]
    foreach ($rel in $fileUsings.Keys) {
        $from = $fileLevel[$rel]
        if ($from.Rank -le 0) { continue }
        foreach ($u in $fileUsings[$rel]) {
            if (-not $u.StartsWith('Agent', [System.StringComparison]::Ordinal)) { continue }
            if (-not $nsIndex.ContainsKey($u)) { continue }
            $targetDirs = @($nsIndex[$u])
            $targetLevels = @($targetDirs | ForEach-Object { (Resolve-ConstraintLevel -Spec $Spec -Path $_).Level } | Sort-Object -Unique)
            $ambiguous = ($targetLevels.Count -gt 1)
            $worst = $targetLevels[0]
            $worstRank = Get-ConstraintLevelRank $worst -Ranks $specRanks
            if ($worstRank -lt 0) { continue }
            if ($from.Rank -le $worstRank) { continue }
            $edges.Add([pscustomobject]@{
                From      = $rel
                To        = $u
                FromLevel = $from.Level
                FromRank  = $from.Rank
                ToLevel   = $worst
                ToRank    = $worstRank
                Ambiguous = $ambiguous
            })
        }
    }
    return $edges.ToArray()
}

<#
.SYNOPSIS
    GlobalUsings.cs 的归级一致性。
.DESCRIPTION
    该文件物理上只有一份（src/GlobalUsings.cs），但被各消费工程以 <Compile Include> 链接，
    逻辑上是「各工程各自一份」。故其级别应等于**消费工程级别的最大值**（语义面全在最上层消费方）。
    本函数从 csproj 反推消费工程，比对声明里给它的级别；不一致 ⇒ 报。
#>
function Test-ConstraintLevelingGlobalUsings {
    param(
        [Parameter(Mandatory = $true)]$Spec,
        [string]$RelativeFile = 'Projects/Plug/Agent/src/GlobalUsings.cs'
    )
    $issues = New-Object System.Collections.Generic.List[string]
    $target = ConvertTo-ConstraintLevelPath $RelativeFile
    $declared = Resolve-ConstraintLevel -Spec $Spec -Path $target
    if ($declared.Rank -lt 0) {
        $issues.Add("GlobalUsings 未定级：$target（恒 other 会让 core 消费方被判反向依赖）")
        return [pscustomobject]@{ Declared = $declared; Consumers = @(); ExpectedLevel = ''; Issues = $issues.ToArray() }
    }

    $baseDir = Join-Path $Spec.Root 'Projects\Plug\Agent'
    $consumers = New-Object System.Collections.Generic.List[object]
    $maxRank = -1
    $maxLevel = ''
    foreach ($proj in @(Get-ChildItem -LiteralPath $baseDir -Recurse -File -Filter *.csproj -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' })) {
        $projRel = Get-ConstraintLevelRelativePath -Root $Spec.Root -Path $proj.FullName
        $projLevel = Resolve-ConstraintLevel -Spec $Spec -Path $projRel
        if ($projLevel.Rank -lt 0) { continue }
        foreach ($inc in ([regex]::Matches((Get-Content -LiteralPath $proj.FullName -Raw -Encoding UTF8), '<Compile\s+[^>]*Include\s*=\s*"([^"]+)"')) | ForEach-Object { $_.Groups[1].Value }) {
            $incPath = $inc -replace '\\', '/'
            if (-not $incPath.EndsWith('GlobalUsings.cs', [System.StringComparison]::OrdinalIgnoreCase)) { continue }
            $consumers.Add([pscustomobject]@{ Project = $projRel; Level = $projLevel.Level })
            if ($projLevel.Rank -gt $maxRank) {
                $maxRank = $projLevel.Rank
                $maxLevel = $projLevel.Level
            }
        }
    }

    if ($consumers.Count -eq 0) {
        $issues.Add("GlobalUsings 无消费工程登记：$target（<Compile Include> 未找到，归级口径失去依据）")
    }
    elseif ($declared.Level -ne $maxLevel) {
        $issues.Add("GlobalUsings 归级与消费工程不符：声明 $($declared.Level)，消费工程最高级 $maxLevel（$($consumers.Count) 个消费方）")
    }

    return [pscustomobject]@{ Declared = $declared; Consumers = $consumers.ToArray(); ExpectedLevel = $maxLevel; Issues = $issues.ToArray() }
}

Export-ModuleMember -Function Get-ConstraintLevelRank, ConvertTo-ConstraintLevelPath, Get-ConstraintLevelRelativePath,
    Test-ConstraintLevelGlob, Get-ConstraintLevelingSpec, Resolve-ConstraintLevel, Test-ConstraintLevelingDeclaration,
    Get-ConstraintLevelingFiles, Get-ConstraintLevelingProjectEdges, Get-ConstraintLevelingUsingEdges,
    Test-ConstraintLevelingGlobalUsings
