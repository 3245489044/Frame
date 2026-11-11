#requires -Version 5.1
<#
.SYNOPSIS
    SurfaceSinglePlacement —— 单源类型只允许出现在登记目录（ConstraintWall 白名单）。

.DESCRIPTION
    数据面（唯一）= Frame\PowerShellScript\Modules\Constraint\ConstraintWall.settings.psd1：
      SingleSourceTypes  = 类型名 → { Dirs（允许目录）; AliasDirs（仅转发别名）; AliasDueWhen }
      SingleSourceScanDirs = 扫描面

    判据：
      · 出现在扫描面的单源类型，其声明目录必须是该类型的登记目录（前缀匹配）；
      · AliasDirs 命中者必须自证「转发到 Materials.<Type>. 且不自持同名 enum」；
      · 每个登记类型必须在扫描面有声明（否则白名单空转 ⇒ 拒绝假绿）。

    与 Check-SurfaceSingleSource.ps1 分工：本门判「目录对不对」，那道门判「同名类型唯一」。
    模式：默认报告；-Check 时违规 → 退出码 1。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check
)

$ErrorActionPreference = 'Stop'

$repoRoot = & (Join-Path ([regex]::Match($PSScriptRoot, '^(.+?)\\(?:Frame|Projects|Environment)\\').Groups[1].Value) 'Frame\PowerShellScript\Baselines\Initialize-GateModule.ps1')
$ctx = New-GateContext -ScriptRoot $PSScriptRoot -Root $Root -Check:$Check -Key 'SurfaceSinglePlacement'
$Root = $ctx.Root
$violations = $ctx.Violations

Write-GateHeader 'SurfaceSinglePlacement 单源类型允许目录（ConstraintWall 白名单）'

Import-Module (Join-Path $Root 'Frame\PowerShellScript\Modules\Constraint\SurfaceSingleSource.psm1') -Force -DisableNameChecking

$wall = Get-SurfaceSingleSourceWall -Root $Root

# 前置：每条登记目录必须存在（否则前缀判据会 0 贡献且不报错）。
foreach ($type in @($wall.Types.Keys))
{
    $entry = $wall.Types[$type]
    foreach ($dir in @($entry.Dirs) + @($entry.AliasDirs))
    {
        if ([string]::IsNullOrWhiteSpace([string]$dir)) { continue }
        $full = Join-Path $Root (([string]$dir) -replace '/', '\')
        if (-not (Test-Path -LiteralPath $full -PathType Container))
        {
            $violations.Add("[P0-DIR] [$type] 登记目录不存在：$dir（白名单对该目录 0 贡献）")
        }
    }
}

$types = @($wall.Types.Keys | ForEach-Object { [string]$_ })
$files = @(Get-SurfaceScanFiles -Root $Root -Dirs $wall.ScanDirs -Excludes $wall.Excludes)
$declarations = @(Get-SurfaceTypeDeclarations -Root $Root -Files $files -Types $types)

Write-Host ("扫描面 {0} 个目录｜{1} 个 *.cs｜单源声明 {2} 处" -f $wall.ScanDirs.Count, $files.Count, $declarations.Count) -ForegroundColor Gray
foreach ($d in $declarations)
{
    Write-Host ("  {0} @ {1}:{2}" -f $d.Type, $d.File, $d.Line) -ForegroundColor DarkGray
}

foreach ($issue in @(Test-SurfaceSingleSourcePlacement -Declarations $declarations -TypeDirs $wall.Types -Id 'P1')) { $violations.Add($issue) }

# ---- 负对照（H2）：同一谓词，错误目录必须红、正确目录必须绿、别名不自证必须红 ----
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('surface-placement-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture -Force | Out-Null
try
{
    $badFile = Join-Path $fixture 'SurfaceChannelPolicy.cs'
    Set-Content -LiteralPath $badFile -Value "namespace Operation.EndToEndDriven.Paint;`r`npublic static class SurfaceChannelPolicy { }" -Encoding UTF8

    $badDecl = [pscustomobject]@{
        Type = 'SurfaceChannelPolicy'; File = 'Operation/EndToEndDriven/WinForms/Paint/SurfaceChannelPolicy.cs'
        FullFile = $badFile; Dir = 'Operation/EndToEndDriven/WinForms/Paint'; Line = 1
    }
    $badIssues = @(Test-SurfaceSingleSourcePlacement -Declarations @($badDecl) -TypeDirs @{
            'SurfaceChannelPolicy' = @{ Dirs = @('Frame/CsharpPrj/Share/Frameworks/Conversation/Rendering/Surface/Model') }
        } -Id 'NC')
    if (-not (@($badIssues) | Where-Object { $_ -match 'NC-OUT' }))
    {
        $violations.Add('[NC-OUT] 负对照失效：单源类型放到未登记目录（Operation/EndToEndDriven/...）未判红')
    }

    $aliasFile = Join-Path $fixture 'AliasNoForward.cs'
    Set-Content -LiteralPath $aliasFile -Value "namespace Share.SurfacePaint.Compat;`r`npublic static class SurfaceMaterialGap { public static bool IsGap(object k) => true; }" -Encoding UTF8
    $aliasDecl = [pscustomobject]@{
        Type = 'SurfaceMaterialGap'; File = 'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Compat/AliasNoForward.cs'
        FullFile = $aliasFile; Dir = 'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Compat'; Line = 1
    }
    $aliasIssues = @(Test-SurfaceSingleSourcePlacement -Declarations @($aliasDecl) -TypeDirs @{
            'SurfaceMaterialGap' = @{
                Dirs = @('Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Materials')
                AliasDirs = @('Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Compat')
            }
        } -Id 'NC')
    if (-not (@($aliasIssues) | Where-Object { $_ -match 'NC-ALIAS' }))
    {
        $violations.Add('[NC-ALIAS] 负对照失效：Compat 别名未转发到 Materials.*（自持实现）未判红')
    }

    # 正样本：登记目录内的真实声明不得判红。
    $realModel = Join-Path $Root 'Frame\CsharpPrj\Share\Frameworks\Conversation\Rendering\Surface\Model\SurfaceChannelPolicy.cs'
    $goodDecl = [pscustomobject]@{
        Type = 'SurfaceChannelPolicy'; File = 'Frame/CsharpPrj/Share/Frameworks/Conversation/Rendering/Surface/Model/SurfaceChannelPolicy.cs'
        FullFile = $realModel; Dir = 'Frame/CsharpPrj/Share/Frameworks/Conversation/Rendering/Surface/Model'; Line = 24
    }
    $goodIssues = @(Test-SurfaceSingleSourcePlacement -Declarations @($goodDecl) -TypeDirs @{
            'SurfaceChannelPolicy' = @{ Dirs = @('Frame/CsharpPrj/Share/Frameworks/Conversation/Rendering/Surface/Model') }
        } -Id 'NC')
    if (@($goodIssues).Count -ne 0)
    {
        $violations.Add("[NC-GREEN] 负对照污染：允许目录内的声明被判红（$(@($goodIssues) -join '；')）")
    }

    Write-Host '负对照：错误目录 ⇒ OUT（已判红）；别名未转发 ⇒ ALIAS（已判红）；允许目录 ⇒ 绿' -ForegroundColor DarkGray
}
finally
{
    Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue
}

Write-GateVerdict -Violations $violations -Check:$Check -Key 'SurfaceSinglePlacement' `
    -Hint '单源类型只能声明在 ConstraintWall.SingleSourceTypes 登记的目录；Compat 只允许自证转发的别名'
