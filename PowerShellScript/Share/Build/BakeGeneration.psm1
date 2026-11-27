#requires -Version 5.1
<#
.SYNOPSIS
    烘焙引用清单解析（唯一实现）—— 只回答「具名烘焙清单里有哪些程序集 / 哪些仓是消费方」。

.DESCRIPTION
    2026-11-16 通用框架化收口：本模块**不再承载任何代际/新鲜度判定**
    （旧 `Get-BakeGenerationDigest` / `Test-BakeConsumerFreshness` / `Get-ContractDrift` /
      `Get-BakeGenerationReceipt` / `Get-BakeManifestInfo` 已删除）。
    同源判定唯一实现 = Frame\PowerShellScript\Share\Provenance\Provenance.psm1。

    本文件仅保留两个「结构事实解析」函数（供门禁与校验器共用，禁各自刮 props/csproj）：
      Get-BakedAssemblyNames  具名清单（CsharpBakeRefs.props）
      Get-BakeConsumerSpecs   消费方域（声明面 = Graph\props\ProvenanceSets.props）

    权威：«axioms:Strategy.SingleImplementation»
#>

$ErrorActionPreference = 'Stop'

function Get-BakedAssemblyNames {
    <#
    .SYNOPSIS
        读取烘焙轨具名程序集清单（单一真源 = CsharpBakeRefs.props 的 ① 段）。
    .DESCRIPTION
        兼容两种形态：`<CsharpBakedAssembly Include="A;B" />`（清单形态，现行）
        与 `<Reference Include="A" />`（历史形态）。解析不到 ⇒ 返回空集（调用方自行判 ⊥）。
    #>
    param([Parameter(Mandatory = $true)][string]$PropsPath)

    if (-not (Test-Path -LiteralPath $PropsPath)) { return @() }

    $names = [System.Collections.Generic.List[string]]::new()
    foreach ($m in @(Select-String -LiteralPath $PropsPath -Pattern '<CsharpBakedAssembly\s+Include="([^"]+)"')) {
        foreach ($n in ($m.Matches[0].Groups[1].Value -split ';')) {
            $t = $n.Trim()
            if ($t) { $names.Add($t) }
        }
    }
    if ($names.Count -eq 0) {
        foreach ($m in @(Select-String -LiteralPath $PropsPath -Pattern '<Reference\s+Include="([A-Za-z0-9_.]+)"')) {
            $names.Add($m.Matches[0].Groups[1].Value)
        }
    }
    return @($names | Select-Object -Unique)
}

function Get-BakeConsumerSpecs {
    <#
    .SYNOPSIS
        消费方域清单（声明驱动；禁硬编码仓库名）。
    .DESCRIPTION
        源 = `Projects\BuildFramework\Graph\props\ProvenanceSets.props` 的 Consumer 域：
        `ProductRoot`（如 `Projects\Plug\Agent\BuildOutput\$(Configuration)`）反推 `Root`（仓库相对）。
        返回 @{ Name; Root }，供「消费方输出内程序集 ⊆ 具名清单」类判据扫描。
    #>
    param(
        [string]$Configuration = 'Debug',
        [string]$RepoRoot = ''
    )

    if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
        $dir = $PSScriptRoot
        while ($dir) {
            if ((Test-Path -LiteralPath (Join-Path $dir 'Frame')) -and (Test-Path -LiteralPath (Join-Path $dir 'Projects'))) { $RepoRoot = $dir; break }
            $parent = Split-Path -Parent $dir
            if ([string]::IsNullOrWhiteSpace($parent) -or $parent -eq $dir) { break }
            $dir = $parent
        }
    }

    $decl = Join-Path $RepoRoot 'Projects\BuildFramework\Graph\props\ProvenanceSets.props'
    if (-not (Test-Path -LiteralPath $decl)) { return @() }
    try { $doc = [xml](Get-Content -LiteralPath $decl -Raw) } catch { return @() }

    $specs = [System.Collections.Generic.List[object]]::new()
    foreach ($node in @($doc.Project.ItemGroup.ProvenanceScope)) {
        if ($null -eq $node) { continue }
        if ([string]::IsNullOrWhiteSpace([string]$node.Upstream)) { continue }
        $productRoot = ([string]$node.ProductRoot).Replace('$(Configuration)', $Configuration).Replace('/', '\')
        $suffix = '\BuildOutput\' + $Configuration
        $root = $productRoot
        if ($productRoot.EndsWith($suffix, [System.StringComparison]::OrdinalIgnoreCase)) {
            $root = $productRoot.Substring(0, $productRoot.Length - $suffix.Length)
        }
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        # 只判「已登记消费记录」的域：记录 = 该域已启用来历判定（结构事实）；未启用域不在此判据面。
        $absProduct = if ([IO.Path]::IsPathRooted($productRoot)) { $productRoot } else { Join-Path $RepoRoot $productRoot }
        $enrolled = $false
        if (Test-Path -LiteralPath $absProduct -PathType Container) {
            $enrolled = $null -ne (Get-ChildItem -LiteralPath $absProduct -Filter '*.consumed.json' -File -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1)
        }
        if (-not $enrolled) { continue }
        $specs.Add([pscustomobject]@{ Name = [string]$node.Include; Root = $root })
    }
    return @($specs)
}

Export-ModuleMember -Function Get-BakedAssemblyNames, Get-BakeConsumerSpecs
