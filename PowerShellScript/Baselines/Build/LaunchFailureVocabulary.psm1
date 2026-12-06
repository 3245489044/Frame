#requires -Version 7.0
<#
.SYNOPSIS
    启动构建失败原因词表读取实现（LaunchFailureVocabulary.psd1 的唯一解析点）。

.DESCRIPTION
    S4 的失败原因提取正则从本模块取；任何新增失败形态只改 psd1，禁在入口内再写一份。
#>

function Get-LaunchFailurePatterns {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $path = Join-Path $RepoRoot 'Frame\PowerShellScript\Baselines\Build\LaunchFailureVocabulary.psd1'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw ('失败原因词表缺失：{0}' -f $path) }
    $table = Import-PowerShellDataFile -LiteralPath $path
    if ([string]$table.Schema -ne 'launch-failure-vocabulary-v1') { throw ('词表 Schema 不支持：{0}' -f [string]$table.Schema) }
    return @($table.Patterns)
}

function Get-LaunchStalePatterns {
    <#
    .SYNOPSIS
        陈旧类失败形态（StalePatterns）读取实现；与失败原因提取分账。
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $path = Join-Path $RepoRoot 'Frame\PowerShellScript\Baselines\Build\LaunchFailureVocabulary.psd1'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw ('失败原因词表缺失：{0}' -f $path) }
    $table = Import-PowerShellDataFile -LiteralPath $path
    if ([string]$table.Schema -ne 'launch-failure-vocabulary-v1') { throw ('词表 Schema 不支持：{0}' -f [string]$table.Schema) }
    if (-not ($table -is [System.Collections.IDictionary])) { return @() }
    if (-not $table.ContainsKey('StalePatterns')) { return @() }
    return @($table['StalePatterns'])
}

Export-ModuleMember -Function Get-LaunchFailurePatterns, Get-LaunchStalePatterns
