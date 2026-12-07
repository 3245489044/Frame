#requires -Version 5.1
<#
.SYNOPSIS
    .ushar [Config] 表的唯一 PowerShell 读口（门禁侧单解析实现）。

.DESCRIPTION
    本模块只做“行 + 键值”解析；语义（哪些键是判据/阈值/级联）由调用方按 key 解释。
    运行期解析仍由 Agent.Axioms.DataKernel.DataKernelLoader（UsharpCompilation）承担；
    本模块消除的是门禁各自手写正则的第二/第三/第四份实现。
#>

function Read-UsharpConfigRows {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Text)

    $rows = @{}
    $current = $null
    foreach ($raw in ($Text -split "`r?`n")) {
        if ($raw -match '^\s*#' -or $raw.Trim().Length -eq 0) { continue }

        $declared = [regex]::Match($raw, '^\[Config\]\s+(?<name>[^:\s]+)\s*:?\s*(?<rest>.*)$')
        if ($declared.Success) {
            $current = $declared.Groups['name'].Value.Trim()
            $rows[$current] = @{}
            if ($declared.Groups['rest'].Value -match 'value\s*=\s*(?<v>\S+)') {
                $rows[$current]['value'] = $Matches['v']
            }
            continue
        }

        if ($null -ne $current -and $raw -match '^\s+(?<key>[A-Za-z_][\w.]*)\s*=\s*(?<value>.*)$') {
            $rows[$current][$Matches['key']] = $Matches['value'].Trim()
            continue
        }

        if ($raw -match '^\s*\[') { $current = $null }
    }

    return $rows
}

function Read-UsharpConfigRowsFromFile {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { return @{} }
    return (Read-UsharpConfigRows -Text ([System.IO.File]::ReadAllText($Path)))
}

Export-ModuleMember -Function Read-UsharpConfigRows, Read-UsharpConfigRowsFromFile
