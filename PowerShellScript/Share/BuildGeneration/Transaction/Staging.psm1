#requires -Version 5.1
<#
.SYNOPSIS
    构建事务（Transaction）—— 暂存代目录与 current 指针的原子切换。

.DESCRIPTION
    B6：构建先落 <StagingRoot>\gen-<n>，判据绿后原子提交（改 current 指针）；失败即丢弃暂存代。
    不变量：
      · 禁写 live 面（构建期 live 面的指纹集不因构建失败而改变 ⇒ A8 非干涉）；
      · 提交 = 单点原子替换（临时文件 + Move），不产生「两代并存」；
      · 中断后 self-heal：current 指针未改 ⇒ 下次判 build-interrupted 并重建；
      · 本件零领域词（守卫 Check-FrameDomainLeak）。
#>

function Get-BuildGenerationRoot {
    <#
    .SYNOPSIS
        代根（&lt;StagingRoot&gt;）；未指定 ⇒ &lt;RepoRoot&gt;\BuildOutput\generations。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$StagingRoot = ''
    )

    $root = if (-not [string]::IsNullOrWhiteSpace($StagingRoot)) { $StagingRoot } else { Join-Path $RepoRoot 'BuildOutput\generations' }
    return ([IO.Path]::GetFullPath($root))
}

function New-BuildStagingGeneration {
    <#
    .SYNOPSIS
        开一代暂存目录：gen-&lt;n&gt;（n = 现有最大代 + 1）。返回 { Id; Path }。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$GenerationRoot
    )

    if (-not (Test-Path -LiteralPath $GenerationRoot)) { New-Item -ItemType Directory -Path $GenerationRoot -Force | Out-Null }
    $max = 0
    foreach ($dir in @(Get-ChildItem -LiteralPath $GenerationRoot -Directory -Filter 'gen-*' -ErrorAction SilentlyContinue)) {
        $parsed = 0
        if ([int]::TryParse(($dir.Name -replace '^gen-', ''), [ref]$parsed) -and $parsed -gt $max) { $max = $parsed }
    }
    $id = 'gen-' + ($max + 1)
    $path = Join-Path $GenerationRoot $id
    New-Item -ItemType Directory -Path $path -Force | Out-Null
    return [pscustomobject]@{ Id = $id; Path = ([IO.Path]::GetFullPath($path)) }
}

function Get-BuildCurrentGeneration {
    <#
    .SYNOPSIS
        读 current 指针（无指针 ⇒ $null，调用方按「未提交」处理，禁猜）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$GenerationRoot
    )

    $pointer = Join-Path $GenerationRoot 'current.json'
    if (-not (Test-Path -LiteralPath $pointer -PathType Leaf)) { return $null }
    try {
        $doc = Get-Content -LiteralPath $pointer -Raw -Encoding UTF8 | ConvertFrom-Json
        if ([string]::IsNullOrWhiteSpace([string]$doc.generation)) { return $null }
        return [string]$doc.generation
    }
    catch { return $null }
}

function Set-BuildCurrentGeneration {
    <#
    .SYNOPSIS
        原子提交：写 current.json.tmp → Move 覆盖。返回 $true = 已切换。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$GenerationRoot,
        [Parameter(Mandatory = $true)][string]$Generation,
        [string]$BuildId = ''
    )

    $target = Join-Path $GenerationRoot 'current.json'
    $temporary = $target + '.tmp'
    $doc = [ordered]@{
        schema     = 'build-current-v1'
        generation = $Generation
        buildId    = $BuildId
        at         = (Get-Date).ToString('o')
    }
    $doc | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $temporary -Encoding UTF8
    Move-Item -LiteralPath $temporary -Destination $target -Force
    return (Test-Path -LiteralPath $target -PathType Leaf)
}

function Remove-BuildStagingGeneration {
    <#
    .SYNOPSIS
        丢弃暂存代（失败/中断）；已提交代不在删除面内（current 指向者受保护）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$GenerationRoot,
        [Parameter(Mandatory = $true)][string]$Generation
    )

    $current = Get-BuildCurrentGeneration -GenerationRoot $GenerationRoot
    if ([string]::Equals($current, $Generation, [StringComparison]::OrdinalIgnoreCase)) { return $false }
    $path = Join-Path $GenerationRoot $Generation
    if (-not (Test-Path -LiteralPath $path)) { return $false }
    Remove-Item -LiteralPath $path -Recurse -Force
    return $true
}

function Copy-BuildGenerationTree {
    <#
    .SYNOPSIS
        提升暂存代 → live 面（逐文件覆盖；调用方保证 live 面当前无进程占用）。返回复制的文件数。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [Parameter(Mandatory = $true)][string]$Target
    )

    if (-not (Test-Path -LiteralPath $Source -PathType Container)) { return 0 }
    if (-not (Test-Path -LiteralPath $Target)) { New-Item -ItemType Directory -Path $Target -Force | Out-Null }
    $copied = 0
    foreach ($file in @(Get-ChildItem -LiteralPath $Source -File -ErrorAction SilentlyContinue)) {
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $Target $file.Name) -Force
        $copied++
    }
    return $copied
}

Export-ModuleMember -Function Get-BuildGenerationRoot, New-BuildStagingGeneration,
    Get-BuildCurrentGeneration, Set-BuildCurrentGeneration, Remove-BuildStagingGeneration,
    Copy-BuildGenerationTree
