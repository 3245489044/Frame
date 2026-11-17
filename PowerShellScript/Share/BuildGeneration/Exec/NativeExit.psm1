#requires -Version 5.1
<#
.SYNOPSIS
    原生调用退出码归一（唯一实现）—— `$LASTEXITCODE` 的空值语义只在此声明。

.DESCRIPTION
    D-07：`if ($null -eq $LASTEXITCODE) { 2 }` 曾在 4 处各自内联（MsBuildRunner / PlanRun / Build-Effective / Invoke-LaunchEntry），
    同一事实多份写法 ⇒ 收敛为一处：
      · 原生调用未执行或不可得（$LASTEXITCODE 为 $null）⇒ 取显式 Fallback（默认 2 = 前置/判据不可得，fail-closed）；
      · 其余 ⇒ 取 $LASTEXITCODE 整数值。
    调用方禁各自写同形条件；Fallback 差异（如启动面 0）必须由调用方显式声明，不得隐式。

    纪律：本件零领域词（守卫 Check-FrameDomainLeak）；不判定、不写账本、不 exit。
#>

function Get-BuildNativeExitCode {
    <#
    .SYNOPSIS
        读取 $LASTEXITCODE（空值 ⇒ Fallback）。
    .PARAMETER Fallback
        $LASTEXITCODE 为空时的归一值（默认 2）。
    #>
    param([int]$Fallback = 2)

    if ($null -eq $LASTEXITCODE) { return $Fallback }
    return [int]$LASTEXITCODE
}

Export-ModuleMember -Function Get-BuildNativeExitCode
