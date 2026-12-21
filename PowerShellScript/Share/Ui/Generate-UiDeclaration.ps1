#requires -Version 7.0
<#
.SYNOPSIS
    UI 声明产物生成器（ui-declaration-v1 + ui-regions-v1 兼容视图）。

.DESCRIPTION
    唯一编译点 = Frame\Usharp\src\Usharp.Adapters.Declarations\DeclaredBundleBuilder（经 Usharp.Bundle 调用）；
    发射器 = Usharp.Emit.UsharpUiDeclarationEmitter（视图/loc = Record 记录，containers 派生）。
    声明面（构建期）：Config\ui\ui-view.ushar + Config\ui\ui-loc.ushar（专用闭包，不进主 bundle）。
    产物（入 git）：
      · declaration → Config\ui\ui-declaration.generated.json（唯一产物：views[] + regions[] + containers[] + locs[]；运行期 ViewCompiler 与全部门禁的读取面）
    fingerprint = 正文内容规范化 JSON 的 SHA256（覆盖容器/迁移/生命周期 ⇒ 改容器必变）。

.PARAMETER Check
    复算并与既有产物比对（结构化逐键比较；漂移 ⇒ 退出码 1）。不写盘。
.PARAMETER Apply
    写盘（唯一允许的写模式）。
.PARAMETER Target
    目标产物（all = declaration + regions + parts + texts；单产物配合 -OutFile 供漂移门复算）。
.PARAMETER OutFile
    产物路径（缺省 = 各目标规范位置；多目标时禁止指定）。
#>
[CmdletBinding(DefaultParameterSetName = 'Check')]
param(
    [Parameter(ParameterSetName = 'Check')][switch]$Check,
    [Parameter(ParameterSetName = 'Apply')][switch]$Apply,
    [ValidateSet('all', 'declaration', 'parts', 'texts', 'feature', 'axis', 'dataSurfaces')][string]$Target = 'all',
    [string]$OutFile = '',
    # 声明根（缺省 = Baselines\Ui\UiDeclarationRoots.psd1 的 Active 配置；不传即现行为）
    [string]$ConfigRoot = '',
    # 产物根（只改落盘位置，不改声明源；缺省 = 各产物规范位置）
    [string]$OutRoot = ''
)

$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
Import-Module (Join-Path $root 'Frame\PowerShellScript\Baselines\UiDeclarationRoots.psm1') -Force -DisableNameChecking
$uiRoots = Get-UiDeclarationRoots -RepoRoot $root
if ([string]::IsNullOrWhiteSpace($ConfigRoot)) { $ConfigRoot = $uiRoots.ConfigRoot }
$configRoot = $ConfigRoot
$uiDir = Join-Path $configRoot 'ui'
# ── 声明源布局适配（D-D 分区 ⇄ Usharp 平铺）──
# Usharp 的 ui emitter 只读 <root>\ui\*.ushar（平铺）；Card 侧声明按 D-D 分区
# （ui/{view,loc,theme,templates}）。分区布局时把声明暂存到临时根，语义编译仍是单点。
$emitConfigRoot = $configRoot
$stagingRoot = ''
if (-not (Test-Path -LiteralPath (Join-Path $uiDir 'ui-view.ushar'))) {
    $partitioned = @(Get-ChildItem -LiteralPath $uiDir -Directory -ErrorAction SilentlyContinue |
        ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Filter *.ushar -File -ErrorAction SilentlyContinue })
    if ($partitioned.Count -gt 0) {
        $stagingRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('ui-decl-stage-' + [Guid]::NewGuid().ToString('N'))
        $stagingUi = Join-Path $stagingRoot 'ui'
        New-Item -ItemType Directory -Path $stagingUi -Force | Out-Null
        foreach ($declFile in $partitioned) {
            Copy-Item -LiteralPath $declFile.FullName -Destination (Join-Path $stagingUi $declFile.Name) -Force
        }
        $emitConfigRoot = $stagingRoot
        $uiDir = $stagingUi
        Write-Host ("[STAGE] 分区声明暂存：{0} 个 → {1}" -f $partitioned.Count, $stagingUi) -ForegroundColor DarkGray
    }
}
$resolveOut = {
    param([string]$canonical, [string]$fileName)
    if ([string]::IsNullOrWhiteSpace($OutRoot)) { return $canonical }
    return (Join-Path $OutRoot $fileName)
}
$productPath = & $resolveOut $uiRoots.GeneratedJsonPath 'ui-declaration.generated.json'
$partsPath = & $resolveOut $uiRoots.Products['parts'] 'workspace-parts.generated.json'
$textsPath = & $resolveOut $uiRoots.Products['texts'] 'workspace-texts.generated.json'
$featurePath = & $resolveOut $uiRoots.Products['feature'] 'feature.generated.json'
$axisPath = & $resolveOut $uiRoots.Products['axis'] 'ui-axis.generated.json'
$dataSurfacesPath = & $resolveOut $uiRoots.Products['dataSurfaces'] 'data-surfaces.generated.json'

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

