#requires -Version 7.0
<#
.SYNOPSIS
    生成器面单源读取实现（GeneratorFace.psd1 的唯一解析点）。

.DESCRIPTION
    「配置生成用到的生成器」= 工程 / 源根 / 二进制 / deps 闭包。
    消费方（配置生成脚本、门禁）禁止再手写二进制或工程清单。
    闭包由 *.deps.json 的 runtime 段派生；白名单 ClosureExcludes 为封闭枚举 + 理由。

    缺 deps.json ⇒ State='Unrecorded(deps)'（⊥，不冒充空集）。
#>

Set-StrictMode -Version Latest

function Get-GeneratorFaceTablePath {
    param([Parameter(Mandatory = $true)][string]$RepoRoot)
    return (Join-Path $RepoRoot 'Frame\PowerShellScript\Baselines\Ui\GeneratorFace.psd1')
}

function Get-GeneratorFace {
    <#
    .SYNOPSIS
        face 表 → 生成器条目（二进制/闭包已按 Configuration 展开）。
    .OUTPUTS
        PSCustomObject：Id / Project / Sources[] / Binary / Binaries[] / DepsJson / ConfigFollow / Closure[] / State
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug'
    )

    $tablePath = Get-GeneratorFaceTablePath -RepoRoot $RepoRoot
    if (-not (Test-Path -LiteralPath $tablePath -PathType Leaf)) { throw ('GeneratorFace 声明缺失：{0}' -f $tablePath) }
    $table = Import-PowerShellDataFile -LiteralPath $tablePath
    if ([string]$table.Schema -ne 'generator-face-v1') { throw ('GeneratorFace Schema 不支持：{0}' -f [string]$table.Schema) }

    $excludes = @($table.ClosureExcludes)
    $out = [System.Collections.Generic.List[object]]::new()

    foreach ($entry in @($table.Generators)) {
        $config = if ([bool]$entry.ConfigFollow) { $Configuration } else { 'Debug' }
        $binary = ([string]$entry.BinaryTemplate).Replace('{configuration}', $config)
        $deps = ([string]$entry.DepsJsonTemplate).Replace('{configuration}', $config)
        $closure = [System.Collections.Generic.List[string]]::new()
        $state = 'Ok'

        $depsAbs = Join-Path $RepoRoot $deps
        if (-not (Test-Path -LiteralPath $depsAbs -PathType Leaf)) {
            $state = 'Unrecorded(deps)'
        }
        else {
            $doc = Get-Content -LiteralPath $depsAbs -Raw -Encoding UTF8 | ConvertFrom-Json
            $names = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            foreach ($targetProp in @($doc.targets.PSObject.Properties)) {
                foreach ($lib in @($targetProp.Value.PSObject.Properties)) {
                    $runtimeProp = $lib.Value.PSObject.Properties['runtime']
                    if ($null -eq $runtimeProp) { continue }
                    foreach ($fileProp in @($runtimeProp.Value.PSObject.Properties)) {
                        $name = [IO.Path]::GetFileNameWithoutExtension([string]$fileProp.Name)
                        if ([string]::IsNullOrWhiteSpace($name)) { continue }
                        [void]$names.Add($name)
                    }
                }
            }
            $dir = Split-Path -Parent $binary
            foreach ($name in @($names | Sort-Object)) {
                $excluded = $false
                foreach ($ex in $excludes) {
                    if ($name -match [string]$ex.Pattern) { $excluded = $true; break }
                }
                if ($excluded) { continue }
                $closure.Add([IO.Path]::Combine($dir, ($name + '.dll')))
            }
        }

        $out.Add([pscustomobject]@{
                Id          = [string]$entry.Id
                Project     = [string]$entry.Project
                Sources     = @($entry.SourceRoots)
                Binary      = $binary
                Binaries    = @(@($binary) + @($closure))
                DepsJson    = $deps
                ConfigFollow = [bool]$entry.ConfigFollow
                Closure     = @($closure)
                State       = $state
            })
    }

    return @($out)
}

Export-ModuleMember -Function Get-GeneratorFace, Get-GeneratorFaceTablePath
