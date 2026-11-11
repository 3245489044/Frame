#requires -Version 5.1
<#
.SYNOPSIS
    外观单源门禁的**唯一判据实现**（surface-single-source-v1 / surface-publish-single-entry-v1）。

.DESCRIPTION
    三道门禁共用本模块的谓词，避免「门脚本一套、负对照另一套」：
      · Get-SurfaceSingleSourceSpec        读取并校验可执行声明面（registry-closure-v1 + ruleVersion）
      · Get-SurfaceSingleSourceWall        读取墙侧声明（ConstraintWall.settings.psd1 的 SingleSourceTypes）
      · Get-SurfaceTypeDeclarations        扫描 *.cs 的类型声明（Key = 类型名；注释已剥离）
      · Test-SurfaceSingleSourceUniqueness 同名类型唯一（按目录判复制；Compat 转发别名需自证）
      · Test-SurfaceSingleSourcePlacement  单源类型只允许出现在登记目录
      · Test-SurfaceMaterialWriteCall      Set* 外部调用谓词（已降非公共 ⇒ 生产代码 0 处）
      · Get-SurfaceDecoratorEnabledWrite   SkinDecorator.Enabled 写入形态判定

    失败姿态一律 fail-closed：声明缺失/字段非法/范围为空 ⇒ throw（调用方转 exit 2），不返回空集冒充通过。
#>

$script:SpecRelativePath = 'Frame/PowerShellScript/Modules/Constraint/surface.single-source.registry.json'
$script:RequiredRuleVersion = 'surface-single-source-v1'
$script:RequiredCallSiteRuleVersion = 'surface-publish-single-entry-v1'

