#requires -Version 5.1
<#
.SYNOPSIS
    BuildChangeSet 内核导入单入口（幂等；禁 -Force 重载）。

.DESCRIPTION
    对齐 BuildGeneration\Bootstrap.ps1 的 D-08 防护：
      · 空路径/缺件 ⇒ throw（改动判据不可判，禁静默回退）；
      · Import-Module -Global（无 -Force）⇒ 调用方与内核同一实例，不顶掉调用方正在用的实例。

    用法：
        . (Join-Path <内核目录> 'Bootstrap.ps1')
        Initialize-BuildChangeSet -Path (Join-Path <内核目录> 'BuildChangeSet.psm1')
#>

function Initialize-BuildChangeSet {
    <#
    .SYNOPSIS
        幂等加载 BuildChangeSet 模块，返回已加载的模块实例。
    #>
    param([Parameter(Mandatory = $true)][string]$Path)

    $full = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        throw "缺少改动面内核：$full（改动判据不可复算，禁以本地实现顶替）"
    }

    Import-Module $full -Global -DisableNameChecking
    return (Get-Module -Name 'BuildChangeSet')
}
