#requires -Version 7.0
<#
.SYNOPSIS
    渲染声明生成器（聚拢视图 / 字段词表 / 载体映射）——唯一编译点 = Usharp.Bundle。
.DESCRIPTION
    真源（构建期，唯一手写面）：
      Config\gather\gather-views.ushar   → Config\gather\gather-views.generated.json
      Config\nodes\gather\fields.ushar          → Config\nodes\fields.generated.json
      Config\ui\ui.ushar                 → Config\ui\ui.generated.json（token/slot/skin/part/carrier）
      Config\ui\surface.ushar            → Config\ui\surface.generated.json（容器/映射/视图）
    派生投影（无独立手写真源）：
      ui_part_*                          → Config\ui\surface-map.generated.json
    产物入 git；漂移门 = Check-GeneratedArtifactsDrift（哨兵 + 复算逐字比对）。
    -Check 只读复算；-Apply 写盘（唯一允许的写模式）；-OutFile 供漂移门复算。
#>
[CmdletBinding(DefaultParameterSetName = 'Check')]
param(
    [Parameter(ParameterSetName = 'Check')][switch]$Check,
    [Parameter(ParameterSetName = 'Apply')][switch]$Apply,
    [ValidateSet('gatherviews', 'fields', 'surfacemap', 'uiprogram', 'surface', 'types', 'all')][string]$Target = 'all',
    [string]$OutFile = '',
    # 声明根（缺省 = Agent Config；Card 侧传 Projects\Card\config）
    [string]$ConfigRoot = '',
    # 产物根（只改落盘位置，不改声明源；缺省 = 各产物规范位置）
    [string]$OutRoot = '',
    # 工具诊断出口（机读 JSON；调用方据此判定 errors>0，缺省不写）
    [string]$DiagFile = ''
)

$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
Import-Module (Join-Path $root 'Frame\PowerShellScript\Baselines\UiDeclarationRoots.psm1') -Force -DisableNameChecking
$uiRoots = Get-UiDeclarationRoots -RepoRoot $root
$sourceConfigRoot = if ([string]::IsNullOrWhiteSpace($ConfigRoot)) { Join-Path $root 'Projects\Plug\Agent\Config' } else { $ConfigRoot }
# UI 声明根/产物根：缺省跟随 UiDeclarationRoots（切根只改 Active 一行）。
$uiConfigRoot = if ([string]::IsNullOrWhiteSpace($ConfigRoot)) { $uiRoots.ConfigRoot } else { $ConfigRoot }
$uiOutRoot = if ([string]::IsNullOrWhiteSpace($OutRoot)) { $uiRoots.ArtifactRoot } else { $OutRoot }
# 共享外观声明根（仓库根 Config\ui）：surface.ushar / appearance.ushar 为跨产品真源，产物同落此处。
$sharedConfigRoot = Join-Path $root 'Config'

# ── 声明源布局适配（D-D 分区 ⇄ Usharp 平铺）──
# Usharp 只读 <root>\ui\ui.ushar（平铺）；Card 侧声明按 ui/{view,loc,theme,templates,surface} 分区，
# 分区布局时把 .ushar 暂存到临时根，语义编译仍是单点（与 Generate-UiDeclaration 同口径）。
$stagingRoots = [System.Collections.Generic.List[string]]::new()
function New-DeclarationStagingRoot([string]$configRoot) {
    if (Test-Path -LiteralPath (Join-Path $configRoot 'ui\ui.ushar')) { return $configRoot }
    $partitioned = @(Get-ChildItem -LiteralPath (Join-Path $configRoot 'ui') -Directory -ErrorAction SilentlyContinue |
        ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Filter *.ushar -File -ErrorAction SilentlyContinue })
    if ($partitioned.Count -eq 0) { return $configRoot }
    $stagingRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('render-decl-stage-' + [Guid]::NewGuid().ToString('N'))
    $stagingUi = Join-Path $stagingRoot 'ui'
    New-Item -ItemType Directory -Path $stagingUi -Force | Out-Null
    foreach ($declFile in $partitioned) {
        Copy-Item -LiteralPath $declFile.FullName -Destination (Join-Path $stagingUi $declFile.Name) -Force
    }
    $script:stagingRoots.Add($stagingRoot)
    Write-Host ("[STAGE] 分区声明暂存：{0} 个 → {1}" -f $partitioned.Count, $stagingUi) -ForegroundColor DarkGray
    return $stagingRoot
}

