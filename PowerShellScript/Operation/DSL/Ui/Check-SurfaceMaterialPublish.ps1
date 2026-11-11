#requires -Version 5.1
<#
.SYNOPSIS
    SurfaceMaterialPublish —— 材质目录单写入口（surface-publish-single-entry-v1）。

.DESCRIPTION
    `SurfaceMaterialCatalog` 的逐面 `Set*` 已降为非公共（`Publish` 是唯一写入口）。
    因此本门的规则按「非公共后仍需 0 处外部调用」写，而不是假设它们还公共：

      C1  生产代码（Frame/CsharpPrj + Projects）里，`SurfaceMaterialCatalog` / `SkinMaterialCatalog` 的
           Set* 调用必须为 0（定义文件本身除外；Compat 门面也算外部调用）。
      C2  每个装配根恰 1 次 `SurfaceMaterialCatalog.Publish(`（多份载荷必须合成一份快照）。
      C3  `SkinDecorator.Enabled` 的写入点只允许在装配根，取值只能是硬 false 或 *HasPublishedSurfaces。

    数据面 = ConstraintWall.settings.psd1 的 SurfaceMaterialCallSite（与声明面 surfaceCallSiteRule 同集）。
    测试代码（Environment/CentralTest）不在扫描面：测试走公共 API，由编译期判定。
    模式：默认报告；-Check 时违规 → 退出码 1。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check
)

$ErrorActionPreference = 'Stop'

$repoRoot = & (Join-Path ([regex]::Match($PSScriptRoot, '^(.+?)\\(?:Frame|Projects|Environment)\\').Groups[1].Value) 'Frame\PowerShellScript\Baselines\Initialize-GateModule.ps1')
$ctx = New-GateContext -ScriptRoot $PSScriptRoot -Root $Root -Check:$Check -Key 'SurfaceMaterialPublish'
$Root = $ctx.Root
$violations = $ctx.Violations

Write-GateHeader 'SurfaceMaterialPublish 材质目录单写入口（surface-publish-single-entry-v1）'

