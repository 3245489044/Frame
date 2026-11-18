#requires -Version 5.1
<#
.SYNOPSIS
    影响代数（Impact Algebra）—— 「本次该编译什么 / 跳过什么 / 哪里不可判」的唯一判定实现。

.DESCRIPTION
    纯函数、零判定 IO（输入全部为结构事实）：票据目标 / 票据闭包 / 消费行 / 改动归属 / 引用索引。
    判定顺序（短路，禁并列）：
      1 消费行无法归属（无程序集映射或映射出闭包）⇒ Unknown 显式 + 域回退为闭包（禁静默丢弃）
      2 记录陈旧/缺失行 → 工程 ⇒ Affected（内容零改动也重建）
      3 内容改动 → 工程 ⇒ Affected
      4 Compile = (Ticket ∩ Closure) ∪ (Affected ∩ Closure)；其余 ⇒ Skip
      5 (Ticket ∪ Affected) − Closure ⇒ Gap（可见化，不阻断）
    消费方（启动门 / 计划探针 / 计划 run / 生效面断言）只投影本函数结果，禁自行拼集合。

    权威：«axioms:Strategy.SingleImplementation» / «axioms:AX.NoSilentOutlet»
    约束：本目录零领域词（守卫 Check-FrameDomainLeak）。
#>

$ErrorActionPreference = 'Stop'

function Get-BuildImpactAbsolutePath {
    <#
    .SYNOPSIS
        路径归一（相对 ⇒ 仓库根拼接；绝对 ⇒ 原样规范化）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [AllowEmptyString()][string]$Path = ''
    )

    if ([string]::IsNullOrWhiteSpace($Path)) { return '' }
    if ([IO.Path]::IsPathRooted($Path)) { return [IO.Path]::GetFullPath($Path) }
    return [IO.Path]::GetFullPath((Join-Path $RepoRoot $Path))
}

function Resolve-BuildImpactProjects {
    <#
    .SYNOPSIS
        消费行 → 工程（唯一归属实现）。
    .DESCRIPTION
        归属载体 = 快照登记的 assembly → project 映射。不可归属（无程序集名/映射缺失/映射出域）
        一律进 Unknown（显式）；禁再把「不在域内」的行静默跳过。
    .OUTPUTS
        { Projects[]; Unknown[] }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [AllowEmptyCollection()][object[]]$Rows = @(),
        [hashtable]$AssemblyToProject = @{},
        [AllowEmptyCollection()][string[]]$Domain = @()
    )

    $domainSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in @($Domain)) {
        $abs = Get-BuildImpactAbsolutePath -RepoRoot $RepoRoot -Path ([string]$p)
        if (-not [string]::IsNullOrWhiteSpace($abs)) { [void]$domainSet.Add($abs) }
    }

    $projects = [System.Collections.Generic.List[string]]::new()
    $unknown = [System.Collections.Generic.List[string]]::new()
    foreach ($row in @($Rows)) {
        if ($null -eq $row) { continue }
        $name = [string]$row.Name
        $scope = [string]$row.Scope
        $mapped = if ([string]::IsNullOrWhiteSpace($name)) { '' } else { [string]$AssemblyToProject[$name] }
        if ([string]::IsNullOrWhiteSpace($mapped)) {
            $label = if ([string]::IsNullOrWhiteSpace($name)) { $scope } else { $name }
            if (-not [string]::IsNullOrWhiteSpace($label) -and -not $unknown.Contains($label)) { $unknown.Add($label) }
            continue
        }
        $abs = Get-BuildImpactAbsolutePath -RepoRoot $RepoRoot -Path $mapped
        if ($domainSet.Count -gt 0 -and -not $domainSet.Contains($abs)) {
            if (-not $unknown.Contains($abs)) { $unknown.Add($abs) }
            continue
        }
        if (-not $projects.Contains($abs)) { $projects.Add($abs) }
    }

    return [pscustomobject]@{ Projects = @($projects); Unknown = @($unknown) }
}

