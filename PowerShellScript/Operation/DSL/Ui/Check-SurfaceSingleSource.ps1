#requires -Version 5.1
<#
.SYNOPSIS
    SurfaceSingleSource —— 外观单源类型唯一（可执行声明面 surface-single-source-v1）。

.DESCRIPTION
    判据载体 = Global\Environment\CentralTest\Tools\Gate\Registry 同级约定下的 RegistryClosure 声明面：
      Frame\PowerShellScript\Modules\Constraint\surface.single-source.registry.json

    本门执行 schema=registry-closure-v1 + ruleVersion=surface-single-source-v1 的闭合语义：
      · requiredKeys / scope.witnessKeys / scope.expectedMinimum 三者必须自洽（声明本身被校验）；
      · 单源类型必须出现在声明范围（Frame/CsharpPrj）内 —— 缺失 = RegistryGap；
      · 同一类型名不得在**两个不同目录**各有一份声明 —— RegistryDuplicate；
        partial（同目录多文件）按目录合并；Compat 转发别名须自证转发（P6 前有期限宽限）。

    限制（明示，不当万能）：改名复制（EndToEndSurfaceChannelPolicy）发现不了——那是 ConstraintWall
    路径白名单与调用点扫描的职责；本门只证明「同名类型唯一」。

    模式：默认报告；-Check 时违规 → 退出码 1。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check
)

$ErrorActionPreference = 'Stop'

$repoRoot = & (Join-Path ([regex]::Match($PSScriptRoot, '^(.+?)\\(?:Frame|Projects|Environment)\\').Groups[1].Value) 'Frame\PowerShellScript\Baselines\Initialize-GateModule.ps1')
$ctx = New-GateContext -ScriptRoot $PSScriptRoot -Root $Root -Check:$Check -Key 'SurfaceSingleSource'
$Root = $ctx.Root
$violations = $ctx.Violations

Write-GateHeader 'SurfaceSingleSource 外观单源类型唯一（surface-single-source-v1）'

Import-Module (Join-Path $Root 'Frame\PowerShellScript\Modules\Constraint\SurfaceSingleSource.psm1') -Force -DisableNameChecking

$spec = Get-SurfaceSingleSourceSpec -Root $Root
$wall = Get-SurfaceSingleSourceWall -Root $Root

Write-Host ("声明面：{0}" -f (ConvertTo-SurfaceRelative -Root $Root -Path $spec.Path)) -ForegroundColor Gray
Write-Host ("载体 {0}｜必需类型 {1}｜范围 {2}@{3}" -f $spec.Carrier.id, $spec.Required.Count, $spec.Scope.id, $spec.Scope.root) -ForegroundColor Gray

# ---- C0 声明面 ↔ 墙表不得分叉（两份单源登记必须逐键相等）----
$specKeys = @($spec.Required | Sort-Object)
$wallKeys = @($wall.Types.Keys | ForEach-Object { [string]$_ } | Sort-Object)
if (($specKeys -join '|') -ne ($wallKeys -join '|'))
{
    $violations.Add("[C0-DRIFT] 声明面必需类型与 ConstraintWall.SingleSourceTypes 不一致：spec=[$($specKeys -join ', ')] / wall=[$($wallKeys -join ', ')]（两份登记分叉）")
}

