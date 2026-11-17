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

function Resolve-BuildNarrowSet {
    <#
    .SYNOPSIS
        把「受影响工程」投影到票据闭包内，并给出越界项。
    .PARAMETER Ordered
        票据闭包（仓库相对路径）；判定面 = 其绝对路径集合。
    .PARAMETER AffectedProjects
        受影响工程（绝对或仓库相对）；$null ⇒ 不收敛（返回 Narrow = $null）。
    .OUTPUTS
        { Narrow: HashSet[string] | $null; Outside: string[] }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Ordered = @(),
        [AllowNull()]$AffectedProjects = $null
    )

    if ($null -eq $AffectedProjects) {
        return [pscustomobject]@{ Narrow = $null; Outside = @() }
    }

    $root = ([IO.Path]::GetFullPath($RepoRoot)).TrimEnd('\')
    $closure = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($rel in @($Ordered)) {
        if ([string]::IsNullOrWhiteSpace([string]$rel)) { continue }
        [void]$closure.Add([IO.Path]::GetFullPath((Join-Path $root ([string]$rel))))
    }

    $narrow = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $outside = [System.Collections.Generic.List[string]]::new()
    foreach ($p in @($AffectedProjects)) {
        if ([string]::IsNullOrWhiteSpace([string]$p)) { continue }
        $abs = [IO.Path]::GetFullPath([string]$p)
        if ($closure.Contains($abs)) { [void]$narrow.Add($abs) }
        elseif (-not $outside.Contains($abs)) { $outside.Add($abs) }
    }

    return [pscustomobject]@{ Narrow = $narrow; Outside = @($outside | Select-Object -Unique) }
}

function Resolve-BuildScopeDecision {
    <#
    .SYNOPSIS
        作用域裁决（唯一调用点）：票据声明 × 陈旧目标 → ChangeScope（CompileSet / VerifySet / Gap / State）。
    .DESCRIPTION
        本件只做编排：图声明与作用域代数由内核件承载（路径注入），判定本体仍只有 Resolve-BuildChangeScope 一处。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$GraphPath,
        [Parameter(Mandatory = $true)][string]$GraphModulePath,
        [Parameter(Mandatory = $true)][string]$ScopeModulePath,
        [AllowEmptyCollection()][string[]]$DeclaredTargets = @(),
        [AllowEmptyCollection()][string[]]$StaleTargets = @()
    )

    Import-BuildKernelModule -Path $GraphModulePath
    Import-BuildKernelModule -Path $ScopeModulePath
    $graph = Import-BuildGraph -Path $GraphPath
    return (Resolve-BuildChangeScope -Graph $graph -DeclaredTargets $DeclaredTargets -StaleTargets $StaleTargets)
}

