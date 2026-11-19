# ============================================================
# Bake-CsharpPrj.ps1
# CsharpPrj 权威烘焙 —— 主构建入口（Phase 4）
#
# 作用：经唯一构建执行体 Build-Product 烘焙 frame-csharp（MainProj.sln，6 伞递归全集）
#       与 datacenter（DataCenter.slnx），之后再刷新完整性 manifest + stamp + 构建身份。
#       注：MainProj.sln 仍是权威烘焙语义（6 伞 ProjectReference 递归全部叶子工程）；
#       本脚本 = 「发给 Build-Product 的请求 + manifest/身份收尾」，自身不裸调 dotnet build
#       （EN-4 单执行体：dotnet build 只允许出现在 Build-Product.ps1）。
#
# 用法：pwsh Frame\CsharpPrj\Bake-CsharpPrj.ps1 [-Configuration Debug|Release]
# 设计依据：Docs/analysis/2026/9/9.8/2026-09-08-烘焙框架彻底完善-落地方案.md Phase 4
# ============================================================
param([string]$Configuration = 'Debug', [switch]$AllowInUse)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$sln = Join-Path $root 'MainProj.sln'
if (-not (Test-Path $sln)) { throw "缺少 MainProj.sln：$sln" }

# 仓库级构建门（与全部构建入口共享同一机器级互斥量；嵌套调用复用会话 ⇒ 不自锁死）
$repoRoot = Split-Path -Parent (Split-Path -Parent $root)
Import-Module (Join-Path $repoRoot 'Projects\BuildFramework\Safety\BuildGate.psm1') -Force -Global
$gate = Enter-BuildGate -RepoRoot $repoRoot -Purpose 'Bake-CsharpPrj' -Wait -TimeoutMinutes 30
try {

# 占用前置断言：权威目录的程序集若正被运行中进程加载，原地重写会造成运行期 IOException / 半套产物。
$sfRoot = Join-Path $repoRoot 'Projects\BuildFramework\Safety'
$bakeOut = Join-Path $root "BuildOutput\$Configuration"
$idleArgs = @('-NoProfile', '-File', (Join-Path $sfRoot 'Assert-BuildOutputIdle.ps1'), '-Root', $bakeOut)
if ($AllowInUse) { $idleArgs += '-AllowInUse' }
& pwsh @idleArgs
if ($LASTEXITCODE -ne 0) { throw "权威输出目录正被运行中进程加载：$bakeOut；请先退出相关进程（或显式 -AllowInUse）。" }

# 构建执行体单一化（EN-4 / P1）：本件不再裸调 dotnet build —— 一律发给 Build-Product（唯一执行体）。
# 作用域用构建图 id（frame-csharp / datacenter），与 BuildTargetMap.props 单源一致；
# 缺 DataCenter.slnx 时只烘 frame-csharp（保留原「跳过 DataCenter」语义）。
$buildProduct = Join-Path $repoRoot 'Projects\BuildFramework\Entry\Build-Product.ps1'
if (-not (Test-Path -LiteralPath $buildProduct)) { throw "缺少构建执行体 Build-Product.ps1：$buildProduct" }

$dcSln = Join-Path (Split-Path -Parent $root) 'DataCenter\DataCenter.slnx'
$targetIds = @('frame-csharp')
if (Test-Path -LiteralPath $dcSln) {
    $targetIds += 'datacenter'
} else {
    Write-Host "[Bake-CsharpPrj] 跳过 DataCenter：未找到 $dcSln" -ForegroundColor DarkYellow
}

# ★ D9/E1：DataCenter 平台库此前不在烘焙入口内 ⇒ 改了标准层源码而 dll 未重建时 manifest 假绿；
#   今由构建图 id 'datacenter' 纳入同一执行体（陈旧件判据仍在 Generate-CsharpBakeManifest.ps1）。
Write-Host ("[Bake-CsharpPrj] 烘焙 → Build-Product -TargetIds {0}（唯一 dotnet build 执行体）…" -f ($targetIds -join ',')) -ForegroundColor Cyan
& pwsh -NoProfile -File $buildProduct -TargetIds $targetIds -Configuration $Configuration -NoConsumerClosure -Wait
if ($LASTEXITCODE -ne 0) {
    throw ("烘焙失败（exit={0}）：Build-Product -TargetIds {1}" -f $LASTEXITCODE, ($targetIds -join ','))
}

Write-Host '[Bake-CsharpPrj] 刷新完整性 manifest + stamp …' -ForegroundColor Cyan
$gen = Join-Path $root 'Generate-CsharpBakeManifest.ps1'
& pwsh -NoProfile -File $gen -Configuration $Configuration
if ($LASTEXITCODE -ne 0) { throw "manifest 刷新失败（exit=$LASTEXITCODE）：$gen" }

# 落下构建身份（.build-identity.json）：之后任何对权威目录的原地覆盖都会被 Test-BuildCoherence 判红。
& pwsh -NoProfile -File (Join-Path $sfRoot 'New-BuildOutputIdentity.ps1') -Root $bakeOut -Producer 'frame-bake' -Configuration $Configuration
if ($LASTEXITCODE -ne 0) { throw "构建身份写入失败：$bakeOut" }
$dcOut = Join-Path (Split-Path -Parent $root) "DataCenter\BuildOutput\$Configuration"
if (Test-Path -LiteralPath $dcOut) {
    & pwsh -NoProfile -File (Join-Path $sfRoot 'New-BuildOutputIdentity.ps1') -Root $dcOut -Producer 'frame-bake' -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) { throw "构建身份写入失败：$dcOut" }
}

Write-Host '[Bake-CsharpPrj] 完成。权威目录：' (Join-Path $root "BuildOutput\$Configuration") -ForegroundColor Green

}
finally { Exit-BuildGate -Scope $gate }
