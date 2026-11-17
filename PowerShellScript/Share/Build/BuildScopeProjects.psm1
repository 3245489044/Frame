#requires -Version 7.0
<#
.SYNOPSIS
    构建作用域 → 工程集展开器（单一实现）—— 目标 id / 构建 profile → 有序 .csproj 集。

.DESCRIPTION
    图数据唯一真源 = Projects\BuildFramework\Graph\props\BuildTargetMap.props（本件只读，不复制图）。
      · .csproj 目标 ⇒ 直接取；
      · .sln 目标   ⇒ 复用 StringTools 的 ConvertFrom-SlnFile（禁第二份 sln 文本解析）；
      · .slnx 目标  ⇒ 解析 <Solution><Project Path="..."/>（XML，单一实现）。
    未登记 id / 未知 profile / 展开为空 / 工程缺失 ⇒ throw（fail-closed；禁静默降级为全量）。

    依赖方向：Frame 侧模块不得引用 Projects 侧模块（只读 props 文件）。
    消费方：Projects\BuildFramework\Plan\New-LaunchBuildPlan.ps1（launch 票据生成）。
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-BuildScopeTargetGraph {
    <#
    .SYNOPSIS
        读取 BuildTargetMap.props 的目标表与 profile 表（只读结构事实）。
    #>
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $propsPath = Join-Path $RepoRoot 'Projects\BuildFramework\Graph\props\BuildTargetMap.props'
    if (-not (Test-Path -LiteralPath $propsPath -PathType Leaf)) {
        throw "构建图 props 缺失：$propsPath（禁以空图代替）"
    }
    [xml]$doc = Get-Content -LiteralPath $propsPath -Raw -Encoding UTF8

    $targets = [ordered]@{}
    foreach ($node in @($doc.SelectNodes('//DistributionTarget'))) {
        $id = [string]$node.Include
        if ([string]::IsNullOrWhiteSpace($id)) { continue }
        $targets[$id] = [pscustomobject]@{
            Id        = $id
            Path      = ([string]$node.Path) -replace '/', '\'
            Kind      = [string]$node.Kind
            Order     = [int]$node.Order
            # 反向消费边（声明面单源）：本目标产出的产物被哪些目标消费。
            # 消费方必须先见「前置目标」建完（见 Resolve-BuildScopePrerequisiteTargets）。
            Consumers = @(([string]$node.Consumers) -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        }
    }
    if ($targets.Count -eq 0) { throw "构建图目标为空：$propsPath" }

    $profiles = @{}
    foreach ($node in @($doc.SelectNodes('//DistributionProfile'))) {
        $id = [string]$node.Include
        if ([string]::IsNullOrWhiteSpace($id)) { continue }
        $profiles[$id] = @(([string]$node.Targets) -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    }

    return [pscustomobject]@{ Targets = $targets; Profiles = $profiles; Source = $propsPath }
}

function ConvertFrom-BuildSlnProjectList {
    <#
    .SYNOPSIS
        .sln 文本 → 工程绝对路径（复用 StringTools；相对 sln 目录）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$SlnPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot
    )

    $modulePath = Join-Path $RepoRoot 'Frame\PowerShellScript\Modules\StringTools\StringTools.StructuredText.psm1'
    if (-not (Test-Path -LiteralPath $modulePath -PathType Leaf)) { throw "StringTools 模块缺失：$modulePath" }
    Import-Module $modulePath -Force -DisableNameChecking

    $sln = ConvertFrom-SlnFile -Path $SlnPath
    if ($null -eq $sln) { throw "sln 不可解析：$SlnPath" }
    $slnDir = Split-Path -Parent $SlnPath
    foreach ($p in @($sln.Projects)) {
        $rel = [string]$p.Path
        if ($rel -notmatch '(?i)\.csproj$') { continue }
        Join-Path $slnDir ($rel -replace '/', '\')
    }
}

function ConvertFrom-BuildSlnxProjectList {
    <#
    .SYNOPSIS
        .slnx（XML）→ 工程绝对路径（相对 slnx 目录）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$SlnxPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot
    )

    [xml]$doc = Get-Content -LiteralPath $SlnxPath -Raw -Encoding UTF8
    $dir = Split-Path -Parent $SlnxPath
    foreach ($node in @($doc.SelectNodes('//Project'))) {
        $rel = [string]$node.Path
        if ($rel -notmatch '(?i)\.csproj$') { continue }
        if ([IO.Path]::IsPathRooted($rel)) { [IO.Path]::GetFullPath(($rel -replace '/', '\')) }
        else { Join-Path $dir ($rel -replace '/', '\') }
    }
}

function Resolve-BuildScopeProjects {
    <#
    .SYNOPSIS
        把目标 id 集 / 构建 profile 归一为有序仓库相对 .csproj 集。
    .PARAMETER Ids
        目标 id（可逗号分隔多值）；与 -Profile 同给时须 ⊆ profile。
    .PARAMETER Profile
        构建 profile（BuildTargetMap.props 的 DistributionProfile）。
    .OUTPUTS
        string[] 仓库相对路径（去重；target 声明序 → 文件内序）
    #>
    [CmdletBinding(DefaultParameterSetName = 'Ids')]
    param(
        [Parameter(ParameterSetName = 'Ids')]
        [Parameter(ParameterSetName = 'Profile')]
        [string[]]$Ids = @(),

        [Parameter(ParameterSetName = 'Profile')]
        [string]$Profile = '',

        [string]$RepoRoot = ''
    )

    $root = if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
        ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))).TrimEnd('\')
    }
    else { ([IO.Path]::GetFullPath($RepoRoot)).TrimEnd('\') }
    $graph = Get-BuildScopeTargetGraph -RepoRoot $root

    $wanted = @($Ids | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    $declared = [System.Collections.Generic.List[string]]::new()

    if (-not [string]::IsNullOrWhiteSpace($Profile)) {
        if (-not $graph.Profiles.ContainsKey($Profile)) { throw "未知构建 profile：$Profile" }
        $profileIds = @($graph.Profiles[$Profile])
        if ($wanted.Count -gt 0) {
            foreach ($w in $wanted) {
                if ($profileIds -notcontains $w) { throw "目标 id '$w' 不在 profile '$Profile' 内（fail-closed）" }
                $declared.Add($w)
            }
        }
        else {
            foreach ($id in $profileIds) { $declared.Add($id) }
        }
    }
    else {
        foreach ($id in $wanted) { $declared.Add($id) }
    }
    if ($declared.Count -eq 0) { throw '作用域为空（无 target id / profile；禁以空集代替）' }

    $result = [System.Collections.Generic.List[string]]::new()
    $seen = @{}
    foreach ($id in $declared) {
        if (-not $graph.Targets.Contains($id)) { throw "未登记构建目标：$id" }
        $spec = $graph.Targets[$id]
        if ([string]::IsNullOrWhiteSpace([string]$spec.Path)) { throw "目标 $id 缺 Path（构建图不完整）" }
        $abs = if ([IO.Path]::IsPathRooted([string]$spec.Path)) { [string]$spec.Path } else { Join-Path $root ([string]$spec.Path) }
        $abs = [IO.Path]::GetFullPath($abs)
        if (-not (Test-Path -LiteralPath $abs -PathType Leaf)) { throw "目标 $id 的构建入口不存在：$($spec.Path)" }

        if ($abs -match '(?i)\.csproj$') { $projects = @($abs) }
        elseif ($abs -match '(?i)\.sln$') { $projects = @(ConvertFrom-BuildSlnProjectList -SlnPath $abs -RepoRoot $root) }
        elseif ($abs -match '(?i)\.slnx$') { $projects = @(ConvertFrom-BuildSlnxProjectList -SlnxPath $abs -RepoRoot $root) }
        else { throw "目标 $id 的构建入口既非 .csproj 也非 .sln/.slnx：$($spec.Path)" }

        if ($projects.Count -eq 0) { throw "目标 $id 展开为空（$($spec.Path)）" }
        foreach ($p in $projects) {
            $norm = ([IO.Path]::GetFullPath($p)).TrimEnd('\')
            if (-not (Test-Path -LiteralPath $norm -PathType Leaf)) { throw "展开工程不存在：$norm（目标 $id）" }
            if ($norm.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { $rel = $norm.Substring($root.Length + 1) }
            else { throw "工程越出仓库根：$norm（目标 $id）" }
            $key = $rel.ToLowerInvariant()
            if ($seen.ContainsKey($key)) { continue }
            $seen[$key] = $true
            $result.Add($rel)
        }
    }

    return $result.ToArray()
}

function Resolve-BuildScopePrerequisiteTargets {
    <#
    .SYNOPSIS
        前置目标闭包（声明驱动）—— 选中目标的「权威产物生产目标」必须先于消费方构建。

    .DESCRIPTION
        为什么需要：消费方对权威域是**二进制引用**（`<Reference HintPath>`），不是 ProjectReference
        ⇒ MSBuild 传递编译不会重建权威域，计划拓扑序也没有这条边。结果：权威域一旦陈旧，
        消费方工程内的 `RequireCsharpBakeFresh` 断言（BAKE001）先于重建触发，启动恒失败。

        数据与判据（全部结构事实，禁 mtime/叙述）：
          · 反向消费边 = BuildTargetMap.props 的 `Consumers`（闭包传递，支持前置自身的前置）；
          · 是否补入 = 该目标自述代是否陈旧（判据单源 = Share\Provenance\Provenance.psm1）；
            自述代未声明（ProvenanceSets.props 无同名 Scope）⇒ 无判据，不由本函数臆断（不补入）；
          · 顺序 = 构建图 `Order` 升序（前置在前），调用方禁再排序。

        -IncludeFresh：忽略新鲜度判定（供门禁正/负对照自证用）。

    .OUTPUTS
        string[] 目标 id（无前置 ⇒ 空数组；集合语义见 Write-Output -NoEnumerate）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string[]]$Ids,
        [string]$RepoRoot = '',
        [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
        [switch]$IncludeFresh
    )

    $root = if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
        ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))).TrimEnd('\')
    }
    else { ([IO.Path]::GetFullPath($RepoRoot)).TrimEnd('\') }
    $graph = Get-BuildScopeTargetGraph -RepoRoot $root

    $selected = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($id in @($Ids | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        if ($graph.Targets.Contains($id)) { [void]$selected.Add($id) }
    }
    if ($selected.Count -eq 0) { return @() }

    # 反向消费边闭包：候选前置本身也可能被其它前置消费（frame-csharp ← datacenter ← agent）。
    $candidates = [System.Collections.Generic.List[string]]::new()
    $changed = $true
    while ($changed) {
        $changed = $false
        foreach ($kv in @($graph.Targets.GetEnumerator())) {
            $id = [string]$kv.Key
            if ($selected.Contains($id)) { continue }
            $hit = $false
            foreach ($consumer in @($kv.Value.Consumers)) {
                if ($selected.Contains($consumer)) { $hit = $true; break }
            }
            if (-not $hit) { continue }
            $candidates.Add($id)
            [void]$selected.Add($id)
            $changed = $true
        }
    }
    if ($candidates.Count -eq 0) { return @() }

    # 新鲜度门控：只补「自述代陈旧」的前置；未声明自述代 ⇒ 不补（不得以猜测扩大构建面）。
    $declarations = Join-Path $root 'Projects\BuildFramework\Graph\props\ProvenanceSets.props'
    $provenanceModule = Join-Path $root 'Frame\PowerShellScript\Share\Provenance\Provenance.psm1'
    $declaredScopes = @{}
    if ((Test-Path -LiteralPath $declarations -PathType Leaf) -and (Test-Path -LiteralPath $provenanceModule -PathType Leaf)) {
        Import-Module $provenanceModule -Force -Global -DisableNameChecking
        foreach ($scope in @(Get-ProvenanceScopes -DeclarationsPath $declarations)) {
            $declaredScopes[[string]$scope.Scope] = $true
        }
    }

    $result = [System.Collections.Generic.List[string]]::new()
    foreach ($id in $candidates) {
        if (-not $declaredScopes.ContainsKey($id)) { continue }
        if (-not $IncludeFresh) {
            $row = Test-ProvenanceSourceToProduct -DeclarationsPath $declarations -RepoRoot $root -Configuration $Configuration -Scope $id
            if ([string]$row.State -eq 'Fresh') { continue }
        }
        $result.Add($id)
    }

    # 枚举发射（Native PowerShell 语义；调用方以 @() 归一），顺序 = Order 升序。
    return @($result | Sort-Object -Property @{ Expression = { [int]$graph.Targets[$_].Order } })
}

Export-ModuleMember -Function Resolve-BuildScopeProjects, Get-BuildScopeTargetGraph, Resolve-BuildScopePrerequisiteTargets