function Get-SurfaceSingleSourceSpecPath
{
    param([Parameter(Mandatory = $true)][string]$Root)
    return (Join-Path $Root ($script:SpecRelativePath -replace '/', '\'))
}

function Get-SurfaceSingleSourceSpec
{
    <#
    .SYNOPSIS
        读取并校验声明面；返回 { Path; Raw; Carrier; Required; Witness; Scope; CallSiteRule }。
    #>
    param([Parameter(Mandatory = $true)][string]$Root)

    $path = Get-SurfaceSingleSourceSpecPath -Root $Root
    if (-not (Test-Path -LiteralPath $path))
    {
        throw "单源声明面缺失：$path（判据无标的 ⇒ 拒绝假绿）"
    }

    $raw = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ([string]$raw.schema -ne 'registry-closure-v1')
    {
        throw "声明面 schema 非法：'$($raw.schema)'（仅接受 registry-closure-v1；surface-single-source-v1 是规则版本，见 ruleVersion）"
    }
    if ([string]$raw.ruleVersion -ne $script:RequiredRuleVersion)
    {
        throw "声明面 ruleVersion 非法：'$($raw.ruleVersion)'（本门只执行 '$($script:RequiredRuleVersion)'）"
    }

    $carriers = @($raw.carriers)
    if ($carriers.Count -ne 1)
    {
        throw "声明面必须恰有 1 个载体（实际 $($carriers.Count) 个）：$path"
    }
    $carrier = $carriers[0]
    if ([string]$carrier.mode -ne 'RequiredOnly')
    {
        throw "载体 mode 非法：'$($carrier.mode)'（单源类型只查缺口，且 duplicate 由本门独立判）"
    }

    $scope = $carrier.scope
    if ($null -eq $scope -or [string]$scope.kind -ne 'Directory')
    {
        throw '声明面 scope.kind 必须为 Directory（范围要靠磁盘事实锁住）'
    }

    $required = @($carrier.requiredKeys | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    $witness = @($scope.witnessKeys | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    if ($required.Count -eq 0)
    {
        throw '声明面 requiredKeys 为空（空必需集 ⇒ 求差恒通过）'
    }
    if ($witness.Count -eq 0)
    {
        throw '声明面 scope.witnessKeys 为空（范围可被整体缩小而不可见）'
    }

    $reqSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($k in $required) { [void]$reqSet.Add([string]$k) }
    $witSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($k in $witness) { [void]$witSet.Add([string]$k) }
    if (-not $reqSet.SetEquals($witSet))
    {
        throw ("声明面 requiredKeys 与 scope.witnessKeys 不一致（见证集必须等于必需集）：必需 [$($required -join ', ')] / 见证 [$($witness -join ', ')]")
    }

    $minimum = 0
    if ($null -eq $scope.expectedMinimum) { throw '声明面 scope.expectedMinimum 缺失（无下限见证）' }
    $minimum = [int]$scope.expectedMinimum
    if ($minimum -ne $required.Count)
    {
        throw "scope.expectedMinimum=$minimum 与必需类型数 $($required.Count) 不一致（范围下限必须等于必需集大小）"
    }

    $rule = $raw.surfaceCallSiteRule
    if ($null -eq $rule -or [string]$rule.version -ne $script:RequiredCallSiteRuleVersion)
    {
        throw "表面调用点规则缺失或版本非法（要求 '$($script:RequiredCallSiteRuleVersion)'）"
    }
    if ([string]::IsNullOrWhiteSpace([string]$rule.definitionFile))
    {
        throw '表面调用点规则缺 definitionFile'
    }
    if (@($rule.assemblyRoots).Count -eq 0)
    {
        throw '表面调用点规则缺 assemblyRoots（无装配根 ⇒ 无法判「每根一次 Publish」）'
    }

    return [pscustomobject]@{
        Path     = $path
        Raw      = $raw
        Carrier  = $carrier
        Required = $required
        Witness  = $witness
        Scope    = $scope
        CallSiteRule = $rule
    }
}

function Get-SurfaceSingleSourceWall
{
    <#
    .SYNOPSIS
        墙侧声明（唯一数据源 = ConstraintWall.settings.psd1）；缺键/空集即 throw。
    #>
    param([Parameter(Mandatory = $true)][string]$Root)

    Import-Module (Join-Path $Root 'Frame\PowerShellScript\Modules\Constraint\ConstraintWall.psm1') -Force -DisableNameChecking
    $catalog = Get-ConstraintWallCatalog -Root $Root

    $types = $catalog['SingleSourceTypes']
    if ($null -eq $types -or @($types.Keys).Count -eq 0)
    {
        throw 'ConstraintWall 缺 SingleSourceTypes（单源类型 → 允许目录 未登记 ⇒ 不可判定）'
    }

    $scanDirs = @($catalog['SingleSourceScanDirs'] | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    if ($scanDirs.Count -eq 0)
    {
        throw 'ConstraintWall 缺 SingleSourceScanDirs（无扫描面 ⇒ 判据空转）'
    }

    $callSite = $catalog['SurfaceMaterialCallSite']
    if ($null -eq $callSite)
    {
        throw 'ConstraintWall 缺 SurfaceMaterialCallSite（调用点白名单未登记 ⇒ 不可判定）'
    }

    return [pscustomobject]@{
        Root     = $Root
        Types    = $types
        ScanDirs = $scanDirs
        CallSite = $callSite
        Excludes = @($catalog.ExcludePathSegments)
    }
}

function Get-SurfaceScanFiles
{
    <#
    .SYNOPSIS
        目录登记项 → *.cs 绝对路径（按 ExcludePathSegments 过滤；目录缺失即 throw）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string[]]$Dirs,
        [AllowEmptyCollection()][string[]]$Excludes = @()
    )

    $files = [System.Collections.Generic.List[string]]::new()
    foreach ($rel in $Dirs)
    {
        $dir = Join-Path $Root (([string]$rel) -replace '/', '\')
        if (-not (Test-Path -LiteralPath $dir -PathType Container))
        {
            throw "扫描目录不存在：$rel（判据无标的 ⇒ 拒绝假绿）"
        }
        foreach ($f in @(Get-ChildItem -LiteralPath $dir -Recurse -File -Filter '*.cs' -ErrorAction Stop))
        {
            $full = $f.FullName -replace '\\', '/'
            $skip = $false
            foreach ($seg in $Excludes)
            {
                if ($full.Contains($seg)) { $skip = $true; break }
            }
            if (-not $skip) { $files.Add($f.FullName) }
        }
    }
    return @($files | Sort-Object -Unique)
}

function ConvertTo-SurfaceRelative
{
    param([string]$Root, [string]$Path)
    $full = [IO.Path]::GetFullPath($Path) -replace '\\', '/'
    $rootFull = ([IO.Path]::GetFullPath($Root) -replace '\\', '/').TrimEnd('/') + '/'
    if ($full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase))
    {
        return $full.Substring($rootFull.Length)
    }
    return $full
}

function Get-SurfaceTypeDeclarations
{
    <#
    .SYNOPSIS
        扫描类型声明；只保留 <Types> 里的类型名（Key = 类型名，partial 由调用方按目录合并）。
    .DESCRIPTION
        先按原始文本做「类型名是否出现」的预筛（大仓全量扫描的性能门槛），
        再对命中文件用 Get-CodeLines 剥注释后逐行判声明，避免把注释里的类名当成声明。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Files,
        [Parameter(Mandatory = $true)][string[]]$Types
    )

    if ($Types.Count -eq 0) { throw 'Get-SurfaceTypeDeclarations: Types 为空（判据无标的）' }

    if (-not (Get-Command -Name Get-CodeLines -ErrorAction SilentlyContinue))
    {
        $textOps = Join-Path $Root 'Frame\PowerShellScript\Operation\DSL\Meta\TextOps.psm1'
        if (-not (Test-Path -LiteralPath $textOps)) { throw "缺既有限枚举件 $textOps" }
        Import-Module -Name $textOps -Force
    }

    $rx = [regex]::new(
        '^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|internal|private|protected|static|sealed|abstract|partial|readonly|unsafe|new|file|ref)\s+)*(?:class|struct|interface|enum|record(?:\s+(?:class|struct))?)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)',
        [System.Text.RegularExpressions.RegexOptions]::Compiled)

    $wanted = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($t in $Types) { [void]$wanted.Add([string]$t) }

    $declarations = [System.Collections.Generic.List[object]]::new()
    foreach ($full in $Files)
    {
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }

        $raw = [IO.File]::ReadAllText($full)
        $hit = $false
        foreach ($t in $Types)
        {
            if ($raw.IndexOf([string]$t, [StringComparison]::Ordinal) -ge 0) { $hit = $true; break }
        }
        if (-not $hit) { continue }

        $rel = ConvertTo-SurfaceRelative -Root $Root -Path $full
        $dir = if ($rel.Contains('/')) { $rel.Substring(0, $rel.LastIndexOf('/')) } else { '' }

        foreach ($code in @(Get-CodeLines -Path $full -Language slash))
        {
            $text = [string]$code.Text
            $looksLikeType = $false
            foreach ($kw in @('class', 'struct', 'interface', 'enum', 'record'))
            {
                if ($text.IndexOf($kw, [StringComparison]::Ordinal) -ge 0) { $looksLikeType = $true; break }
            }
            if (-not $looksLikeType) { continue }

            $m = $rx.Match($text)
            if (-not $m.Success) { continue }
            $name = $m.Groups['name'].Value
            if (-not $wanted.Contains($name)) { continue }

            $declarations.Add([pscustomobject]@{
                    Type     = $name
                    File     = $rel
                    FullFile = $full
                    Dir      = $dir
                    Line     = [int]$code.Number
                })
        }
    }

    return $declarations.ToArray()
}

function Test-SurfaceAliasForwarding
{
    <#
    .SYNOPSIS
        兼容别名自证：文件必须转发到 Materials.<Type>.，且不得自持 enum/判定逻辑。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$FullFile,
        [Parameter(Mandatory = $true)][string]$Type
    )

    if (-not (Test-Path -LiteralPath $FullFile)) { return [pscustomobject]@{ Ok = $false; Reason = '别名文件不存在' } }
    $text = [IO.File]::ReadAllText($FullFile)

    if ($text.IndexOf('Materials.' + $Type + '.', [StringComparison]::Ordinal) -lt 0)
    {
        return [pscustomobject]@{ Ok = $false; Reason = "未转发到 Materials.$Type.（别名必须委托唯一实现）" }
    }
    if ([regex]::IsMatch($text, '\benum\s+' + [regex]::Escape($Type) + '\b'))
    {
        return [pscustomobject]@{ Ok = $false; Reason = '别名自持同名 enum（词表分叉，不是转发）' }
    }
    return [pscustomobject]@{ Ok = $true; Reason = '' }
}

