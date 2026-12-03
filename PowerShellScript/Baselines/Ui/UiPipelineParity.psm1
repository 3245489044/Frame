#requires -Version 7.0
<#
.SYNOPSIS
    UI pipeline 单语义对拍的唯一实现（门禁与配置生成共用）。

.DESCRIPTION
    两条生成链（Config\ui\dist\ui.generated.json 与 Card ui-surface.generated.json）各自是宿主唯一计划源；
    本模块把两份 pipeline 归一化后逐值比较，分叉即返回违规行（结构事实，不读执行者叙述）。

    消费方：
      · Environment\CentralTest\Tools\Gate\Ui\Surface\Check-UiPipelineParity.ps1（薄壳 + 负对照）
      · Frame\PowerShellScript\Share\Ui\Invoke-UiConfigGeneration.ps1（构建期阻断）
#>

Set-StrictMode -Version Latest

# canonical 键词表（镜像 Frame\CsharpPrj\Share\Frameworks\SurfacePaint\Hosting\Bootstrap\UiPipelineVocabulary.cs）。
$script:UiPipelineCanonicalKeys = @{
    'presentmodel'        = 'presentModel'
    'present_model'       = 'presentModel'
    'pagefieldsource'     = 'pageFieldSource'
    'page_field_source'   = 'pageFieldSource'
    'active_profile'      = 'active_profile'
    'activeprofile'       = 'active_profile'
    'producevolumes'      = 'produceVolumes'
    'produce_volumes'     = 'produceVolumes'
    'writesideband'       = 'writeSideband'
    'write_sideband'      = 'writeSideband'
    'evaltiermax'         = 'evalTierMax'
    'eval_tier_max'       = 'evalTierMax'
    'paintfreerequired'   = 'paintFreeRequired'
    'paint_free_required' = 'paintFreeRequired'
    'alpha.composed'      = 'alpha.composed'
    'alpha_composed'      = 'alpha.composed'
    'alpha.legacy'        = 'alpha.legacy'
    'alpha_legacy'        = 'alpha.legacy'
    'alpha.property'      = 'alpha.property'
    'alpha_property'      = 'alpha.property'
    'fallback_default'    = 'fallback_default'
    'fallbackdefault'     = 'fallback_default'
}

function ConvertTo-UiPipelineMap {
    param([object]$Pipeline)

    $map = @{}
    if ($null -eq $Pipeline) { return $map }
    foreach ($property in @($Pipeline.PSObject.Properties)) {
        $key = ([string]$property.Name).Trim()
        if ($key -ieq 'version') { continue }
        $normalizedKey = if ($script:UiPipelineCanonicalKeys.ContainsKey($key.ToLowerInvariant())) {
            $script:UiPipelineCanonicalKeys[$key.ToLowerInvariant()]
        }
        else { $key }
        $value = ([string]$property.Value).Trim()
        if ($value -ieq 'true' -or $value -eq '1') { $value = 'true' }
        elseif ($value -ieq 'false' -or $value -eq '0') { $value = 'false' }
        else { $value = $value.ToLowerInvariant() }
        $map[$normalizedKey] = $value
    }
    return $map
}

function Compare-UiPipelineMaps {
    param([hashtable]$Dist, [hashtable]$Card)

    $out = [System.Collections.Generic.List[string]]::new()
    foreach ($key in @(@($Dist.Keys) + @($Card.Keys) | Sort-Object -Unique)) {
        if (-not $Dist.ContainsKey($key)) { $out.Add(("[UP2] dist 缺语义键：{0}" -f $key)); continue }
        if (-not $Card.ContainsKey($key)) { $out.Add(("[UP2] Card 缺语义键：{0}" -f $key)); continue }
        if ([string]$Dist[$key] -ne [string]$Card[$key]) {
            $out.Add(("[UP3] {0} 分叉：dist='{1}' / Card='{2}'（归一化后仍不等）" -f $key, $Dist[$key], $Card[$key]))
        }
    }
    return $out
}

function Get-UiPipelineParityViolations {
    <#
    .SYNOPSIS
        dist pipeline ≡ Card ui-surface pipeline（违规行以 [UP*] 开头）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug'
    )

    $violations = [System.Collections.Generic.List[string]]::new()
    $distPath = Join-Path $RepoRoot 'Config\ui\dist\ui.generated.json'
    $cardPath = Join-Path $RepoRoot ("Projects\Card\BuildOutput\Declaration\{0}\config\ui-surface.generated.json" -f $Configuration)

    if (-not (Test-Path -LiteralPath $distPath -PathType Leaf)) {
        $violations.Add(("[UP1] dist 产物缺失：{0}（先跑 Invoke-UiConfigGeneration -Apply）" -f $distPath))
    }
    if (-not (Test-Path -LiteralPath $cardPath -PathType Leaf)) {
        $violations.Add(("[UP1] Card ui-surface 产物缺失：{0}（先构建 Card.Declaration）" -f $cardPath))
    }
    if ($violations.Count -gt 0) { return @($violations) }

    $distDoc = Get-Content -LiteralPath $distPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $cardDoc = Get-Content -LiteralPath $cardPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $dist = ConvertTo-UiPipelineMap -Pipeline $distDoc.pipeline
    $card = ConvertTo-UiPipelineMap -Pipeline $cardDoc.pipeline
    foreach ($item in @(Compare-UiPipelineMaps -Dist $dist -Card $card)) { $violations.Add($item) }
    Write-Verbose ("  [UP] dist 键={0} Card 键={1}" -f $dist.Count, $card.Count)
    return @($violations)
}

Export-ModuleMember -Function ConvertTo-UiPipelineMap, Compare-UiPipelineMaps, Get-UiPipelineParityViolations
