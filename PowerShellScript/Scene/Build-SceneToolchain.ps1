#requires -Version 7.0
<#
.SYNOPSIS
    场景素材工具链装配（Build-SceneToolchain）—— 让 SceneBake 可编译、可执行。

.DESCRIPTION
    治「工具链靠人手工搭」：本脚本是 SceneBake 的**唯一装配入口**，做三件事：

      ① 依赖接线：SceneBake\node_modules 以 Junction 复用到
         Scene\SceneFrameworkThree\node_modules（three / @types / typescript / vitest），
         以及两个同仓包 scene-framework / scene-framework-three。
         —— 仓库根没有 pnpm-workspace.yaml、而各包 package.json 用 workspace:/catalog:，
            根 npm install 必失败（EUNSUPPORTEDPROTOCOL）；因此**不在根安装**，
            改用 Junction 复用既有 node_modules（与 SceneFrameworkThree 的既有先例一致）。
         —— 顺带自愈：donor 侧 three/typescript/vitest/scene-framework 是 Junction，
            包目录一旦被移动，链接就指向不存在的路径（每次构建都断）。
            因此本脚本先校验并重建这些链接，而不是假设它们一直在。
      ② 增量构建：tsc -b（不是单包 tsc -p）—— SceneBake 以 project reference 依赖两包，
         必须先建 scene-framework、再建 scene-framework-three，最后才建 SceneBake。
      ③ 产物校验：逐个确认 build 产物存在，缺一即失败（禁静默产出半套工具链）。

    纪律：本脚本只做装配，不跑业务（不生成模型）；失败一律非零退出并打印原因。

.PARAMETER Force
    即使产物已存在也重新构建（改动 TS 源码后由 -Rebuild 动作自动带上）。
.PARAMETER Clean
    先删除 SceneBake\build 再构建（用于排除增量构建的陈旧产物）。
.PARAMETER Quiet
    只输出最终一行结论。
.EXAMPLE
    .\Build-SceneToolchain.ps1
.EXAMPLE
    .\Invoke-Frame.ps1 -Action scene-build -Force