function Test-SurfaceSingleSourceUniqueness
{
    <#
    .SYNOPSIS
        同名类型唯一：同一类型名不得在两个不同目录各有一份声明。
    .DESCRIPTION
        partial 合并口径：同一目录内的多处声明（含 Foo.Db.cs）算一份；不同目录 = 复制。
        AliasDirs 命中且通过转发自证的声明不计入重复（P6 前的有期限宽限）。
    #>
    param(
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$Declarations,
        [Parameter(Mandatory = $true)][string[]]$Required,
        [Parameter(Mandatory = $true)]$TypeDirs,
        [string]$Id = 'U'
    )

    $issues = [System.Collections.Generic.List[string]]::new()

    foreach ($type in $Required)
    {
        $decls = @($Declarations | Where-Object { [string]$_.Type -eq $type })
        if ($decls.Count -eq 0)
        {
            $issues.Add("[$Id-GAP] 必需单源类型缺失：$type（范围内 0 处声明）")
            continue
        }

        $entry = $null
        if ($TypeDirs -is [System.Collections.IDictionary] -and $TypeDirs.Contains($type)) { $entry = $TypeDirs[$type] }
        $aliasDirs = @()
        if ($null -ne $entry -and $null -ne $entry.AliasDirs) { $aliasDirs = @($entry.AliasDirs) }

        $primary = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $aliased = [System.Collections.Generic.List[object]]::new()

        foreach ($d in $decls)
        {
            $isAlias = $false
            foreach ($a in $aliasDirs)
            {
                $prefix = ([string]$a).TrimEnd('/', '\') + '/'
                if (([string]$d.Dir + '/').StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { $isAlias = $true; break }
            }
            if ($isAlias)
            {
                $proof = Test-SurfaceAliasForwarding -FullFile $d.FullFile -Type $type
                if (-not $proof.Ok)
                {
                    $issues.Add("[$Id-ALIAS] $type 的兼容别名未自证：$($d.File):$($d.Line)（$($proof.Reason)）")
                }
                $aliased.Add($d)
                continue
            }
            [void]$primary.Add([string]$d.Dir)
        }

        if ($primary.Count -gt 1)
        {
            $whereParts = [System.Collections.Generic.List[string]]::new()
            foreach ($d in $decls)
            {
                $inAlias = $false
                foreach ($a in $aliasDirs)
                {
                    if (([string]$d.Dir + '/').StartsWith(([string]$a).TrimEnd('/', '\') + '/', [StringComparison]::OrdinalIgnoreCase)) { $inAlias = $true; break }
                }
                if (-not $inAlias) { $whereParts.Add("$($d.Dir)（$($d.File):$($d.Line)）") }
            }
            $issues.Add("[$Id-DUP] 单源类型在多个目录各有一份声明：$type → $($whereParts -join '；')")
        }
    }

    return $issues
}

function Test-SurfaceSingleSourcePlacement
{
    <#
    .SYNOPSIS
        单源类型只允许出现在登记目录（Dirs；AliasDirs 需转发自证）。
    #>
    param(
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$Declarations,
        [Parameter(Mandatory = $true)]$TypeDirs,
        [string]$Id = 'P'
    )

    $issues = [System.Collections.Generic.List[string]]::new()
    $seen = @{}

    foreach ($d in @($Declarations))
    {
        $type = [string]$d.Type
        $entry = $null
        if ($TypeDirs -is [System.Collections.IDictionary] -and $TypeDirs.Contains($type)) { $entry = $TypeDirs[$type] }
        if ($null -eq $entry)
        {
            $issues.Add("[$Id-UNREG] 类型 $type 出现在扫描面但未在 SingleSourceTypes 登记：$($d.File):$($d.Line)")
            continue
        }

        $seen[$type] = $true
        $relDir = ([string]$d.Dir).TrimEnd('/', '\')

        $allowed = $false
        foreach ($dir in @($entry.Dirs))
        {
            $prefix = ([string]$dir).TrimEnd('/', '\')
            if ($relDir -eq $prefix -or ($relDir + '/').StartsWith($prefix + '/', [StringComparison]::OrdinalIgnoreCase))
            {
                $allowed = $true; break
            }
        }
        if ($allowed) { continue }

        $isAlias = $false
        foreach ($dir in @($entry.AliasDirs))
        {
            $prefix = ([string]$dir).TrimEnd('/', '\')
            if ($relDir -eq $prefix -or ($relDir + '/').StartsWith($prefix + '/', [StringComparison]::OrdinalIgnoreCase))
            {
                $isAlias = $true; break
            }
        }
        if ($isAlias)
        {
            $proof = Test-SurfaceAliasForwarding -FullFile $d.FullFile -Type $type
            if ($proof.Ok) { continue }
            $issues.Add("[$Id-ALIAS] $type 位于别名目录但未自证：$($d.File):$($d.Line)（$($proof.Reason)）")
            continue
        }

        $issues.Add("[$Id-OUT] 单源类型出现在未登记目录：$type @ $($d.Dir)（$($d.File):$($d.Line)）；允许：$((@($entry.Dirs)) -join ' | ')")
    }

    foreach ($type in @($TypeDirs.Keys))
    {
        if (-not $seen.ContainsKey([string]$type))
        {
            $issues.Add("[$Id-VACUOUS] 类型 $type 在扫描面 0 处声明（白名单空转 ⇒ 拒绝假绿）")
        }
    }

    return $issues
}

function Test-SurfaceMaterialWriteCall
{
    <#
    .SYNOPSIS
        Set* 外部调用谓词（同一正则供正/负对照复用）。
    #>
    param(
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Text,
        [Parameter(Mandatory = $true)][string[]]$Members
    )

    $alt = ($Members | ForEach-Object { [regex]::Escape([string]$_) }) -join '|'
    $rx = [regex]::new('(?<![A-Za-z0-9_])(?:SurfaceMaterialCatalog|SkinMaterialCatalog)\s*\.\s*(?:' + $alt + ')\s*\(')
    return $rx.IsMatch($Text)
}

function Test-SurfacePublishCall
{
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string]$Text)
    return [regex]::IsMatch($Text, '(?<![A-Za-z0-9_])SurfaceMaterialCatalog\s*\.\s*Publish\s*\(')
}

function Get-SurfaceDecoratorEnabledWrite
{
    <#
    .SYNOPSIS
        判定一行是否为 SkinDecorator.Enabled 写入；返回 { IsWrite; Ok; Value }。
    .DESCRIPTION
        合法取值只有两种：硬 false（失败回落）、*HasPublishedSurfaces（启用判据单源）。
    #>
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string]$Text)

    $m = [regex]::Match($Text, '(?<![A-Za-z0-9_])SkinDecorator\s*\.\s*Enabled\s*=\s*(?<rhs>[^;]+)')
    if (-not $m.Success) { return [pscustomobject]@{ IsWrite = $false; Ok = $true; Value = '' } }

    $rhs = $m.Groups['rhs'].Value.Trim()
    $ok = ($rhs -eq 'false') -or [regex]::IsMatch($rhs, 'HasPublishedSurfaces$')
    return [pscustomobject]@{ IsWrite = $true; Ok = $ok; Value = $rhs }
}

Export-ModuleMember -Function @(
    'Get-SurfaceSingleSourceSpecPath',
    'Get-SurfaceSingleSourceSpec',
    'Get-SurfaceSingleSourceWall',
    'Get-SurfaceScanFiles',
    'ConvertTo-SurfaceRelative',
    'Get-SurfaceTypeDeclarations',
    'Test-SurfaceAliasForwarding',
    'Test-SurfaceSingleSourceUniqueness',
    'Test-SurfaceSingleSourcePlacement',
    'Test-SurfaceMaterialWriteCall',
    'Test-SurfacePublishCall',
    'Get-SurfaceDecoratorEnabledWrite'
)
