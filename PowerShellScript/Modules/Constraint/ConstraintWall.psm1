# ConstraintWall.psm1
# 约束墙（Wall）侧判据的**单一实现**：门禁脚本与正负对照共用同一谓词，避免「控制样本」与「扫描面」两套判据。
# 依赖既有框架：Get-CodeLines（TextOps.psm1）做行级枚举并剥离注释；不在本件重造文本扫描。

$script:CatalogCache = @{}
$script:RuleRegexCache = @{}
$script:DirResolveCache = @{}
$script:DirPrefixCache = @{}

# 语义路径键解析（path-key-v1）唯一实现：ConstraintWall 只消费，不复制键语法。
function Import-ConstraintWallPathKeys
{
    if (Get-Command Resolve-PathKeyScope -ErrorAction SilentlyContinue) { return }
    $p = Join-Path $PSScriptRoot 'PathKeys.psm1'
    if (-not (Test-Path -LiteralPath $p)) { throw "ConstraintWall: 缺路径键解析件 $p" }
    Import-Module -Name $p -Force -DisableNameChecking
}

function Resolve-ConstraintWallDirRelative
{
    <#
    .SYNOPSIS
        目录登记项（dir: / mod: / any: / 旧物理路径）→ 仓库相对目录（posix，无尾斜杠）。
    .DESCRIPTION
        解析失败即抛（禁静默空集）；any: 返回其枚举根，供前缀判据使用。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Key
    )
    $cacheKey = ([IO.Path]::GetFullPath($Root).TrimEnd('\', '/')) + '|' + $Key
    if ($script:DirResolveCache.ContainsKey($cacheKey)) { return $script:DirResolveCache[$cacheKey] }
    Import-ConstraintWallPathKeys
    $scopes = @(Resolve-PathKeyScope -Root $Root -Key $Key)
    if ($scopes.Count -eq 0) { throw "ConstraintWall: 目录登记项解析为空 '$Key'（判据无标的 ⇒ 拒绝假绿）" }
    $script:DirResolveCache[$cacheKey] = [string]$scopes[0].RelativePath
    return $script:DirResolveCache[$cacheKey]
}

function Get-ConstraintWallCachedRegex
{
    param(
        [Parameter(Mandatory = $true)][string]$Key,
        [Parameter(Mandatory = $true)][string]$Pattern
    )
    if ($script:RuleRegexCache.ContainsKey($Key)) { return $script:RuleRegexCache[$Key] }
    $rx = [regex]::new($Pattern, [System.Text.RegularExpressions.RegexOptions]::Compiled)
    $script:RuleRegexCache[$Key] = $rx
    return $rx
}

function Get-ConstraintWallCatalog
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Root
    )

    $key = $Root.TrimEnd('\', '/')
    if ($script:CatalogCache.ContainsKey($key)) { return $script:CatalogCache[$key] }

    $path = Join-Path $Root 'Frame\PowerShellScript\Modules\Constraint\ConstraintWall.settings.psd1'
    if (-not (Test-Path -LiteralPath $path))
    {
        throw "ConstraintWall: 缺判据登记表 $path"
    }

    $catalog = Import-PowerShellDataFile -LiteralPath $path
    # 字段形态 fail-closed（path-key-form-v1）：消费语义决定可接受形态；放错形态 ⇒ exit 2。
    # 放在 catalog 入口，保证所有消费本表的门禁都不会在「配了但判空集」的状态下给出 0/1。
    Import-ConstraintWallPathKeys
    $null = Assert-PathKeyFieldForms -Root $key -SettingsPath $path
    # 解析 dir:/mod:/any: 目录登记项需要仓库根；随 catalog 缓存，避免逐条判据重复传参。
    $catalog['_Root'] = $key
    $script:CatalogCache[$key] = $catalog
    return $catalog
}

function Import-ConstraintWallTextOps
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Root
    )

    if (Get-Command Get-CodeLines -ErrorAction SilentlyContinue) { return }
    $path = Join-Path $Root 'Frame\PowerShellScript\Operation\DSL\Meta\TextOps.psm1'
    if (-not (Test-Path -LiteralPath $path))
    {
        throw "ConstraintWall: 缺既有限枚举件 $path"
    }
    Import-Module -Name $path -Force
}

function ConvertTo-ConstraintWallRelative
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Path
    )

    $full = [IO.Path]::GetFullPath($Path)
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if (-not $full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase))
    {
        return ($full -replace '\\', '/')
    }
    return ($full.Substring($rootFull.Length) -replace '\\', '/')
}

