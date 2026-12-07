#requires -Version 7.0
<#
.SYNOPSIS
    构建图模型（Graph Model）—— 唯一图声明的装载 / 消费边 / 闭包 / 结构校验。

.DESCRIPTION
    声明面 = Projects\BuildFramework\Graph\build-graph.psd1（唯一手写处）。
    props 是生成物，不在此解析（BuildTargetMap.props / ProvenanceSets.props 由生成器产出）。
    本件零领域词（守卫 Check-FrameDomainLeak）。
#>

Import-Module (Join-Path $PSScriptRoot '..\..\..\..\..\Projects\BuildFramework\BuildFact\GraphStore.psm1') -DisableNameChecking

function Import-BuildGraph {
    <#
    .SYNOPSIS
        装载唯一图声明（schema 不符 ⇒ 抛错，禁猜）。
    #>
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw ("构建图声明缺失：{0}" -f $Path) }
    $graph = Import-PowerShellDataFile -LiteralPath $Path
    if ($null -eq $graph -or [string]$graph.schema -ne 'build-graph-v1') {
        throw ("构建图 schema 不符（期望 build-graph-v1）：{0}" -f $Path)
    }
    return $graph
}

function Get-BuildConsumerOf {
    <#
    .SYNOPSIS
        反向消费边：谁消费 target。
    #>
    param(
        [Parameter(Mandatory = $true)]$Graph,
        [Parameter(Mandatory = $true)][string]$Target
    )

    $ids = [System.Collections.Generic.List[string]]::new()
    foreach ($id in @($Graph.targets.Keys)) {
        if (@($Graph.targets[$id].consumers) -contains $Target) { $ids.Add([string]$id) }
    }
    return @($ids | Sort-Object)
}

function Get-BuildGraphClosure {
    <#
    .SYNOPSIS
        闭包：从种子（目标 ∪ profile）沿消费边传递展开，按 order 输出。
    .PARAMETER Direction
        Consumers = 下游（谁消费我）；Upstream = 上游（我消费谁，按反向边）。
    #>
    param(
        [Parameter(Mandatory = $true)]$Graph,
        [AllowEmptyCollection()][string[]]$Targets = @(),
        [AllowEmptyCollection()][string[]]$Profiles = @(),
        [ValidateSet('Consumers', 'Upstream')][string]$Direction = 'Consumers'
    )

    $seed = [System.Collections.Generic.List[string]]::new()
    foreach ($t in @($Targets)) {
        if (-not [string]::IsNullOrWhiteSpace($t) -and $Graph.targets.ContainsKey($t)) { $seed.Add([string]$t) }
    }
    foreach ($p in @($Profiles)) {
        if ([string]::IsNullOrWhiteSpace($p) -or -not $Graph.profiles.ContainsKey($p)) { continue }
        foreach ($t in @($Graph.profiles[$p].targets)) { if ($Graph.targets.ContainsKey($t)) { $seed.Add([string]$t) } }
    }

    $neighbors = {
        param([string]$id)
        $next = if ($Direction -eq 'Consumers') { @($Graph.targets[$id].consumers) } else { @(Get-BuildConsumerOf -Graph $Graph -Target $id) }
        foreach ($n in @($next)) {
            if (-not [string]::IsNullOrWhiteSpace([string]$n) -and $Graph.targets.ContainsKey([string]$n)) { [string]$n }
        }
    }.GetNewClosure()
    $walk = Invoke-BuildGraphTraversal -Start @($seed) -GetNeighbors $neighbors
    $visited = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($id in @($walk.nodes)) { [void]$visited.Add([string]$id) }

    $ordered = @($visited | ForEach-Object { [pscustomobject]@{ Id = $_; Order = [int]$Graph.targets[$_].order } } |
        Sort-Object -Property Order, Id)
    return @($ordered | ForEach-Object { $_.Id })
}

