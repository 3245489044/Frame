#requires -Version 5.1
<#
.SYNOPSIS
    BuildGeneration 内核导入单入口（幂等守卫的唯一实现）。

.DESCRIPTION
    D-04：`if (-not (Get-Module -Name 'BuildGeneration')) { Import-Module … -Global … }` 曾逐文件复制 5 份
    （MsBuildRunner / PlanSnapshot / PlanRun / Build-Product / Generate-CsharpBakeManifest），
    任一处口径漂移都会造成「模块作用域实例顶掉全局实例」（D-08）⇒ 收敛为本函数。

    语义（结构事实）：
      · 已加载且 Path 同一 ⇒ 直接复用（不重复 Import-Module，禁 -Force 重载调用方实例）；
      · 未加载 / 路径不同 ⇒ 以 -Global 导入，保证调用方与内核同一实例；
      · 内核缺失 ⇒ throw（禁以本地实现顶替摘要/判据）。

    用法（调用方只允许两行，禁再写 Get-Module 条件）：
        . (Join-Path <内核目录> 'Bootstrap.ps1')
        Initialize-BuildGeneration -Path (Join-Path <内核目录> 'BuildGeneration.psm1')
#>

function Initialize-BuildGeneration {
    <#
    .SYNOPSIS
        幂等加载 BuildGeneration facade，返回已加载的模块实例。
    .PARAMETER Path
        BuildGeneration.psm1 的绝对/相对路径。
    #>
    param([Parameter(Mandatory = $true)][string]$Path)

    $full = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        throw "缺少来源判据内核：$full（摘要/判据不可复算，禁以本地实现顶替）"
    }

    $loaded = Get-Module -Name 'BuildGeneration'
    $samePath = ($null -ne $loaded -and -not [string]::IsNullOrWhiteSpace([string]$loaded.Path) -and
        [string]::Equals([IO.Path]::GetFullPath([string]$loaded.Path), $full, [System.StringComparison]::OrdinalIgnoreCase))

    # 关键：即便已加载，也要做一次幂等 -Global 导入（无 -Force ⇒ 不重载、不换实例）。
    # 原因：模块可能只存在于某个**嵌套**模块实例中（Get-Module 命中但调用方作用域不可见），
    # 跳过导入会让调用方在运行期报 CommandNotFound（实测：PlanSnapshot → Get-ProvenanceIndexedFileHashes）。
    Import-Module $full -Global -DisableNameChecking
    if ($samePath) { return $loaded }
    return (Get-Module -Name 'BuildGeneration')
}
