#requires -Version 5.1
<#
.SYNOPSIS
    作用域代数（Scope Algebra）—— 「该建什么」的唯一裁决对象与闭包不动点。

.DESCRIPTION
    ChangeScope = { CompileSet; VerifySet; SkipSet(reason); DeclaredConsumers; State; Gap }
      CompileSet   直接受影响且可建的目标（改动 ∪ 消费记录陈旧 ∪ 缺记录）∩ 票据声明
      VerifySet    闭包下游 ∩ 声明 − CompileSet（只验证，不再重复编译）
      SkipSet      声明集余项，逐条带 reason ∈ {same-source-generation, not-in-ticket, provable-fresh}
      State        ok | scope-gap（不可建的目标 = 独立终止态，不是 build failed）

    载体 = 结构事实（图声明 + 变更集/陈旧集 + 票据目标集）；本件零领域词。
    依赖：图闭包算子（Get-BuildGraphClosure 等）单源 = GraphModel.psm1。导入必须 `-Global`：
    模块作用域的普通导入会生成**嵌套实例**，把调用方已导入的全局 GraphModel 顶掉
    （调用方的 Import-BuildGraph 随即 CommandNotFound ⇒ 判据不可得）。
#>

# 依赖图算子：`-Global` 保证调用方与自身看到同一实例（禁嵌套；顺序无关）。
Import-Module (Join-Path $PSScriptRoot 'GraphModel.psm1') -Force -Global -DisableNameChecking

function New-BuildChangeScope {
    <#
    .SYNOPSIS
        构造作用域对象（唯一形态；调用方禁自拼同名字段表）。
    #>
    param(
        [AllowEmptyCollection()][string[]]$CompileSet = @(),
        [AllowEmptyCollection()][string[]]$VerifySet = @(),
        [AllowEmptyCollection()]$SkipSet = @(),
        [AllowEmptyCollection()][string[]]$DeclaredConsumers = @(),
        [ValidateSet('ok', 'scope-gap')][string]$State = 'ok',
        [AllowEmptyCollection()][string[]]$Gap = @(),
        [string]$Reason = ''
    )

    return [pscustomobject]@{
        CompileSet        = @($CompileSet | Sort-Object -Unique)
        VerifySet         = @($VerifySet | Sort-Object -Unique)
        SkipSet           = @($SkipSet)
        DeclaredConsumers = @($DeclaredConsumers | Sort-Object -Unique)
        State             = $State
        Gap               = @($Gap | Sort-Object -Unique)
        Reason            = $Reason
    }
}

function Test-BuildChangeScope {
    <#
    .SYNOPSIS
        作用域不变式（结构事实；门禁与负对照共用）。
    .OUTPUTS
        { Ok; Violations[] }
    #>
    param([Parameter(Mandatory = $true)]$Scope)

    $violations = [System.Collections.Generic.List[string]]::new()
    if ($null -eq $Scope) {
        $violations.Add('作用域对象为空')
        return [pscustomobject]@{ Ok = $false; Violations = @($violations) }
    }
    $compile = @($Scope.CompileSet)
    $verify = @($Scope.VerifySet)
    foreach ($c in $compile) {
        if ($verify -contains $c) { $violations.Add(('C∩V ≠ ∅：{0}' -f $c)) }
    }
    $skip = @($Scope.SkipSet)
    foreach ($s in $skip) {
        if ($null -eq $s.reason -or @('same-source-generation', 'not-in-ticket', 'provable-fresh') -notcontains [string]$s.reason) {
            $violations.Add(('SkipSet 缺合法 reason：{0}' -f $s.id))
        }
    }
    if ($Scope.State -eq 'scope-gap' -and @($Scope.Gap).Count -eq 0) {
        $violations.Add('State=scope-gap 但 Gap 为空（终止态无标的）')
    }
    return [pscustomobject]@{ Ok = ($violations.Count -eq 0); Violations = @($violations) }
}