function Get-BuildFace {
    <#
    .SYNOPSIS
        装载面声明（faces[id]）；未声明 ⇒ $null（调用方按 ⊥ 处理，禁猜）。
    #>
    param(
        [Parameter(Mandatory = $true)]$Graph,
        [Parameter(Mandatory = $true)][string]$Id
    )

    if ($null -eq $Graph.faces -or -not $Graph.faces.ContainsKey($Id)) { return $null }
    return $Graph.faces[$Id]
}

function Test-BuildGraphIntegrity {
    <#
    .SYNOPSIS
        图结构校验（判据本体；门禁与负对照共用同一谓词）。
    .OUTPUTS
        { Ok; Violations[] }
    #>
    param([Parameter(Mandatory = $true)]$Graph)

    $violations = [System.Collections.Generic.List[string]]::new()

    if ($null -eq $Graph -or [string]$Graph.schema -ne 'build-graph-v1') {
        $violations.Add('G1 schema ≠ build-graph-v1')
        return [pscustomobject]@{ Ok = $false; Violations = @($violations) }
    }
    if ($null -eq $Graph.targets -or @($Graph.targets.Keys).Count -eq 0) {
        $violations.Add('G1 targets 为空（判据无标的）')
        return [pscustomobject]@{ Ok = $false; Violations = @($violations) }
    }

    $targetIds = @($Graph.targets.Keys)
    foreach ($id in $targetIds) {
        $t = $Graph.targets[$id]
        if ([string]::IsNullOrWhiteSpace([string]$t.path)) { $violations.Add(('G3 目标 {0} 缺 path' -f $id)) }
        foreach ($c in @($t.consumers)) {
            if ([string]::IsNullOrWhiteSpace($c)) { continue }
            if ($targetIds -notcontains [string]$c) { $violations.Add(('G3 消费边悬空：{0} → {1}' -f $id, $c)) }
        }
    }

    foreach ($p in @($Graph.profiles.Keys)) {
        foreach ($t in @($Graph.profiles[$p].targets)) {
            if ($targetIds -notcontains [string]$t) { $violations.Add(('G3 profile {0} 引用未登记目标：{1}' -f $p, $t)) }
        }
    }

    if ($null -ne $Graph.plugins) {
        foreach ($id in @($Graph.plugins.Keys)) {
            $bt = [string]$Graph.plugins[$id].buildTarget
            if (-not [string]::IsNullOrWhiteSpace($bt) -and $targetIds -notcontains $bt) {
                $violations.Add(('G3 插件 {0} 的 buildTarget 未登记：{1}' -f $id, $bt))
            }
        }
    }

    # 来源域禁手写：域 = 工程实际 TargetPath 目录，角色/上游由引用边派生
    # （唯一实现 = Graph\ProvenanceScopes.psm1）。声明面出现 provenance 块 ⇒ 第二真值（ANTI-DUAL-PATH）。
    if ($null -ne $Graph.provenance) {
        $violations.Add('G7 声明面含 provenance 块（来源域必须派生，禁手写注册表）')
    }

    if ($null -ne $Graph.faces) {
        foreach ($id in @($Graph.faces.Keys)) {
            if ([string]::IsNullOrWhiteSpace([string]$Graph.faces[$id].faceRoot)) { $violations.Add(('G3 装载面 {0} 缺 faceRoot' -f $id)) }
        }
    }

    $launchDeclarations = @($Graph.profiles.Keys | Where-Object { $_ -eq 'launch' }).Count
    if ($launchDeclarations -ne 1) { $violations.Add(('G4 launch profile 声明点 = {0}（期望 1）' -f $launchDeclarations)) }

    return [pscustomobject]@{ Ok = ($violations.Count -eq 0); Violations = @($violations) }
}

Export-ModuleMember -Function Import-BuildGraph, Get-BuildConsumerOf, Get-BuildGraphClosure, Get-BuildFace, Test-BuildGraphIntegrity
