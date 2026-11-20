#requires -Version 5.1
<#
.SYNOPSIS
    计划执行（Plan Executor）—— 收敛集合解析（纯函数；无 IO 副作用、无退出码裁决）。

.DESCRIPTION
    B4：把「改动归属 → 票据闭包内可建集合」从 Invoke-BuildPlan.ps1 的内联段落提出。
    裁决（判据不可得 / 归属为空）留在调用方（那里持有 planId 与输出通道），本件只给结构事实。
    本件零领域词（守卫 Check-FrameDomainLeak）。
#>

# 阶段名受控词表（E-09）：阶段图只产出这些名字；新增阶段先改本表（禁只加代码）。
$script:BuildPhaseNames = @('product', 'plan')

# 影响代数（唯一判定实现）：-Global 保证调用方与本件同一实例（D-08）。
Import-Module (Join-Path $PSScriptRoot 'BuildImpact.psm1') -Force -Global -DisableNameChecking

# 内核件导入缓存（R-05）：同一路径不重复 Import-Module -Force（不动点每次重算不再重导）。
$script:ImportedKernelPaths = @{}

function Import-BuildKernelModule {
    <#
    .SYNOPSIS
        内核件导入（唯一入口）：-Global 保证调用方与内核同一实例（D-08）；同路径只导一次。
    #>
    param([Parameter(Mandatory = $true)][string]$Path)

    $full = [IO.Path]::GetFullPath($Path)
    if ($script:ImportedKernelPaths.ContainsKey($full)) { return }
    Import-Module $full -Force -Global -DisableNameChecking
    $script:ImportedKernelPaths[$full] = $true
}

function Build-BuildPhasePlan {
    <#
    .SYNOPSIS
        阶段图（纯函数；零 IO）：票据种类 + 收敛面 → Phases[]。
    .DESCRIPTION
        顺序 = 声明序（上游 role=upstream 在前）；**禁按拓扑序重排** —— 拓扑序只含 ProjectReference 边，
        消费方对权威域是二进制引用（HintPath），重排会把消费方排到前置之前（撞 BAKE001）。
        收敛面下先后由调用方注入的 -Order（引用名 → 工程）保证。
    .PARAMETER PresortedTargets
        收敛面已排序结果（调用方用「引用名 → 工程」拓扑序算好；非空 ⇒ 直接作为目标集，不再重排）。
    .OUTPUTS
        { Phases: @(...); Empty: bool }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Kind,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Ordered = @(),
        [AllowEmptyCollection()]$PlanProjects = @(),
        [AllowNull()][string[]]$PresortedTargets = $null
    )

    $absoluteOf = {
        param($p)
        if ([IO.Path]::IsPathRooted([string]$p.Path)) { [IO.Path]::GetFullPath([string]$p.Path) }
        else { [IO.Path]::GetFullPath((Join-Path $RepoRoot ([string]$p.Path))) }
    }

    $phases = @()
    $isLaunch = [string]::Equals($Kind, 'launch', [StringComparison]::OrdinalIgnoreCase)
    if ($null -ne $PresortedTargets) {
        # 收敛：调用方已按「引用名 → 工程」拓扑序排好（收敛面按引用闭合判定决定是否关闭传递）⇒ 不再遍历计划工程。
        $targets = @($PresortedTargets)
        if ($targets.Count -eq 0) { return [pscustomobject]@{ Phases = @(); Empty = $true } }
    }
    elseif ($isLaunch) {
        $prerequisiteTargets = @($PlanProjects |
            Where-Object { [string]$_.Role -eq 'upstream' } |
            ForEach-Object { & $absoluteOf $_ })
        $productTargets = @($PlanProjects |
            Where-Object { [string]$_.Role -ne 'upstream' } |
            ForEach-Object { & $absoluteOf $_ })
        $targets = @(@($prerequisiteTargets) + @($productTargets))
    }
    else {
        $targets = @($Ordered | ForEach-Object { Join-Path $RepoRoot ([string]$_) })
    }

    if ($isLaunch) {
        # 单一阶段、按声明序串行（二进制 HintPath 边不成 MSBuild 边；拆阶段或并行会撞跨代断言）。
        $phases += @{ Name = 'product'; Targets = $targets; Parallel = $false }
    }
    else {
        $phases += @{ Name = 'plan'; Targets = $targets; Parallel = $true }
    }

    foreach ($ph in $phases) {
        if ($script:BuildPhaseNames -notcontains [string]$ph.Name) {
            throw ("未声明的阶段名：{0}（受控词表 = {1}）" -f $ph.Name, ($script:BuildPhaseNames -join '|'))
        }
    }

    return [pscustomobject]@{ Phases = @($phases); Empty = $false }
}

function Resolve-BuildRunScope {
    <#
    .SYNOPSIS
        作用域裁决单点（导出形态）：投影 Resolve-BuildImpact（唯一判定实现）。
    .DESCRIPTION
        此前同一事实有四套拼装（启动门窄集 / 快照归属 / 计划收敛 / ChangeScope），载体各异
        ⇒ 同一次构建可能得出不同「该建什么」。判定本体已收口到 BuildImpact.psm1；本函数只注入仓库根，
        禁在此重写集合代数。
    .OUTPUTS
        { Compile[]; Gap[]; GapTicket[]; GapAffected[]; Skip[]; Narrowed; Reason }
        Reason ∈ { no-narrow, narrowed, empty, unknown-domain }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Closure = @(),
        [AllowEmptyCollection()][string[]]$TicketProjects = @(),
        [AllowNull()]$AffectedProjects = $null
    )

    Import-BuildKernelModule -Path (Join-Path $PSScriptRoot 'BuildImpact.psm1')
    $impact = Resolve-BuildImpact -RepoRoot $RepoRoot -Closure @($Closure) -TicketProjects @($TicketProjects) `
        -AffectedProjects $AffectedProjects
    return [pscustomobject]@{
        Compile     = @($impact.Compile)
        Gap         = @($impact.Gap)
        GapTicket   = @($impact.GapTicket)
        GapAffected = @($impact.GapAffected)
        Skip        = @($impact.Skip)
        Narrowed    = [bool]$impact.Narrowed
        Undecidable = [bool]$impact.Undecidable
        Reason      = [string]$impact.Reason
    }
}

Export-ModuleMember -Function Resolve-BuildRunScope, Build-BuildPhasePlan
