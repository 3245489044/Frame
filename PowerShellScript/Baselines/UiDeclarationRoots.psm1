#requires -Version 5.1
<#
.SYNOPSIS
    UI 声明根单源读取实现（UiDeclarationRoots.psd1 的唯一解析点）。

.DESCRIPTION
    所有「UI 声明源目录 / 产物目录 / C# 生成物目录 / 单产物路径」都从这里取；
    门禁与生成器禁止再手写 Projects\Plug\Agent\Config\ui 或 ...\src\Agent.Ui。
    切根（P3-4d）= 改 psd1 的 Active 一行，本模块与消费方逻辑零改动。
#>

function Get-UiDeclarationRootsTablePath {
    param([Parameter(Mandatory = $true)][string]$RepoRoot)
    return (Join-Path $RepoRoot 'Frame\PowerShellScript\Baselines\Ui\UiDeclarationRoots.psd1')
}

function Get-UiDeclarationRepoRoot {
    param([string]$StartDir = '')
    $dir = if ([string]::IsNullOrWhiteSpace($StartDir)) { $PSScriptRoot } else { $StartDir }
    while ($dir -and -not ((Test-Path -LiteralPath (Join-Path $dir 'Frame')) -and (Test-Path -LiteralPath (Join-Path $dir 'Projects')))) {
        $parent = Split-Path -Parent $dir
        if ($parent -eq $dir) { break }
        $dir = $parent
    }
    if (-not $dir) { throw 'UI 声明根：仓库定位失败（未命中同时含 Frame\ 与 Projects\ 的目录）' }
    return $dir
}

<#
.SYNOPSIS
    读取 UI 声明根（Profile 缺省取 psd1 的 Active）。
.OUTPUTS
    PSCustomObject：Profile / ConfigRoot / SourceRoot / ArtifactRoot / CsRoot /
    GeneratedJsonPath / GeneratedCsPath / Products（有序字典）。
#>
function Get-UiDeclarationRoots {
    param(
        [string]$RepoRoot = '',
        [string]$Profile = ''
    )

    if ([string]::IsNullOrWhiteSpace($RepoRoot)) { $RepoRoot = Get-UiDeclarationRepoRoot }

    $path = Get-UiDeclarationRootsTablePath -RepoRoot $RepoRoot
    if (-not (Test-Path -LiteralPath $path)) { throw "UI 声明根：声明表缺失 $path" }

    $table = Import-PowerShellDataFile -Path $path
    $name = if ($Profile) { $Profile } elseif ($table.ContainsKey('Active')) { [string]$table.Active } else { 'agent' }
    $profiles = $table.Profiles
    if (-not $profiles.ContainsKey($name)) {
        throw ("UI 声明根：未登记配置 '{0}'（可用：{1}）" -f $name, (($profiles.Keys | Sort-Object) -join '/'))
    }

    $profileTable = $profiles[$name]
    $resolve = { param([string]$relative) Join-Path $RepoRoot ($relative -replace '/', '\') }

    $configRoot = & $resolve ([string]$profileTable.ConfigRoot)
    $sourceRoot = & $resolve ([string]$profileTable.SourceRoot)
    $artifactRoot = & $resolve ([string]$profileTable.ArtifactRoot)
    $csRoot = & $resolve ([string]$profileTable.CsRoot)

    $products = [ordered]@{}
    if ($table.ContainsKey('Products')) {
        foreach ($key in @($table.Products.Keys | Sort-Object)) {
            $products[$key] = & $resolve ([string]$table.Products[$key])
        }
    }

    return [pscustomobject]@{
        Profile           = $name
        ConfigRoot        = $configRoot
        SourceRoot        = $sourceRoot
        ArtifactRoot      = $artifactRoot
        CsRoot            = $csRoot
        GeneratedJsonPath = (Join-Path $artifactRoot ([string]$profileTable.GeneratedJson))
        GeneratedCsPath   = (Join-Path $csRoot ([string]$profileTable.GeneratedCs))
        Products          = $products
    }
}

<#
.SYNOPSIS
    在 UI 声明根内解析单个文件（声明源 / 生成物 / C# 生成物），供门禁把硬编码路径收敛到单点。

.DESCRIPTION
    候选顺序：<根>/<Name> → <根>/{view,loc,theme,templates,surface}/<Name>（分区与平铺都命中）。
    未命中返回空串（调用方按「缺件」显式处理）；-Strict 时抛错。禁门禁内再手写根路径。
#>
function Get-UiDeclarationPath {
    param(
        [Parameter(Mandatory = $true)][ValidateSet('Source', 'Artifact', 'Cs')][string]$Kind,
        [Parameter(Mandatory = $true)][string]$Name,
        [string]$RepoRoot = '',
        [switch]$Strict,
        # 未命中时返回「规范位置」而非空串：供门禁保留「路径非空 + Test-Path 判缺件」的原行为。
        [switch]$AllowMissing
    )

    $roots = Get-UiDeclarationRoots -RepoRoot $RepoRoot
    $base = switch ($Kind) { 'Source' { $roots.SourceRoot } 'Artifact' { $roots.ArtifactRoot } default { $roots.CsRoot } }

    $candidates = New-Object System.Collections.Generic.List[string]
    [void]$candidates.Add((Join-Path $base $Name))
    if ($Kind -ne 'Cs') {
        foreach ($sub in @('view', 'loc', 'theme', 'templates', 'surface')) {
            [void]$candidates.Add((Join-Path (Join-Path $base $sub) $Name))
        }
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }

    if ($Strict) {
        throw ("UI 声明件缺失：{0}（Kind={1}；已试 {2} 个候选，根={3}）" -f $Name, $Kind, $candidates.Count, $base)
    }
    if ($AllowMissing) { return (Join-Path $base $Name) }
    return ''
}

Export-ModuleMember -Function Get-UiDeclarationRoots, Get-UiDeclarationRootsTablePath, Get-UiDeclarationRepoRoot, Get-UiDeclarationPath