# ---- 扫描面（范围根由声明给出，且必须位于仓库根之内）----
$scopeRoot = Join-Path $Root (([string]$spec.Scope.root) -replace '/', '\')
if (-not (Test-Path -LiteralPath $scopeRoot -PathType Container))
{
    $violations.Add("[C1-SCOPE] 声明范围根不存在：$($spec.Scope.root)（判据无标的）")
}
else
{
    $scopeRel = ConvertTo-SurfaceRelative -Root $Root -Path $scopeRoot
    Write-Host ("扫描范围：{0}（实测根 = 声明根）" -f $scopeRel) -ForegroundColor Gray
}

$files = @(Get-SurfaceScanFiles -Root $Root -Dirs @([string]$spec.Scope.root) -Excludes $wall.Excludes)
$declarations = @(Get-SurfaceTypeDeclarations -Root $Root -Files $files -Types $spec.Required)

Write-Host ("扫描文件 {0} 个｜命中单源类型声明 {1} 处" -f $files.Count, $declarations.Count) -ForegroundColor Gray
foreach ($d in $declarations)
{
    Write-Host ("  {0} @ {1}:{2}" -f $d.Type, $d.File, $d.Line) -ForegroundColor DarkGray
}

foreach ($issue in @(Test-SurfaceSingleSourceUniqueness -Declarations $declarations -Required $spec.Required -TypeDirs $wall.Types -Id 'C2')) { $violations.Add($issue) }

# ---- 负对照（H2）：同一谓词，故意制造重复声明 / 缺失声明，必须判红 ----
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('surface-single-source-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture -Force | Out-Null
try
{
    $wrongDir = Join-Path $fixture 'Operation\EndToEndDriven\WinForms\Paint'
    New-Item -ItemType Directory -Path $wrongDir -Force | Out-Null
    $dupFile = Join-Path $wrongDir 'SurfaceChannelPolicy.cs'
    Set-Content -LiteralPath $dupFile -Value "namespace Operation.EndToEndDriven.Paint;`r`npublic static class SurfaceChannelPolicy { }" -Encoding UTF8

    $dupDecls = @(Get-SurfaceTypeDeclarations -Root $fixture -Files @($dupFile) -Types @('SurfaceChannelPolicy'))
    $realModelDir = 'Frame/CsharpPrj/Share/Frameworks/Conversation/Rendering/Surface/Model'
    $mixed = @($dupDecls) + @([pscustomobject]@{
            Type = 'SurfaceChannelPolicy'; File = 'Frame/CsharpPrj/Share/Frameworks/Conversation/Rendering/Surface/Model/SurfaceChannelPolicy.cs'
            FullFile = (Join-Path $Root 'Frame\CsharpPrj\Share\Frameworks\Conversation\Rendering\Surface\Model\SurfaceChannelPolicy.cs')
            Dir = $realModelDir; Line = 1
        })

    $dupIssues = @(Test-SurfaceSingleSourceUniqueness -Declarations $mixed -Required @('SurfaceChannelPolicy') -TypeDirs $wall.Types -Id 'NC')
    if (-not (@($dupIssues) | Where-Object { $_ -match 'NC-DUP' }))
    {
        $violations.Add('[NC-DUP] 负对照失效：同名类型放到错误目录（Operation/EndToEndDriven/...）未被判为重复')
    }

    $gapIssues = @(Test-SurfaceSingleSourceUniqueness -Declarations @() -Required @('SurfaceChannelPolicy') -TypeDirs $wall.Types -Id 'NC')
    if (-not (@($gapIssues) | Where-Object { $_ -match 'NC-GAP' }))
    {
        $violations.Add('[NC-GAP] 负对照失效：必需单源类型整体缺失未被判为缺口')
    }

    $goodIssues = @(Test-SurfaceSingleSourceUniqueness -Declarations @($mixed[1]) -Required @('SurfaceChannelPolicy') -TypeDirs $wall.Types -Id 'NC')
    if (@($goodIssues).Count -ne 0)
    {
        $violations.Add("[NC-GREEN] 负对照污染：唯一且位于允许目录的声明被判红（$(@($goodIssues) -join '；')）")
    }

    Write-Host '负对照：错误目录同名类型 ⇒ DUP（已判红）；缺失 ⇒ GAP（已判红）；唯一正样本 ⇒ 绿' -ForegroundColor DarkGray
}
finally
{
    Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue
}

Write-GateVerdict -Violations $violations -Check:$Check -Key 'SurfaceSingleSource' `
    -Hint '单源类型只能在登记目录声明一次：改声明面（registry.json）与 ConstraintWall.SingleSourceTypes 必须同批；禁新增第二份同名类型'