function Get-ConstraintWallScanFiles
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Rule
    )

    $catalog = Get-ConstraintWallCatalog -Root $Root
    $dirs = switch ($Rule)
    {
        'W01-ImplRef' { $catalog.DeclarationDirs }
        'W02-SurfaceDeny' { $catalog.DeclarationDirs }
        'W03-MutableConfigDecl' { $catalog.CoreDirs }
        'W04-ConfigMutation' { $catalog.ImplScopeDirs }
        'W05-ConfigConstruction' { $catalog.ImplScopeDirs }
        'W07-PlatformType' { $catalog.ImplScopeDirs }
        'W08-AmbientLookup' { $catalog.ImplScopeDirs }
        'W09-StaticMutableField' { $catalog.ImplScopeDirs }
        'W11-ConfigDefaultFallback' { $catalog.ImplScopeDirs }
        'W13-SnapshotOnly' { $catalog.ImplScopeDirs }
        default { throw "ConstraintWall: 未登记规则 '$Rule'" }
    }

    $excludes = @($catalog.ExcludePathSegments)
    $files = [System.Collections.Generic.List[string]]::new()
    foreach ($relKey in @($dirs))
    {
        # 登记面可为 dir: / mod: / any: / 旧物理路径；解析失败即抛（禁空集假绿）。
        $rel = Resolve-ConstraintWallDirRelative -Root $Root -Key ([string]$relKey)
        $dir = Join-Path $Root ($rel -replace '/', '\')
        if (-not (Test-Path -LiteralPath $dir -PathType Container))
        {
            throw "ConstraintWall: 扫描目录不存在 $relKey → $rel（判据无标的 ⇒ 拒绝假绿）"
        }

        foreach ($f in @(Get-ChildItem -LiteralPath $dir -Recurse -File -Filter '*.cs' -ErrorAction Stop))
        {
            $full = $f.FullName -replace '\\', '/'
            $skip = $false
            foreach ($seg in $excludes)
            {
                if ($full.Contains($seg)) { $skip = $true; break }
            }
            if (-not $skip) { $files.Add($full) }
        }
    }

    $declarationFree = $Rule -in @('W04-ConfigMutation', 'W11-ConfigDefaultFallback', 'W13-SnapshotOnly')
    if ($declarationFree)
    {
        # 声明面（TConfig/Models 等）本身就是可变配置模型的定义处，不参与「实现侧持有/写/缺省」判定。
        $files = @($files | Where-Object {
                -not (Test-ConstraintWallInDeclarationDir -Root $Root -Catalog $catalog -RelativePath (ConvertTo-ConstraintWallRelative -Root $Root -Path $_))
            })
    }

    return @($files | Sort-Object -Unique)
}

