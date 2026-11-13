# ============================================================
# Bake-CsharpPrj.ps1
# CsharpPrj 权威烘焙 —— 主构建入口（Phase 4）
#
# 作用：等价于官方入口 `dotnet build Frame\CsharpPrj\MainProj.sln`（6 伞递归全集），
#       之后再刷新完整性 manifest+stamp。
#       注：MainProj.sln 本身就是权威烘焙入口（6 伞 ProjectReference 递归全部叶子工程），
#       本脚本只是“官方入口 + manifest 刷新”的一键封装；
#       正常开发增量直接 build MainProj.sln 即可，无需手动跑本脚本。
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

# 权威烘焙 = 官方入口 MainProj.sln（6 伞递归全部叶子工程），单命令等价旧 6 条逐伞构建
Write-Host "[Bake-CsharpPrj] dotnet build MainProj.sln（权威烘焙全集）…" -ForegroundColor Cyan
& dotnet build $sln -c $Configuration -v m --nologo "-p:BuildGuard_GlobalSession=$($gate.Session)"
if ($LASTEXITCODE -ne 0) { throw "烘焙失败（exit=$LASTEXITCODE）：$sln" }

# ★ D9/E1：DataCenter 平台库（独立解决方案 Frame\DataCenter\DataCenter.slnx）——
#   此前不在烘焙入口内 ⇒ 改了标准层源码而 dll 未重建时，manifest 仍报「全部就绪」（假绿），
#   下游以旧 dll 运行即 MissingMethodException（本批实测踩坑）。此处显式纳入烘焙；
#   陈旧件判据见 Generate-CsharpBakeManifest.ps1 的新鲜度段（存在性 ≠ 新鲜度）。
$dcSln = Join-Path (Split-Path -Parent $root) 'DataCenter\DataCenter.slnx'
if (Test-Path $dcSln) {
    Write-Host '[Bake-CsharpPrj] dotnet build DataCenter.slnx（平台库：标准层 / 协议层 …）…' -ForegroundColor Cyan
    & dotnet build $dcSln -c $Configuration -v m --nologo "-p:BuildGuard_GlobalSession=$($gate.Session)"
    if ($LASTEXITCODE -ne 0) { throw "烘焙失败（exit=$LASTEXITCODE）：$dcSln" }
} else {
    Write-Host "[Bake-CsharpPrj] 跳过 DataCenter：未找到 $dcSln" -ForegroundColor DarkYellow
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