function Resolve-BuildChangeScope {
    <#
    .SYNOPSIS
        作用域裁决（纯函数）：变更集/陈旧集 + 票据声明 → ChangeScope。
    .PARAMETER DeclaredTargets
        票据声明目标（launch profile 或计划闭包）；空 = 全图。
    .PARAMETER ChangedTargets
        本次内容改动直接归属的目标。
    .PARAMETER StaleTargets
        消费记录陈旧（跨代）的目标。
    .PARAMETER UnrecordedTargets
        消费记录缺失（⊥）的目标。
    .PARAMETER ProvablyFreshTargets
        已证同代（记录 Fresh 且内容未变）的目标。
    #>
    param(
        [Parameter(Mandatory = $true)]$Graph,
        [AllowEmptyCollection()][string[]]$DeclaredTargets = @(),
        [AllowEmptyCollection()][string[]]$ChangedTargets = @(),
        [AllowEmptyCollection()][string[]]$StaleTargets = @(),
        [AllowEmptyCollection()][string[]]$UnrecordedTargets = @(),
        [AllowEmptyCollection()][string[]]$ProvablyFreshTargets = @(),
        [int]$MaxRounds = 2
    )

    $all = @($Graph.targets.Keys)
    $declared = if (@($DeclaredTargets).Count -gt 0) { @($DeclaredTargets | Where-Object { $all -contains $_ } | Sort-Object -Unique) } else { @($all) }
    $declaredSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($d in $declared) { [void]$declaredSet.Add([string]$d) }

    $direct = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($group in @($ChangedTargets, $StaleTargets, $UnrecordedTargets)) {
        foreach ($t in @($group)) {
            if ([string]::IsNullOrWhiteSpace($t) -or $all -notcontains $t) { continue }
            [void]$direct.Add([string]$t)
        }
    }

    $gap = @($direct | Where-Object { -not $declaredSet.Contains([string]$_) } | Sort-Object -Unique)
    $fresh = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($t in @($ProvablyFreshTargets)) { if (-not [string]::IsNullOrWhiteSpace($t)) { [void]$fresh.Add([string]$t) } }

    $compile = @($direct | Where-Object { $declaredSet.Contains([string]$_) -and -not $fresh.Contains([string]$_) } | Sort-Object -Unique)
    $compileSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($t in $compile) { [void]$compileSet.Add([string]$t) }

    # 闭包下游只作验证面：已在 CompileSet 的不重复列（禁同一工程编译两次）。
    $closure = @(Get-BuildGraphClosure -Graph $Graph -Targets $compile -Direction 'Consumers')
    $verify = @($closure | Where-Object { $declaredSet.Contains([string]$_) -and -not $compileSet.Contains([string]$_) } | Sort-Object -Unique)

    $skip = [System.Collections.Generic.List[object]]::new()
    foreach ($t in $declared) {
        if ($compileSet.Contains([string]$t)) { continue }
        if ($verify -contains [string]$t) { continue }
        $reason = if ($fresh.Contains([string]$t)) { 'provable-fresh' }
                  elseif ($direct.Contains([string]$t)) { 'same-source-generation' }
                  else { 'not-in-ticket' }
        $skip.Add([pscustomobject]@{ id = [string]$t; reason = $reason })
    }

    $state = if ($gap.Count -gt 0) { 'scope-gap' } else { 'ok' }
    $reason = if ($gap.Count -gt 0) { ('scope-gap:{0}' -f ($gap -join ',')) } else { 'resolved' }

    $scope = New-BuildChangeScope -CompileSet $compile -VerifySet $verify -SkipSet @($skip) `
        -DeclaredConsumers $verify -State $state -Gap $gap -Reason $reason
    return $scope
}

function Test-BuildScopeConverged {
    <#
    .SYNOPSIS
        不动点判定：Stale ∩ Declared = ∅ ⇒ 收敛；否则返回剩余目标（≤ MaxRounds 轮后仍非空 ⇒ scope-gap）。
    .OUTPUTS
        { Converged; Remaining[]; Rounds }
    #>
    param(
        [Parameter(Mandatory = $true)]$Graph,
        [AllowEmptyCollection()][string[]]$DeclaredTargets = @(),
        [AllowEmptyCollection()][string[]]$StaleTargets = @(),
        [AllowEmptyCollection()][string[]]$BuiltTargets = @(),
        [int]$MaxRounds = 2
    )

    $all = @($Graph.targets.Keys)
    $declared = if (@($DeclaredTargets).Count -gt 0) { @($DeclaredTargets) } else { @($all) }
    $remaining = @($StaleTargets | Where-Object { $_ -and $all -contains $_ -and $declared -contains $_ -and @($BuiltTargets) -notcontains $_ } |
        Sort-Object -Unique)
    return [pscustomobject]@{
        Converged = ($remaining.Count -eq 0)
        Remaining = @($remaining)
        Rounds    = [int]$MaxRounds
    }
}

function Resolve-BuildScopeTarget {
    <#
    .SYNOPSIS
        消费域 Scope → BuildTarget 的**唯一映射**；未登记 ⇒ 恒等（保留历史行为，不丢目标）。
    #>
    param(
        [Parameter(Mandatory = $true)]$ScopeToTarget,
        [Parameter(Mandatory = $true)][string]$Scope
    )

    $target = [string]$ScopeToTarget[$Scope]
    if ([string]::IsNullOrWhiteSpace($target)) { return [string]$Scope }
    return $target
}

function ConvertTo-BuildScopeTargets {
    <#
    .SYNOPSIS
        消费行（含 Scope）→ 去重目标集：启动门与计划层共用**唯一实现**（禁各自内联三元）。
    #>
    param(
        [Parameter(Mandatory = $true)]$ScopeToTarget,
        [AllowEmptyCollection()][object[]]$Rows = @()
    )

    $targets = [System.Collections.Generic.List[string]]::new()
    foreach ($row in @($Rows)) {
        if ($null -eq $row) { continue }
        $scope = [string]$row.Scope
        if ([string]::IsNullOrWhiteSpace($scope)) { continue }
        $target = Resolve-BuildScopeTarget -ScopeToTarget $ScopeToTarget -Scope $scope
        if (-not $targets.Contains($target)) { $targets.Add($target) }
    }

    return @($targets | Sort-Object -Unique)
}

function Invoke-BuildScopeSelfTest {
    <#
    .SYNOPSIS
        作用域代数自证（N3-1/N3-2/N3-4/N3-5 的纯函数版本）。
    #>
    $cases = [System.Collections.Generic.List[object]]::new()
    function Add-Case([string]$Id, [bool]$Ok, [string]$Note) { $cases.Add([pscustomobject]@{ Id = $Id; Ok = $Ok; Note = $Note }) }

    $graph = @{
        targets = @{
            'a' = @{ order = 100; consumers = @('b') }
            'b' = @{ order = 200; consumers = @('c') }
            'c' = @{ order = 300; consumers = @() }
        }
        profiles = @{ launch = @{ targets = @('a', 'b', 'c') } }
    }

    # N3-2：改 1 个叶子 ⇒ CompileSet 远小于闭包；VerifySet ⊆ 下游。
    $s1 = Resolve-BuildChangeScope -Graph $graph -DeclaredTargets @('a', 'b', 'c') -ChangedTargets @('a')
    Add-Case 'N3-2-compile-set-narrow' ([bool](@($s1.CompileSet).Count -eq 1 -and @($s1.VerifySet).Count -eq 2)) ("compile={0} verify={1}" -f (@($s1.CompileSet) -join ','), (@($s1.VerifySet) -join ','))

    # N3-1：票据切换不改变声明分母；SkipSet 有可读 reason。
    $s2 = Resolve-BuildChangeScope -Graph $graph -DeclaredTargets @('a', 'b', 'c') -ChangedTargets @('b')
    Add-Case 'N3-1-declared-stable' ([bool](@($s2.SkipSet).Count -ge 1 -and @($s2.SkipSet | Where-Object { $_.reason -eq 'not-in-ticket' }).Count -ge 1)) ("skip={0}" -f (@($s2.SkipSet | ForEach-Object { $_.id + ':' + $_.reason }) -join ','))

    # N3-4：不可建（不在声明）⇒ scope-gap + 目标名。
    $s3 = Resolve-BuildChangeScope -Graph $graph -DeclaredTargets @('a') -StaleTargets @('c')
    Add-Case 'N3-4-scope-gap' ([bool]($s3.State -eq 'scope-gap' -and @($s3.Gap) -contains 'c')) ("state={0} gap={1}" -f $s3.State, (@($s3.Gap) -join ','))

    # N3-5：零改动 + 记录陈旧 ⇒ 只建陈旧目标。
    $s4 = Resolve-BuildChangeScope -Graph $graph -DeclaredTargets @('a', 'b', 'c') -StaleTargets @('b')
    Add-Case 'N3-5-stale-only' ([bool]($s4.State -eq 'ok' -and @($s4.CompileSet).Count -eq 1 -and @($s4.CompileSet) -contains 'b')) ("compile={0}" -f (@($s4.CompileSet) -join ','))

    # 不变式：Compile ∩ Verify = ∅；Skip reason 合法。
    # 映射唯一性：登记项取映射值，未登记项恒等（禁第二套内联三元）。
    $map = @{ 'domain.a' = 'a'; 'domain.b' = 'b' }
    $rows = @([pscustomobject]@{ Scope = 'domain.a' }, [pscustomobject]@{ Scope = 'domain.unknown' })
    $mapped = @(ConvertTo-BuildScopeTargets -ScopeToTarget $map -Rows $rows)
    Add-Case 'SCOPE-target-map' ([bool]($mapped -contains 'a' -and $mapped -contains 'domain.unknown')) ("targets={0}" -f ($mapped -join ','))

    $inv = Test-BuildChangeScope -Scope $s1
    Add-Case 'SCOPE-invariants' ([bool]$inv.Ok) (@($inv.Violations) -join '; ')

    # 不动点：仍有未建陈旧 ⇒ 未收敛。
    $fp = Test-BuildScopeConverged -Graph $graph -DeclaredTargets @('a', 'b', 'c') -StaleTargets @('a', 'b') -BuiltTargets @('a')
    Add-Case 'FIXPOINT-remaining' ([bool](-not $fp.Converged -and @($fp.Remaining) -contains 'b')) ("remaining={0}" -f (@($fp.Remaining) -join ','))

    $failed = @($cases | Where-Object { -not $_.Ok })
    return [pscustomobject]@{ Passed = ($failed.Count -eq 0); Failed = $failed.Count; Cases = @($cases) }
}

Export-ModuleMember -Function New-BuildChangeScope, Test-BuildChangeScope, Resolve-BuildChangeScope,
    Resolve-BuildScopeTarget, ConvertTo-BuildScopeTargets,
    Test-BuildScopeConverged, Invoke-BuildScopeSelfTest