function Resolve-BuildImpact {
    <#
    .SYNOPSIS
        影响判定（唯一实现）：票据 ∪ 归属受影响 → Compile / Skip / Gap / Unknown。
    .DESCRIPTION
        AffectedProjects = $null ⇒ 只按票据（无改动/记录判据）；
        非 $null（含空数组）⇒ 按「票据 ∪ 归属受影响」收敛。
        Unknown 非空 ⇒ 判据不可判：Compile = 闭包（显式回退，域 = 闭包而非票据入口）。
    .OUTPUTS
        { Compile[]; Skip[]; Affected[]; Unknown[]; Gap[]; GapTicket[]; GapAffected[]; Narrowed; Reason }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [AllowEmptyCollection()][string[]]$Closure = @(),
        [AllowEmptyCollection()][string[]]$TicketProjects = @(),
        [AllowNull()]$AffectedProjects = $null,
        [AllowEmptyCollection()][object[]]$ConsumerRows = @(),
        [hashtable]$AssemblyToProject = @{}
    )

    $root = ([IO.Path]::GetFullPath($RepoRoot)).TrimEnd('\')
    $closureSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $closureList = [System.Collections.Generic.List[string]]::new()
    foreach ($p in @($Closure)) {
        $abs = Get-BuildImpactAbsolutePath -RepoRoot $root -Path ([string]$p)
        if ([string]::IsNullOrWhiteSpace($abs)) { continue }
        if ($closureSet.Add($abs)) { $closureList.Add($abs) }
    }

    $attribution = Resolve-BuildImpactProjects -RepoRoot $root -Rows $ConsumerRows `
        -AssemblyToProject $AssemblyToProject -Domain @($closureList)

    $affected = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in @($attribution.Projects)) { [void]$affected.Add([string]$p) }
    if ($null -ne $AffectedProjects) {
        foreach ($p in @($AffectedProjects)) {
            $abs = Get-BuildImpactAbsolutePath -RepoRoot $root -Path ([string]$p)
            if (-not [string]::IsNullOrWhiteSpace($abs)) { [void]$affected.Add($abs) }
        }
    }

    $gap = [System.Collections.Generic.List[string]]::new()
    $gapTicket = [System.Collections.Generic.List[string]]::new()
    $gapAffected = [System.Collections.Generic.List[string]]::new()
    $fromTicket = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in @($TicketProjects)) {
        $abs = Get-BuildImpactAbsolutePath -RepoRoot $root -Path ([string]$p)
        if ([string]::IsNullOrWhiteSpace($abs)) { continue }
        if ($closureSet.Contains($abs)) { [void]$fromTicket.Add($abs) }
        else {
            if (-not $gapTicket.Contains($abs)) { $gapTicket.Add($abs) }
            if (-not $gap.Contains($abs)) { $gap.Add($abs) }
        }
    }

    $fromAffected = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in @($affected)) {
        if ($closureSet.Contains([string]$p)) { [void]$fromAffected.Add([string]$p) }
        else {
            if (-not $gapAffected.Contains([string]$p)) { $gapAffected.Add([string]$p) }
            if (-not $gap.Contains([string]$p)) { $gap.Add([string]$p) }
        }
    }

    $unknown = @($attribution.Unknown)
    $compile = [System.Collections.Generic.List[string]]::new()
    $reason = 'no-narrow'
    if ($unknown.Count -gt 0) {
        # ⊥ 可见化：归属不可判 ⇒ 回退域 = 闭包（不是票据入口），并显式记 Unknown。
        foreach ($p in $closureList) { $compile.Add($p) }
        $reason = 'unknown-domain'
    }
    elseif ($null -ne $AffectedProjects -or $fromTicket.Count -gt 0) {
        foreach ($p in $closureList) {
            if ($fromTicket.Contains($p) -or $fromAffected.Contains($p)) { $compile.Add($p) }
        }
        $reason = if ($compile.Count -eq 0) { 'empty' } else { 'narrowed' }
    }
    else {
        foreach ($p in $closureList) { $compile.Add($p) }
    }

    $compileSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in $compile) { [void]$compileSet.Add([string]$p) }
    $skip = @($closureList | Where-Object { -not $compileSet.Contains([string]$_) })

    return [pscustomobject]@{
        Compile     = @($compile.ToArray())
        Skip        = @($skip)
        Affected    = @($affected)
        Unknown     = @($unknown)
        Gap         = @($gap.ToArray())
        GapTicket   = @($gapTicket.ToArray())
        GapAffected = @($gapAffected.ToArray())
        Narrowed    = ($reason -eq 'narrowed')
        Reason      = $reason
    }
}

function Test-BuildReferenceClosed {
    <#
    .SYNOPSIS
        引用闭合谓词（纯函数）：收敛面内每个工程在闭包内的引用目标也必须落在收敛面内。
    .DESCRIPTION
        关闭 ProjectReference 传递的前提是收敛集合自身在引用上闭合；本谓词即该前提的判据。
        引用载体 = 快照登记的 refs（程序集名）→ 工程；闭包外引用不参与（本就不该建）。
    .OUTPUTS
        { Closed; Open[] }  Open 项形如 `<project> → <refAssembly>`
    #>
    param(
        [AllowEmptyCollection()][string[]]$Narrow = @(),
        [AllowEmptyCollection()][string[]]$Closure = @(),
        [hashtable]$AssemblyToProject = @{},
        [hashtable]$ProjectRefs = @{}
    )

    $narrowSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in @($Narrow)) { if (-not [string]::IsNullOrWhiteSpace([string]$p)) { [void]$narrowSet.Add([IO.Path]::GetFullPath([string]$p)) } }
    $closureSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in @($Closure)) { if (-not [string]::IsNullOrWhiteSpace([string]$p)) { [void]$closureSet.Add([IO.Path]::GetFullPath([string]$p)) } }

    $open = [System.Collections.Generic.List[string]]::new()
    foreach ($p in @($narrowSet)) {
        foreach ($ref in @($ProjectRefs[$p])) {
            $dep = [string]$AssemblyToProject[[string]$ref]
            if ([string]::IsNullOrWhiteSpace($dep)) { continue }
            $depAbs = [IO.Path]::GetFullPath($dep)
            if (-not $closureSet.Contains($depAbs)) { continue }
            if ($narrowSet.Contains($depAbs)) { continue }
            $open.Add(('{0} → {1}' -f $p, $ref))
        }
    }

    return [pscustomobject]@{ Closed = ($open.Count -eq 0); Open = @($open) }
}

function Get-BuildReasonCode {
    <#
    .SYNOPSIS
        受控 reason 码（单源 = BuildReason.psd1；禁调用方各拼字面量）。
    #>
    param([Parameter(Mandatory = $true)][string]$Name)

    if ($null -eq $script:BuildReasonCodes) {
        $path = Join-Path $PSScriptRoot 'BuildReason.psd1'
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw ("reason 词表缺失：{0}（判据不可判）" -f $path)
        }
        $doc = Import-PowerShellDataFile -LiteralPath $path
        $script:BuildReasonCodes = $doc.Codes
    }
    if (-not $script:BuildReasonCodes.ContainsKey($Name)) {
        throw ("未声明的 reason 名：{0}（词表 = BuildReason.psd1）" -f $Name)
    }
    return [string]$script:BuildReasonCodes[$Name]
}

function New-BuildReasonText {
    <#
    .SYNOPSIS
        reason 文本投影（`<code>:<detail>`；detail 可空）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [AllowEmptyString()][string]$Detail = ''
    )

    $code = Get-BuildReasonCode -Name $Name
    if ([string]::IsNullOrWhiteSpace($Detail)) { return $code }
    return ('{0}:{1}' -f $code, $Detail)
}

Export-ModuleMember -Function Resolve-BuildImpact, Resolve-BuildImpactProjects, Test-BuildReferenceClosed,
    Get-BuildImpactAbsolutePath, Get-BuildReasonCode, New-BuildReasonText
