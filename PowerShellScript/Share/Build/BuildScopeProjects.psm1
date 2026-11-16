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
            Id    = $id
            Path  = ([string]$node.Path) -replace '/', '\'
            Kind  = [string]$node.Kind
            Order = [int]$node.Order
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

Export-ModuleMember -Function Resolve-BuildScopeProjects, Get-BuildScopeTargetGraph