# 声明存在性：只有 ui 声明目标需要 ui-view / ui-loc；parts 目标只要求 workspace-parts.ushar。
$needUiDeclarations = $Target -in @('all', 'declaration')
if ($needUiDeclarations) {
    foreach ($declaration in @('ui-view.ushar', 'ui-loc.ushar')) {
        $path = Join-Path $uiDir $declaration
        if (-not (Test-Path -LiteralPath $path)) { Write-Error "声明缺失：$path"; exit 2 }
    }
}
if ($Target -in @('all', 'parts')) {
    $partsDecl = Join-Path $uiDir 'workspace-parts.ushar'
    if (-not (Test-Path -LiteralPath $partsDecl)) { Write-Error "声明缺失：$partsDecl"; exit 2 }
}
if ($Target -in @('all', 'texts')) {
    $textsDecl = Join-Path $uiDir 'workspace-texts.ushar'
    if (-not (Test-Path -LiteralPath $textsDecl)) { Write-Error "声明缺失：$textsDecl"; exit 2 }
}
if ($Target -eq 'feature') {
    $featureDecl = Join-Path $uiDir 'feature.ushar'
    if (-not (Test-Path -LiteralPath $featureDecl)) { Write-Error "声明缺失：$featureDecl"; exit 2 }
}
if ($Target -in @('all', 'axis')) {
    $axisDecl = Join-Path $uiDir 'ui-axis.ushar'
    if (-not (Test-Path -LiteralPath $axisDecl)) { Write-Error "声明缺失：$axisDecl"; exit 2 }
}
if ($Target -in @('all', 'dataSurfaces')) {
    $dataSurfacesDecl = Join-Path $uiDir 'data-surfaces.ushar'
    if (-not (Test-Path -LiteralPath $dataSurfacesDecl)) { Write-Error "声明缺失：$dataSurfacesDecl"; exit 2 }
}

$effectiveTarget = $Target
# 兼容既有漂移门（仅传 -OutFile）：缺省视为 declaration（单产物复算）。
if ($OutFile -and -not $PSBoundParameters.ContainsKey('Target')) { $effectiveTarget = 'declaration' }

$targets = @()
if ($effectiveTarget -in @('all', 'declaration')) { $targets += 'declaration' }
if ($effectiveTarget -in @('all', 'parts')) { $targets += 'parts' }
if ($effectiveTarget -in @('all', 'texts')) { $targets += 'texts' }
if ($effectiveTarget -in @('all', 'axis')) { $targets += 'axis' }
if ($effectiveTarget -in @('all', 'dataSurfaces')) { $targets += 'dataSurfaces' }
# feature 只在显式指定时产出（避免 Frame 自查依赖产品声明存在；决策 D5）。
if ($effectiveTarget -eq 'feature') { $targets += 'feature' }
if ($OutFile -and $targets.Count -gt 1) {
    Write-Error '指定 -OutFile 时须同时指定 -Target declaration（单产物复算口径）'
    exit 2
}

function ConvertTo-NormalizedJson([string]$text) {
    return (($text | ConvertFrom-Json) | ConvertTo-Json -Depth 100 -Compress)
}

$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$results = @()
foreach ($target in $targets) {
    $emitKind = if ($target -eq 'declaration') { 'ui' } elseif ($target -eq 'parts') { 'uiparts' } elseif ($target -eq 'texts') { 'uitexts' } elseif ($target -eq 'feature') { 'editsurface' } elseif ($target -eq 'dataSurfaces') { 'uidatasurfaces' } else { 'uiaxis' }
    $destination = if ($OutFile) { $OutFile } elseif ($target -eq 'declaration') { $productPath } elseif ($target -eq 'parts') { $partsPath } elseif ($target -eq 'texts') { $textsPath } elseif ($target -eq 'feature') { $featurePath } elseif ($target -eq 'dataSurfaces') { $dataSurfacesPath } else { $axisPath }

    $tempFile = Join-Path ([System.IO.Path]::GetTempPath()) ('ui-decl-' + [Guid]::NewGuid().ToString('N') + '.json')
    try {
        & dotnet $toolDll $emitKind $emitConfigRoot $tempFile
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $tempFile)) {
            Write-Error "ui 声明编译失败（$target）：声明缺项/引用未声明区域（明细见上）"
            exit 1
        }

        $results += [pscustomobject]@{ Target = $target; Path = $destination; Text = [System.IO.File]::ReadAllText($tempFile) }
    } finally {
        Remove-Item -LiteralPath $tempFile -Force -ErrorAction SilentlyContinue
    }
}

if ($stagingRoot -and (Test-Path -LiteralPath $stagingRoot)) {
    Remove-Item -LiteralPath $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($Apply -or $OutFile) {
    foreach ($result in $results) {
        $dir = Split-Path $result.Path -Parent
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        [System.IO.File]::WriteAllText($result.Path, $result.Text, $utf8NoBom)
        Write-Host ("[OK] 已生成 {0}：{1}" -f $result.Target, $result.Path) -ForegroundColor Green

        # parts/texts 产物额外写 gzip 嵌入副本（资源按魔数解压，与原文件等价）；漂移复算（-OutFile）不写。
        if ($result.Target -in @('parts', 'texts', 'dataSurfaces') -and -not $OutFile) {
            $gzPath = $result.Path + '.gz'
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($result.Text)
            $fs = [System.IO.File]::Create($gzPath)
            try {
                $gz = New-Object System.IO.Compression.GZipStream($fs, [System.IO.Compression.CompressionLevel]::Optimal)
                try { $gz.Write($bytes, 0, $bytes.Length) } finally { $gz.Dispose() }
            } finally { $fs.Dispose() }
            Write-Host ("[OK] 已生成 gzip 副本：{0}" -f $gzPath) -ForegroundColor Green
        }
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
$summary = $results | ForEach-Object { $_.Target }
Write-Host ("[OK] UI 声明无漂移：{0}" -f ($summary -join ' + ')) -ForegroundColor Green
exit 0