$emitConfigRoot = New-DeclarationStagingRoot $sourceConfigRoot
$uiEmitConfigRoot = if ($uiConfigRoot -eq $sourceConfigRoot) { $emitConfigRoot } else { New-DeclarationStagingRoot $uiConfigRoot }

$resolveOut = {
    param([string]$canonical, [string]$fileName)
    if ([string]::IsNullOrWhiteSpace($OutRoot)) { return $canonical }
    return (Join-Path $OutRoot $fileName)
}

$definitions = @(
    @{ Target = 'gatherviews'; Kind = 'gatherviews'; Root = $emitConfigRoot; Out = (& $resolveOut (Join-Path $sourceConfigRoot 'gather\gather-views.generated.json') 'gather-views.generated.json') }
    @{ Target = 'fields';      Kind = 'fields';      Root = $emitConfigRoot; Out = (& $resolveOut (Join-Path $sourceConfigRoot 'nodes\fields.generated.json') 'fields.generated.json') }
    @{ Target = 'surfacemap';  Kind = 'surfacemap';  Root = $uiEmitConfigRoot; Out = (& $resolveOut (Join-Path $uiOutRoot 'surface-map.generated.json') 'surface-map.generated.json') }
    @{ Target = 'uiprogram';   Kind = 'uiprogram';   Root = $uiEmitConfigRoot; Out = (& $resolveOut (Join-Path $uiOutRoot 'ui.generated.json') 'ui.generated.json') }
    @{ Target = 'surface';     Kind = 'surface';     Root = $sharedConfigRoot; Out = (Join-Path $sharedConfigRoot 'ui\surface.generated.json'); Tokens = (Join-Path $uiOutRoot 'ui.generated.json') }
    @{ Target = 'types';       Kind = 'types';       Root = $emitConfigRoot; Out = (& $resolveOut (Join-Path $sourceConfigRoot 'generated\agent-types.generated.json') 'agent-types.generated.json') }
)

if ($OutFile -and $Target -eq 'all') {
    Write-Error '指定 -OutFile 时须同时指定 -Target gatherviews|fields|surfacemap|uiprogram|surface（单产物复算口径）'
    exit 2
}

$selected = @($definitions | Where-Object { $Target -eq 'all' -or $_.Target -eq $Target })
# 工具定位单源 = Baselines\Ui\GeneratorFace.psd1（禁在本脚本手写 Bundle 路径）。
Import-Module (Join-Path $root 'Frame\PowerShellScript\Baselines\Ui\GeneratorFace.psm1') -Force -DisableNameChecking
$faceEntry = @(Get-GeneratorFace -RepoRoot $root) | Where-Object { [string]$_.Id -eq 'usharp-bundle' } | Select-Object -First 1
if ($null -eq $faceEntry) {
    Write-Error 'GeneratorFace 未声明 usharp-bundle（生成器面声明缺失，判据不可判）'
    exit 2
}
$toolDll = Join-Path $root ([string]$faceEntry.Binary)
if (-not (Test-Path -LiteralPath $toolDll)) {
    Write-Error "Usharp.Bundle 未构建：$toolDll（先构建 Frame\Usharp\src\Usharp.Bundle\Usharp.Bundle.csproj）"
    exit 2
}

function ConvertTo-NormalizedJson([string]$text) {
    return (($text | ConvertFrom-Json) | ConvertTo-Json -Depth 100 -Compress)
}