#>
[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$Clean,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'

function Write-Step([string]$message) {
    if (-not $Quiet) { Write-Host "[scene-toolchain] $message" -ForegroundColor DarkGray }
}

function Find-RepoRoot {
    $dir = $PSScriptRoot
    while ($dir -and $dir -ne (Split-Path $dir -Parent)) {
        if ((Test-Path (Join-Path $dir 'Frame')) -and (Test-Path (Join-Path $dir 'Projects'))) { return $dir }
        $dir = Split-Path $dir -Parent
    }
    throw '[scene-toolchain] 无法定位仓库根（需要同时存在 Frame 与 Projects）'
}

$repoRoot = Find-RepoRoot
$tsRoot = Join-Path $repoRoot 'Frame\TypeScriptPrj\TsWorkspace'
$sceneRoot = Join-Path $tsRoot 'Scene'
$sceneBake = Join-Path $sceneRoot 'SceneBake'
$sceneFramework = Join-Path $sceneRoot 'SceneFramework'
$sceneFrameworkThree = Join-Path $sceneRoot 'SceneFrameworkThree'
$renderPost = Join-Path $sceneRoot 'RenderPost'
$threeRig = Join-Path $sceneRoot 'ThreeRig'

if (-not (Test-Path -LiteralPath $sceneBake -PathType Container)) {
    throw "[scene-toolchain] 找不到 SceneBake 包目录: $sceneBake"
}

# ── ① 依赖接线（幂等 + 自愈）────────────────────────────────
$sceneBakeNodeModules = Join-Path $sceneBake 'node_modules'
$donorNodeModules = Join-Path $sceneFrameworkThree 'node_modules'

function Connect-Package([string]$linkPath, [string]$targetPath) {
    if (Test-Path -LiteralPath $linkPath) { return }
    if (-not (Test-Path -LiteralPath $targetPath)) {
        throw "[scene-toolchain] 依赖来源不存在，无法接线: $targetPath"
    }
    New-Item -ItemType Junction -Path $linkPath -Target $targetPath | Out-Null
    Write-Step ("接线 {0} → {1}" -f (Split-Path $linkPath -Leaf), $targetPath)
}

# pnpm 把真实包放在 TsWorkspace 上层的 .pnpm 存储里，donor 只持有指向它的 Junction。
# 包目录被移动后这些 Junction 全部失效，因此按存储路径重建（不是假设它一直在）。
$pnpmStore = Join-Path $repoRoot 'Frame\TypeScriptPrj\node_modules\.pnpm'
function Resolve-StorePackage([string]$packageName) {
    if (-not (Test-Path -LiteralPath $pnpmStore)) { return $null }
    $hit = Get-ChildItem -LiteralPath $pnpmStore -Directory -Filter "$packageName@*" -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1
    if (-not $hit) { return $null }
    $inner = Join-Path $hit.FullName "node_modules\$packageName"
    if (Test-Path -LiteralPath $inner) { return $inner }
    return $null
}

if (-not (Test-Path -LiteralPath $donorNodeModules -PathType Container)) {
    New-Item -ItemType Directory -Path $donorNodeModules | Out-Null
}

# donor 自身的三方依赖 + 同仓包：断则重建，好则不动。
foreach ($name in @('three', 'typescript', 'vitest')) {
    $linkPath = Join-Path $donorNodeModules $name
    if (Test-Path -LiteralPath $linkPath) { continue }
    $storePath = Resolve-StorePackage $name
    if (-not $storePath) {
        throw "[scene-toolchain] 无法在 $pnpmStore 中找到 $name 的真实包；SceneFrameworkThree 的依赖必须先装好（pnpm install）"
    }
    New-Item -ItemType Junction -Path $linkPath -Target $storePath | Out-Null
    Write-Step ("修复断链 {0} → {1}" -f $name, $storePath)
}
Connect-Package (Join-Path $donorNodeModules 'scene-framework') $sceneFramework

if (-not (Test-Path -LiteralPath $sceneBakeNodeModules -PathType Container)) {
    New-Item -ItemType Directory -Path $sceneBakeNodeModules | Out-Null
}

foreach ($name in @('three', '@types', 'typescript', 'vitest', '.bin')) {
    Connect-Package (Join-Path $sceneBakeNodeModules $name) (Join-Path $donorNodeModules $name)
}
Connect-Package (Join-Path $sceneBakeNodeModules 'scene-framework') $sceneFramework
Connect-Package (Join-Path $sceneBakeNodeModules 'scene-framework-three') $sceneFrameworkThree

# 消费型包（RenderPost / ThreeRig）与 SceneBake 同级复用 donor：
# three / @types / typescript / .bin —— 它们不依赖 SceneFramework，只吃 THREE。
foreach ($consumer in @($renderPost, $threeRig)) {
    if (-not (Test-Path -LiteralPath $consumer -PathType Container)) {
        throw "[scene-toolchain] 找不到包目录: $consumer"
    }
    $consumerNodeModules = Join-Path $consumer 'node_modules'
    if (-not (Test-Path -LiteralPath $consumerNodeModules -PathType Container)) {
        New-Item -ItemType Directory -Path $consumerNodeModules | Out-Null
    }
    foreach ($name in @('three', '@types', 'typescript', '.bin')) {
        Connect-Package (Join-Path $consumerNodeModules $name) (Join-Path $donorNodeModules $name)
    }
}

# 零三方依赖的运行时包（RuntimeKit，直接位于 TsWorkspace 下）：
# 只需要编译期的 typescript，不接线 three。
$runtimeKit = Join-Path $tsRoot 'RuntimeKit'
if (-not (Test-Path -LiteralPath $runtimeKit -PathType Container)) {
    throw "[scene-toolchain] 找不到包目录: $runtimeKit"
}
$runtimeKitNodeModules = Join-Path $runtimeKit 'node_modules'
if (-not (Test-Path -LiteralPath $runtimeKitNodeModules -PathType Container)) {
    New-Item -ItemType Directory -Path $runtimeKitNodeModules | Out-Null
}
foreach ($name in @('typescript', '.bin')) {
    Connect-Package (Join-Path $runtimeKitNodeModules $name) (Join-Path $donorNodeModules $name)
}

# 纯核心布局包（SceneLayout）：只吃 scene-framework，复用 donor 的编译工具，不需要 three。
$sceneLayout = Join-Path $sceneRoot 'SceneLayout'
if (-not (Test-Path -LiteralPath $sceneLayout -PathType Container)) {
    throw "[scene-toolchain] 找不到包目录: $sceneLayout"
}
$sceneLayoutNodeModules = Join-Path $sceneLayout 'node_modules'
if (-not (Test-Path -LiteralPath $sceneLayoutNodeModules -PathType Container)) {
    New-Item -ItemType Directory -Path $sceneLayoutNodeModules | Out-Null
}
foreach ($name in @('typescript', '.bin')) {
    Connect-Package (Join-Path $sceneLayoutNodeModules $name) (Join-Path $donorNodeModules $name)
}
Connect-Package (Join-Path $sceneLayoutNodeModules 'scene-framework') $sceneFramework

# 零三方依赖的运行时包（PopulationKit / OptLoop，位于 TsWorkspace 下）：
# PopulationKit 只吃编译期 typescript；OptLoop 额外依赖 scene-framework（随机源与摘要）。
$zeroDepPackages = @(
    @{ Path = (Join-Path $tsRoot 'PopulationKit'); Name = 'PopulationKit' }
    @{ Path = (Join-Path $tsRoot 'OptLoop'); Name = 'OptLoop'; Framework = $true }
)
foreach ($package in $zeroDepPackages) {
    if (-not (Test-Path -LiteralPath $package.Path -PathType Container)) {
        throw "[scene-toolchain] 找不到包目录: $($package.Path)"
    }
    $packageNodeModules = Join-Path $package.Path 'node_modules'
    if (-not (Test-Path -LiteralPath $packageNodeModules -PathType Container)) {
        New-Item -ItemType Directory -Path $packageNodeModules | Out-Null
    }
    foreach ($name in @('typescript', '.bin')) {
        Connect-Package (Join-Path $packageNodeModules $name) (Join-Path $donorNodeModules $name)
    }
    if ($package.Framework) {
        Connect-Package (Join-Path $packageNodeModules 'scene-framework') $sceneFramework
    }
}

# ── ② 构建 ─────────────────────────────────────────────────
$tsc = Join-Path $donorNodeModules '.bin\tsc.CMD'
if (-not (Test-Path -LiteralPath $tsc)) {
    throw "[scene-toolchain] 找不到 tsc: $tsc（先确认 SceneFrameworkThree 依赖已安装）"
}

if ($Clean) {
    $buildDir = Join-Path $sceneBake 'build'
    if (Test-Path -LiteralPath $buildDir) { Remove-Item -LiteralPath $buildDir -Recurse -Force }
    Write-Step '已清除 SceneBake\build'
}

$cliPath = Join-Path $sceneBake 'build\cli.js'
$needsBuild = $Force -or -not (Test-Path -LiteralPath $cliPath)

if ($needsBuild) {
    Write-Step "tsc -b $sceneBake"
    Push-Location $sceneBake
    try {
        & $tsc -b 2>&1 | ForEach-Object { Write-Host $_ }
        $tscExit = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
    if ($tscExit -ne 0) {
        throw "[scene-toolchain] tsc -b 失败（退出码 $tscExit），见上方诊断"
    }
}
else {
    Write-Step '产物已存在，跳过构建（需要强制重建请加 -Force）'
}

# SceneLayout 是纯核心包，与 SceneBake 无依赖关系；增量构建一次，产物同样要校验。
Write-Step "tsc -b $sceneLayout"
Push-Location $sceneLayout
try {
    & $tsc -b 2>&1 | ForEach-Object { Write-Host $_ }
    $layoutExit = $LASTEXITCODE
}
finally {
    Pop-Location
}
if ($layoutExit -ne 0) {
    throw "[scene-toolchain] SceneLayout tsc -b 失败（退出码 $layoutExit），见上方诊断"
}

# 零依赖运行时包：PopulationKit（种群调度）、OptLoop（优化编排）。各自增量构建。
foreach ($package in $zeroDepPackages) {
    Write-Step "tsc -b $($package.Path)"
    Push-Location $package.Path
    try {
        & $tsc -b 2>&1 | ForEach-Object { Write-Host $_ }
        $packageExit = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
    if ($packageExit -ne 0) {
        throw "[scene-toolchain] $($package.Name) tsc -b 失败（退出码 $packageExit），见上方诊断"
    }
}

# ── ③ 产物校验：缺一即失败 ─────────────────────────────────
$expected = @(
    @{ Path = (Join-Path $sceneFramework 'build\index.js'); Name = 'scene-framework' }
    @{ Path = (Join-Path $sceneFrameworkThree 'build\index.js'); Name = 'scene-framework-three' }
    @{ Path = (Join-Path $sceneLayout 'build\index.js'); Name = 'scene-layout' }
    @{ Path = (Join-Path $tsRoot 'PopulationKit\build\index.js'); Name = 'population-kit' }
    @{ Path = (Join-Path $tsRoot 'OptLoop\build\index.js'); Name = 'opt-loop' }
    @{ Path = $cliPath; Name = 'scene-bake/cli' }
)

$missing = @($expected | Where-Object { -not (Test-Path -LiteralPath $_.Path -PathType Leaf) })
if ($missing.Count -gt 0) {
    $names = ($missing | ForEach-Object { $_.Name }) -join ', '
    throw "[scene-toolchain] 缺失构建产物: $names"
}

$cliSize = (Get-Item -LiteralPath $cliPath).Length
$linkCount = @(Get-ChildItem -LiteralPath $sceneBakeNodeModules -Force -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count
Write-Host ("[scene-toolchain] 就绪：cli.js {0} 字节 / node_modules 接线 {1} 项" -f $cliSize, $linkCount) -ForegroundColor Green
exit 0