Import-Module (Join-Path $Root 'Frame\PowerShellScript\Modules\Constraint\SurfaceSingleSource.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $Root 'Frame\PowerShellScript\Operation\DSL\Meta\TextOps.psm1') -Force

$spec = Get-SurfaceSingleSourceSpec -Root $Root
$wall = Get-SurfaceSingleSourceWall -Root $Root
$rule = $spec.CallSiteRule
$callSite = $wall.CallSite

$members = @($callSite.WriteMembers | ForEach-Object { [string]$_ } | Where-Object { $_ })
if ($members.Count -eq 0) { throw 'SurfaceMaterialCallSite.WriteMembers 为空（不可判定）' }

$definitionRel = ([string]$callSite.DefinitionFile) -replace '\\', '/'
$rootFiles = @($rule.assemblyRoots | ForEach-Object { ([string]$_.file) -replace '\\', '/' })
$enabledFiles = @($callSite.EnabledWriteFiles | ForEach-Object { ([string]$_) -replace '\\', '/' })

# ---- C0 声明面 ↔ 墙表不得分叉 ----
foreach ($f in $rootFiles)
{
    if ($enabledFiles -notcontains $f)
    {
        $violations.Add("[C0-DRIFT] 装配根 $f 未登记在 EnabledWriteFiles（两处登记分叉）")
    }
}

# ---- C1 Set* 外部调用 = 0 ----
$files = @(Get-SurfaceScanFiles -Root $Root -Dirs @($callSite.ScanDirs) -Excludes $wall.Excludes)
$writeCalls = [System.Collections.Generic.List[object]]::new()
foreach ($full in $files)
{
    $rel = ConvertTo-SurfaceRelative -Root $Root -Path $full
    if ([string]$rel -eq $definitionRel) { continue }

    $raw = [IO.File]::ReadAllText($full)
    $mentionsCatalog = ($raw.IndexOf('SurfaceMaterialCatalog', [StringComparison]::Ordinal) -ge 0) -or ($raw.IndexOf('SkinMaterialCatalog', [StringComparison]::Ordinal) -ge 0)
    if (-not $mentionsCatalog)
    {
        continue
    }

    foreach ($code in @(Get-CodeLines -Path $full -Language slash))
    {
        if (Test-SurfaceMaterialWriteCall -Text ([string]$code.Text) -Members $members)
        {
            $writeCalls.Add([pscustomobject]@{ File = $rel; Line = [int]$code.Number; Text = ([string]$code.Text).Trim() })
        }
    }
}

Write-Host ("扫描面 {0} 个 *.cs｜Set* 外部调用 {1} 处" -f $files.Count, $writeCalls.Count) -ForegroundColor Gray
foreach ($h in $writeCalls)
{
    $violations.Add("[C1-SET] Set* 已降为非公共，外部不得调用：$($h.File):$($h.Line) → $($h.Text)")
}

# ---- C2 每装配根恰 1 次 Publish ----
foreach ($r in @($rule.assemblyRoots))
{
    $rel = ([string]$r.file) -replace '\\', '/'
    $full = Join-Path $Root ($rel -replace '/', '\')
    if (-not (Test-Path -LiteralPath $full))
    {
        $violations.Add("[C2-ROOT] 装配根不存在：$rel（判据无标的）")
        continue
    }

    $count = 0
    foreach ($code in @(Get-CodeLines -Path $full -Language slash))
    {
        if (Test-SurfacePublishCall -Text ([string]$code.Text)) { $count++ }
    }

    $expected = [int]$r.expectedPublish
    Write-Host ("装配根 {0}：Publish {1} 次（期望 {2}）" -f $rel, $count, $expected) -ForegroundColor Gray
    if ($count -ne $expected)
    {
        $violations.Add("[C2-PUBLISH] 装配根 $rel 的 Publish 调用为 $count 次，期望 $expected 次（多份载荷须合成一份 SurfaceMaterialPublication）")
    }
}

# ---- C3 SkinDecorator.Enabled 写入点 ----
$enabledWrites = [System.Collections.Generic.List[object]]::new()
foreach ($full in $files)
{
    $raw = [IO.File]::ReadAllText($full)
    if ($raw.IndexOf('SkinDecorator.Enabled', [StringComparison]::Ordinal) -lt 0) { continue }

    $rel = ConvertTo-SurfaceRelative -Root $Root -Path $full
    foreach ($code in @(Get-CodeLines -Path $full -Language slash))
    {
        $probe = Get-SurfaceDecoratorEnabledWrite -Text ([string]$code.Text)
        if (-not $probe.IsWrite) { continue }

        $enabledWrites.Add([pscustomobject]@{ File = $rel; Line = [int]$code.Number; Value = [string]$probe.Value; Ok = [bool]$probe.Ok })
        if ($enabledFiles -notcontains $rel)
        {
            $violations.Add("[C3-WRITER] SkinDecorator.Enabled 写入点不在装配根白名单：$rel`:$($code.Number)（禁新增第二个写点）")
        }
        if (-not $probe.Ok)
        {
            $violations.Add("[C3-VALUE] SkinDecorator.Enabled 取值非法：$rel`:$($code.Number) = $($probe.Value)（只允许 false 或 *HasPublishedSurfaces）")
        }
    }
}

$deciding = @($enabledWrites | Where-Object { [string]$_.Value -match 'HasPublishedSurfaces$' })
Write-Host ("Enabled 写入 {0} 处｜由 HasPublishedSurfaces 决定 {1} 处" -f $enabledWrites.Count, $deciding.Count) -ForegroundColor Gray
if ($deciding.Count -eq 0)
{
    $violations.Add('[C3-DECIDE] 无任何写入点由 HasPublishedSurfaces 决定（启用判据没有消费者）')
}

# ---- 负对照（H2）：同一谓词，正/负样本各一 ----
$badSet = Test-SurfaceMaterialWriteCall -Text 'var x = SkinMaterialCatalog.Set(map);' -Members $members
$goodSet = Test-SurfaceMaterialWriteCall -Text 'SurfaceMaterialCatalog.Publish(publication);' -Members $members
if (-not $badSet) { $violations.Add('[NC-SET] 负对照失效：外部 Set* 调用样本未被判红') }
if ($goodSet) { $violations.Add('[NC-SET] 负对照污染：Publish 调用被误判为 Set* 外部调用') }

$badPublish = Test-SurfacePublishCall -Text 'SkinMaterialCatalog.Publish(publication);'
if ($badPublish) { $violations.Add('[NC-PUBLISH] 负对照失效：非 SurfaceMaterialCatalog.Publish 被当成装配发布') }

$badEnabled = Get-SurfaceDecoratorEnabledWrite -Text 'SkinDecorator.Enabled = true;'
$goodEnabled = Get-SurfaceDecoratorEnabledWrite -Text 'SkinDecorator.Enabled = SkinMaterialCatalog.HasPublishedSurfaces;'
if (-not $badEnabled.IsWrite -or $badEnabled.Ok) { $violations.Add('[NC-ENABLED] 负对照失效：Enabled = true 未被判为非法取值') }
if (-not $goodEnabled.Ok) { $violations.Add('[NC-ENABLED] 负对照污染：Enabled = *HasPublishedSurfaces 被误判') }

Write-Host '负对照：外部 Set* ⇒ 红；Publish 正样本 ⇒ 绿；Enabled=true ⇒ 红；Enabled=*HasPublishedSurfaces ⇒ 绿' -ForegroundColor DarkGray

Write-GateVerdict -Violations $violations -Check:$Check -Key 'SurfaceMaterialPublish' `
    -Hint '写入口只有一个：SurfaceMaterialCatalog.Publish(整份快照)；逐面 Set* 保持非公共，外部调用为 0'