$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$results = @()
$toolDiagnostics = [System.Collections.Generic.List[object]]::new()
foreach ($definition in $selected) {
    $destination = if ($OutFile) { $OutFile } else { $definition.Out }
    $tempFile = Join-Path ([System.IO.Path]::GetTempPath()) ($definition.Target + '-' + [Guid]::NewGuid().ToString('N') + '.json')
    try {
        # token/皮肤来源（ui.generated.json）作可选第 3 参：存在才传，缺失保持旧行为（不做值替换）。
        # StrictMode 下未声明键的点访问会抛错，故按 ContainsKey 取（多数定义无 Tokens）。
        $tokensSpec = if ($definition.ContainsKey('Tokens')) { $definition['Tokens'] } else { $null }
        $toolArgs = @($definition.Kind, $definition.Root, $tempFile)
        if ($definition.Kind -eq 'surface') {
            # 第 3 参 = token 来源（缺失用空串占位），第 4 参 = provenance 基准（仓库根）。
            $tokensArg = if ($tokensSpec -and (Test-Path -LiteralPath $tokensSpec)) { $tokensSpec } else { '' }
            $toolArgs += $tokensArg
            $toolArgs += $root
        }
        elseif ($tokensSpec -and (Test-Path -LiteralPath $tokensSpec)) { $toolArgs += $tokensSpec }
        # 捕获输出：既转发给人读，也解析 `<kind>: errors=N`（R2：计数不得被包装器丢弃）。
        $toolOutput = @(& dotnet $toolDll @toolArgs 2>&1)
        foreach ($line in $toolOutput) { Write-Host ([string]$line) }
        foreach ($line in $toolOutput) {
            $m = [regex]::Match(([string]$line), '^(?<kind>[A-Za-z][A-Za-z0-9-]*):\s*errors=(?<n>\d+)')
            if ($m.Success) {
                $toolDiagnostics.Add([pscustomobject]@{
                        target = [string]$definition.Target
                        kind   = [string]$m.Groups['kind'].Value
                        errors = [int]$m.Groups['n'].Value
                    })
            }
        }
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $tempFile)) {
            Write-Error "$($definition.Target) 声明编译失败（声明缺项/形态非法，明细见上）"
            exit 1
        }

        $results += [pscustomobject]@{ Target = $definition.Target; Path = $destination; Text = [System.IO.File]::ReadAllText($tempFile) }
    } finally {
        Remove-Item -LiteralPath $tempFile -Force -ErrorAction SilentlyContinue
    }
}

# 工具诊断落盘（机读；调用方据此判 errors>0）——同文件多次调用按 target|kind|errors 去重。
if (-not [string]::IsNullOrWhiteSpace($DiagFile)) {
    $existing = @()
    if (Test-Path -LiteralPath $DiagFile -PathType Leaf) {
        try { $existing = @((Get-Content -LiteralPath $DiagFile -Raw -Encoding UTF8 | ConvertFrom-Json).entries) }
        catch { $existing = @() }
    }
    $seenDiag = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $distinct = [System.Collections.Generic.List[object]]::new()
    foreach ($entry in @(@($existing) + @($toolDiagnostics))) {
        if ($null -eq $entry) { continue }
        $key = ('{0}|{1}|{2}' -f [string]$entry.target, [string]$entry.kind, [int]$entry.errors)
        if ($seenDiag.Add($key)) { $distinct.Add($entry) }
    }
    $diagDoc = [ordered]@{
        schema       = 'ui-tool-diagnostics-v1'
        generatedUtc = [DateTime]::UtcNow.ToString('o')
        entries      = @($distinct)
    }
    [System.IO.File]::WriteAllText($DiagFile, (($diagDoc | ConvertTo-Json -Depth 6) + "`n"), $utf8NoBom)
}

foreach ($stagingRoot in $stagingRoots) {
    if ($stagingRoot -and (Test-Path -LiteralPath $stagingRoot)) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($Apply -or $OutFile) {
    foreach ($result in $results) {
        $dir = Split-Path $result.Path -Parent
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        [System.IO.File]::WriteAllText($result.Path, $result.Text, $utf8NoBom)
        Write-Host ("[OK] 已生成 {0}：{1}" -f $result.Target, $result.Path) -ForegroundColor Green
    }
    exit 0
}

$drift = 0
foreach ($result in $results) {
    if (-not (Test-Path -LiteralPath $result.Path)) {
        Write-Host ("[MISS] {0} 产物缺失：{1}（先 -Apply）" -f $result.Target, $result.Path) -ForegroundColor Red
        $drift++
        continue
    }

    $existing = [System.IO.File]::ReadAllText($result.Path)
    if ((ConvertTo-NormalizedJson $existing) -ne (ConvertTo-NormalizedJson $result.Text)) {
        Write-Host ("[DRIFT] {0} 漂移：既有产物 ≠ 声明复算（跑 -Apply 重生成）" -f $result.Target) -ForegroundColor Red
        $drift++
    }
}

if ($drift -gt 0) { exit 1 }
Write-Host ("[OK] 渲染声明无漂移：{0}" -f (($results | ForEach-Object { $_.Target }) -join ' + ')) -ForegroundColor Green
exit 0