function Test-BuildScopeDecision {
    <#
    .SYNOPSIS
        作用域对象不变式校验（唯一消费入口；导入序由本件承担，调用方无需再导入内核件）。
    .OUTPUTS
        { Ok; Violations[] }
    #>
    param(
        [Parameter(Mandatory = $true)]$Scope,
        [Parameter(Mandatory = $true)][string]$ScopeModulePath
    )

    Import-BuildKernelModule -Path $ScopeModulePath
    return (Test-BuildChangeScope -Scope $Scope)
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
        # 收敛：调用方已按「引用名 → 工程」拓扑序排好（收敛面关闭 ProjectReference 传递）⇒ 不再遍历计划工程。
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

function Resolve-BuildPlanFixedPoint {
    <#
    .SYNOPSIS
        不动点（K_MAX）：对同一判据反复求值，直到指纹不再变化或达上限。
    .DESCRIPTION
        A9 判据的载体：同一输入必须得同一作用域（判据自洽）；两次求值指纹不同 ⇒ 判定不稳定
        （判据不可得，调用方按 scope-gap/判据不可得处理，禁以「某一轮通过」冒充收敛）。
        K_MAX 由声明面给出（禁隐式常量）。
    .PARAMETER Resolver
        判据重算（scriptblock；形参 -Previous / -Inputs；返回同一类型的作用域对象）。
    .PARAMETER Inputs
        Resolver 的输入快照（哈希表；由调用方一次性冻结，禁在循环内重读外部状态）。
    .OUTPUTS
        { Value; Iterations; Converged; KMax }
    #>
    param(
        [Parameter(Mandatory = $true)]$Initial,
        [Parameter(Mandatory = $true)][scriptblock]$Resolver,
        [Parameter(Mandatory = $true)][scriptblock]$Fingerprint,
        [hashtable]$Inputs = @{},
        [Parameter(Mandatory = $true)][int]$MaxIterations = 1
    )

    $value = $Initial
    $iterations = 0
    $converged = $false
    for ($i = 1; $i -le [Math]::Max(1, $MaxIterations); $i++) {
        $next = & $Resolver -Previous $value -Inputs $Inputs
        $iterations = $i
        $same = ([string](& $Fingerprint $value)) -eq ([string](& $Fingerprint $next))
        $value = $next
        if ($same) { $converged = $true; break }
    }

    return [pscustomobject]@{ Value = $value; Iterations = $iterations; Converged = $converged; KMax = $MaxIterations }
}

function Resolve-BuildRunScope {
    <#
    .SYNOPSIS
        作用域裁决单点（唯一实现）：票据声明 ∪（归属受影响 ∩ 闭包）→ { Compile; Gap; Skip }。
    .DESCRIPTION
        此前同一事实有四套拼装（启动门窄集 / 快照归属 / 计划收敛 / ChangeScope），载体各异
        ⇒ 同一次构建可能得出不同「该建什么」。本函数把集合代数收敛为一处：
          · Compile = （Ticket ∩ Closure）∪（Affected ∩ Closure）；Affected=$null ⇒ 只用 Ticket；
                      两者皆空 ⇒ 不收敛（Compile = Closure）
          · Gap     = （Ticket ∪ Affected）− Closure（可见化，不阻断）
          · Skip    = Closure − Compile
        本件零 IO、零领域词；输入为绝对路径集合，输出按 Closure 声明序（阶段图再按引用名拓扑排）。
    .OUTPUTS
        { Compile[]; Gap[]; GapTicket[]; GapAffected[]; Skip[]; Narrowed; Reason }  Reason ∈ { no-narrow, narrowed, empty }
        Gap = GapTicket ∪ GapAffected（计数用）；来源分组供日志分行（E-13）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$Closure = @(),
        [AllowEmptyCollection()][string[]]$TicketProjects = @(),
        [AllowNull()]$AffectedProjects = $null
    )

    $root = ([IO.Path]::GetFullPath($RepoRoot)).TrimEnd('\')
    $closureSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $closureList = [System.Collections.Generic.List[string]]::new()
    foreach ($p in @($Closure)) {
        if ([string]::IsNullOrWhiteSpace([string]$p)) { continue }
        $abs = [IO.Path]::GetFullPath((Join-Path $root ([string]$p)))
        if ($closureSet.Add($abs)) { $closureList.Add($abs) }
    }

    $gap = [System.Collections.Generic.List[string]]::new()
    # 越界来源分组（E-13）：票据越界 vs 变更越界语义不同（前者=票据声明越出闭包，后者=受影响面越出闭包），
    # 并集只作计数，日志必须分行 ⇒ 两个来源各持一个列表（禁把两种越界压成一条）。
    $gapTicket = [System.Collections.Generic.List[string]]::new()
    $gapAffected = [System.Collections.Generic.List[string]]::new()
    $fromTicket = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in @($TicketProjects)) {
        if ([string]::IsNullOrWhiteSpace([string]$p)) { continue }
        $abs = [IO.Path]::GetFullPath([string]$p)
        if ($closureSet.Contains($abs)) { [void]$fromTicket.Add($abs) }
        else {
            if (-not $gapTicket.Contains($abs)) { $gapTicket.Add($abs) }
            if (-not $gap.Contains($abs)) { $gap.Add($abs) }
        }
    }

    $fromAffected = $null
    if ($null -ne $AffectedProjects) {
        $fromAffected = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($p in @($AffectedProjects)) {
            if ([string]::IsNullOrWhiteSpace([string]$p)) { continue }
            $abs = [IO.Path]::GetFullPath([string]$p)
            if ($closureSet.Contains($abs)) { [void]$fromAffected.Add($abs) }
            else {
                if (-not $gapAffected.Contains($abs)) { $gapAffected.Add($abs) }
                if (-not $gap.Contains($abs)) { $gap.Add($abs) }
            }
        }
    }

    $compile = [System.Collections.Generic.List[string]]::new()
    $reason = 'no-narrow'
    if ($fromTicket.Count -gt 0 -or $null -ne $fromAffected) {
        foreach ($p in $closureList) {
            if ($fromTicket.Contains($p) -or ($null -ne $fromAffected -and $fromAffected.Contains($p))) { $compile.Add($p) }
        }
        $reason = if ($compile.Count -eq 0) { 'empty' } else { 'narrowed' }
    }
    else {
        foreach ($p in $closureList) { $compile.Add($p) }
    }

    $compileSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in $compile) { [void]$compileSet.Add($p) }
    $skip = @($closureList | Where-Object { -not $compileSet.Contains([string]$_) })

    return [pscustomobject]@{
        Compile     = @($compile.ToArray())
        Gap         = @($gap.ToArray())
        GapTicket   = @($gapTicket.ToArray())
        GapAffected = @($gapAffected.ToArray())
        Skip        = @($skip)
        Narrowed    = ($reason -eq 'narrowed')
        Reason      = $reason
    }
}

Export-ModuleMember -Function Resolve-BuildNarrowSet, Resolve-BuildScopeDecision, Test-BuildScopeDecision,
    Resolve-BuildRunScope, Build-BuildPhasePlan, Resolve-BuildPlanFixedPoint