function Get-ConstraintWallDirPrefixes
{
    <#
    .SYNOPSIS
        目录登记面 → 已解析的前缀数组（带尾斜杠），按 Root+登记面缓存。
    .DESCRIPTION
        解析是「每文件/每行判据的前置」，必须只做一次：逐行调用 Resolve-* 会让函数调用开销
        压过判据本身（实测 W07 全量从 ~2min 退化到 8min+）。语义不变：仍是同一解析件的结果。
    #>
    param(
        [Parameter(Mandatory = $true)]$Catalog,
        [Parameter(Mandatory = $true)][ValidateSet('DeclarationDirs', 'PlatformDirs')][string]$Property,
        [string]$Root = ''
    )

    $keys = @($Catalog.$Property)
    $rootKey = if ($Root) { ([IO.Path]::GetFullPath($Root).TrimEnd('\', '/')) } else { '<noroot>' }
    $cacheKey = $rootKey + '|' + $Property + '|' + ($keys -join ';')
    if ($script:DirPrefixCache.ContainsKey($cacheKey)) { return $script:DirPrefixCache[$cacheKey] }

    $prefixes = [System.Collections.Generic.List[string]]::new()
    foreach ($k in $keys)
    {
        $dir = if ($Root) { Resolve-ConstraintWallDirRelative -Root $Root -Key ([string]$k) } else { [string]$k }
        $prefixes.Add($dir.TrimEnd('/', '\') + '/')
    }
    $arr = $prefixes.ToArray()
    $script:DirPrefixCache[$cacheKey] = $arr
    return $arr
}

function Test-ConstraintWallInDeclarationDir
{
    param(
        [Parameter(Mandatory = $true)]$Catalog,
        [Parameter(Mandatory = $true)][string]$RelativePath,
        [string]$Root = ''
    )
    foreach ($prefix in @(Get-ConstraintWallDirPrefixes -Catalog $Catalog -Property 'DeclarationDirs' -Root $Root))
    {
        if ($RelativePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}

function Test-ConstraintWallInPlatformDir
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Catalog,
        [Parameter(Mandatory = $true)][string]$RelativePath,
        [string]$Root = ''
    )

    foreach ($prefix in @(Get-ConstraintWallDirPrefixes -Catalog $Catalog -Property 'PlatformDirs' -Root $Root))
    {
        if ($RelativePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    if ($RelativePath -match '/Platform/' -or $RelativePath -match '/WinForms/') { return $true }
    return $false
}

function Test-ConstraintWallLine
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Catalog,
        [Parameter(Mandatory = $true)][string]$Rule,
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Text,
        [string]$RelativePath = ''
    )

    $trim = $Text.Trim()

    switch ($Rule)
    {
        'W01-ImplRef'
        {
            if ($trim.StartsWith('using '))
            {
                # 别名形式 `using X = A.B.Type;`：若 RHS 末段是已登记的配置模型（D 自身类型），
                # 属「D 模型寄居在 I 命名空间」的结构债，不作为**依赖 I 类型**计（避免同程序集自引用假阳）。
                $alias = [regex]::Match($trim, 'using\s+[A-Za-z_][A-Za-z0-9_]*\s*=\s*(?<rhs>[A-Za-z0-9_.]+)\s*;')
                if ($alias.Success)
                {
                    $tail = ($alias.Groups['rhs'].Value -split '\.')[-1]
                    if ($tail -in @($Catalog.MutableConfigTypes)) { return $false }
                }
                foreach ($ns in @($Catalog.ImplNamespacePrefixes))
                {
                    if ([regex]::IsMatch($trim, 'using\s+(?:[A-Za-z_][A-Za-z0-9_]*\s*=\s*)?' + [regex]::Escape($ns) + '(?=\.|;|\s)')) { return $true }
                }
                return $false
            }
            foreach ($ns in @($Catalog.ImplNamespacePrefixes))
            {
                if ([regex]::IsMatch($Text, '\b' + [regex]::Escape($ns) + '\.')) { return $true }
            }
            return $false
        }

        'W02-SurfaceDeny'
        {
            foreach ($token in @($Catalog.DeclarationDenyTokens))
            {
                if ($token -match '\.')
                {
                    if ($Text.Contains($token)) { return $true }
                }
                elseif ([regex]::IsMatch($Text, '\b' + [regex]::Escape($token) + '\b')) { return $true }
            }
            return $false
        }

        'W03-MutableConfigDecl'
        {
            foreach ($type in @($Catalog.MutableConfigTypes))
            {
                $t = [regex]::Escape($type)
                # 显式类型 + 标识符 + 声明终结符：字段/参数/局部/属性。
                foreach ($m in [regex]::Matches($Text, '(?<![A-Za-z0-9_.])' + $t + '\s*(?:<[^>]*>)?\s*[?]?\s*(?:\[\s*\])?\s+[A-Za-z_][A-Za-z0-9_]*\s*(?=[=;,){])'))
                {
                    $before = $Text.Substring(0, $m.Index)
                    if ($before -match 'new\s+$') { continue }
                    return $true
                }
                # 作为泛型实参持有（List<NodeConfig> 等）。
                if ([regex]::IsMatch($Text, '<\s*' + $t + '\s*>')) { return $true }
            }
            return $false
        }

        'W05-ConfigConstruction'
        {
            foreach ($type in @($Catalog.MutableConfigTypes))
            {
                $t = [regex]::Escape($type)
                if ([regex]::IsMatch($Text, '\bnew\s+(?:[A-Za-z_][A-Za-z0-9_.]*\.)?' + $t + '\b')) { return $true }
                if ([regex]::IsMatch($Text, '\bDeserialize(?:Object)?\s*<\s*' + $t + '\s*>')) { return $true }
            }
            return $false
        }

        'W07-PlatformType'
        {
            if ($RelativePath -ne '' -and (Test-ConstraintWallInPlatformDir -Catalog $Catalog -RelativePath $RelativePath -Root ([string]$Catalog['_Root']))) { return $false }
            foreach ($token in @($Catalog.PlatformTokens))
            {
                if ($token -match '\.')
                {
                    if ($Text.Contains($token)) { return $true }
                }
                elseif ([regex]::IsMatch($Text, '\b' + [regex]::Escape($token) + '\b')) { return $true }
            }
            return $false
        }

        'W08-AmbientLookup'
        {
            foreach ($pattern in @($Catalog.AmbientPatterns))
            {
                if ([regex]::IsMatch($Text, $pattern)) { return $true }
            }
            return $false
        }

        'W09-StaticMutableField'
        {
            if ($Text -notmatch '\bstatic\b') { return $false }
            if ($Text.Contains('=>')) { return $false }   # 表达式体属性/方法不是可变静态状态
            if ([regex]::IsMatch($Text, '\bstatic\s+(?:readonly|const|class|struct|interface|enum|partial|void|event|delegate)\b')) { return $false }

            # 声明头 = 首个 `=` / `;` / `{` 之前的文本；含 `(` 视为方法/元组返回/参数表，排除。
            $cut = $Text.Length
            foreach ($ch in @('=', ';', '{'))
            {
                $i = $Text.IndexOf($ch)
                if ($i -ge 0 -and $i -lt $cut) { $cut = $i }
            }
            $head = $Text.Substring(0, $cut)
            if ($head -notmatch '\bstatic\b') { return $false }
            if ($head.Contains('(')) { return $false }

            # 头尾部必须是「类型 + 标识符」，且标识符不是修饰符/关键字。
            $tail = [regex]::Match($head, '\b(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*$')
            if (-not $tail.Success) { return $false }
            $name = $tail.Groups['name'].Value
            if ($name -in @('static', 'readonly', 'volatile', 'new', 'public', 'private', 'protected', 'internal', 'unsafe', 'extern')) { return $false }
            return $true
        }

        'W04-ConfigMutation'
        {
            # C 侧组合根白名单：合法装载/组合不判。
            foreach ($d in @($Catalog.ComposeWriteWhitelistDirs))
            {
                $prefix = $d.TrimEnd('/', '\') + '/'
                if ($RelativePath -ne '' -and $RelativePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { return $false }
            }

            # 构造 + 对象初始化由 W05 管；本规则只判「已持有配置上的写」。
            if ([regex]::IsMatch($Text, '\bnew\s+[A-Za-z_]')) { return $false }

            foreach ($seg in @($Catalog.ConfigWriteReceiverSegments))
            {
                # `<seg>.<member> <op>`：op 必须是赋值类，且排除 `==` / `=>`。
                $rx = Get-ConstraintWallCachedRegex -Key ('W04:' + $seg) -Pattern ('(?<![A-Za-z0-9_])' + [regex]::Escape($seg) + '\s*\.\s*[A-Za-z_]\w*\s*(?<op>=(?![=>])|\+=|-=|\*=|/=|%=|&=|\|=|\^=|<<=|>>=|\?\?=)')
                if ($rx.IsMatch($Text)) { return $true }
            }
            return $false
        }

        'W11-ConfigDefaultFallback'
        {
            # 缺省值必须回到声明面（模板/工厂）单源；就地 `?? <literal>` 是第二真源。
            $names = @($Catalog.ConfigFieldNames)
            if ($names.Count -eq 0)
            {
                throw 'W11-ConfigDefaultFallback: 缺 ConfigFieldNames（字段索引未接入 ⇒ 不可判定，拒绝空转通过）'
            }
            $alt = ($names | Sort-Object -Unique | ForEach-Object { [regex]::Escape($_) }) -join '|'
            $segs = @($Catalog.ConfigWriteReceiverSegments) | ForEach-Object { [regex]::Escape($_) }
            if ($segs.Count -eq 0) { throw 'W11-ConfigDefaultFallback: 缺 ConfigWriteReceiverSegments（接收段未登记 ⇒ 不可判定）' }
            $rx = Get-ConstraintWallCachedRegex -Key 'W11-match' -Pattern ('(?<![A-Za-z0-9_])(?:' + ($segs -join '|') + ')\s*\.\s*(?<f>[A-Za-z_]\w*)\s*\?\?\s*(?:true|false|null|-?[0-9]+(?:\.[0-9]+)?|"[^"]*"|''[^'']*'')')
            $setKey = 'W11set:' + $alt
            if (-not $script:RuleRegexCache.ContainsKey($setKey))
            {
                $set = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
                foreach ($n in $names) { [void]$set.Add($n) }
                $script:RuleRegexCache[$setKey] = $set
            }
            $fieldSet = $script:RuleRegexCache[$setKey]
            foreach ($m in $rx.Matches($Text))
            {
                if ($fieldSet.Contains($m.Groups['f'].Value)) { return $true }
            }
            return $false
        }

        'W13-SnapshotOnly'
        {
            # 标的形态 `ConfigSnapshot<T>` 本身不是违规；只判 T 的裸持有。
            $spans = @([regex]::Matches($Text, 'ConfigSnapshot\s*<[^<>]*>') | ForEach-Object {
                    [pscustomobject]@{ Start = $_.Index; End = $_.Index + $_.Length }
                })

            foreach ($type in @($Catalog.MutableConfigTypes))
            {
                $t = [regex]::Escape($type)
                $rxDecl = Get-ConstraintWallCachedRegex -Key ('W13-decl:' + $type) -Pattern ('(?<![A-Za-z0-9_.])' + $t + '\s*(?:<[^>]*>)?\s*[?]?\s*(?:\[\s*\])?\s+[A-Za-z_][A-Za-z0-9_]*\s*(?=[=;,){])')
                foreach ($m in $rxDecl.Matches($Text))
                {
                    $insideSnapshot = $false
                    foreach ($s in $spans)
                    {
                        if ($m.Index -ge $s.Start -and $m.Index -lt $s.End) { $insideSnapshot = $true; break }
                    }
                    if ($insideSnapshot) { continue }
                    $before = $Text.Substring(0, $m.Index)
                    if ($before -match 'new\s+$') { continue }   # 构造由 W05 管
                    return $true
                }
                # 作为裸泛型实参持有（List<NodeConfig> 等）；`ConfigSnapshot<T>` 已在 spans 内排除。
                $rxGeneric = Get-ConstraintWallCachedRegex -Key ('W13-generic:' + $type) -Pattern ('<\s*' + $t + '\s*>')
                foreach ($m in $rxGeneric.Matches($Text))
                {
                    $insideSnapshot = $false
                    foreach ($s in $spans)
                    {
                        if ($m.Index -ge $s.Start -and $m.Index -lt $s.End) { $insideSnapshot = $true; break }
                    }
                    if (-not $insideSnapshot) { return $true }
                }
            }
            return $false
        }
    }

    throw "ConstraintWall: 未登记规则 '$Rule'"
}

function Get-ConstraintWallHits
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Rule,
        [hashtable]$Catalog
    )

    Import-ConstraintWallTextOps -Root $Root
    if ($null -eq $Catalog) { $Catalog = Get-ConstraintWallCatalog -Root $Root }
    $files = Get-ConstraintWallScanFiles -Root $Root -Rule $Rule

    $includeUsing = $Rule -in @('W01-ImplRef', 'W07-PlatformType')
    $hits = [System.Collections.Generic.List[object]]::new()

    foreach ($full in $files)
    {
        $rel = ConvertTo-ConstraintWallRelative -Root $Root -Path $full
        $lines = @(Get-CodeLines -Path $full -Language slash)
        foreach ($code in $lines)
        {
            $text = [string]$code.Text
            $trim = $text.Trim()
            if ($trim.StartsWith('namespace ')) { continue }
            if (-not $includeUsing -and $trim.StartsWith('using ')) { continue }
            if (Test-ConstraintWallLine -Catalog $Catalog -Rule $Rule -Text $text -RelativePath $rel)
            {
                $hits.Add([pscustomobject]@{
                        Rule = $Rule
                        File = $rel
                        Line = [int]$code.Number
                        Text = $trim
                    })
            }
        }
    }

    return $hits
}

function Get-ConstraintWallCounts
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][AllowEmptyCollection()]$Hits,
        # 传入扫描面索引时，按语义键（ns:/mod:）计数；否则保持旧的物理路径计数。
        $KeyIndex = $null,
        # 显式豁免键（基线 Exemptions）：已复核、不计入棘轮的命中，不参与「只减不增」计数。
        [AllowEmptyCollection()][string[]]$ExcludeKeys = @()
    )

    if ($null -ne $KeyIndex) { Import-ConstraintWallPathKeys }
    $excluded = @{}
    foreach ($k in @($ExcludeKeys)) { if (-not [string]::IsNullOrWhiteSpace($k)) { $excluded[[string]$k] = $true } }
    $counts = @{}
    foreach ($h in @($Hits))
    {
        $key = if ($null -ne $KeyIndex)
        {
            $rel = ConvertTo-ConstraintWallRelative -Root ([string]$KeyIndex.Root) -Path ([string]$h.File)
            ConvertTo-PathKey -Index $KeyIndex -RelativePath $rel
        }
        else { [string]$h.File }
        if ($excluded.ContainsKey($key)) { continue }
        if ($counts.ContainsKey($key)) { $counts[$key] = [int]$counts[$key] + 1 }
        else { $counts[$key] = 1 }
    }
    return $counts
}

function Get-ConstraintWallScanSurface
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Rule
    )

    return @(Get-ConstraintWallScanFiles -Root $Root -Rule $Rule)
}
