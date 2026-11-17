<#
.SYNOPSIS
    测试结果账本（通用）：读 / 写 / upsert / 复用判据 / 孤儿清理 / 结构校验。

.DESCRIPTION
    账本回答「哪些绿可复用」；`known-failures.json` 回答「哪些失败被接受」。两者正交，不合并、不互相推导。
    写入规则（唯一实现，门禁复用同一函数）：
      pass ∧ skipped=0 → 可复用；pass ∧ skipped>0 → pass-with-skip（不可复用）；
      fail / timeout → 入账但永不复用；empty（过滤器零匹配）→ 删除条目。

    依赖方向（硬约束）：CentralTest → Frame（单向）；本件零 CentralTest 引用、不执行测试。
#>

Set-StrictMode -Version Latest

$script:IdentitySibling = Join-Path $PSScriptRoot 'TestIdentity.psm1'
if (-not (Get-Command 'Write-TestJsonAtomic' -ErrorAction SilentlyContinue)) {
    if (-not (Test-Path -LiteralPath $script:IdentitySibling)) {
        throw "[TestResultLedger] 同族模块缺失（应含 TestIdentity.psm1）：$script:IdentitySibling"
    }
    Import-Module $script:IdentitySibling -Force -DisableNameChecking -Global
}

function Get-TestNodeValue {
    <#
    .SYNOPSIS
        统一取值（hashtable 与 pscustomobject 通用；缺失返回默认值，不抛 StrictMode 属性错）。
    #>
    param($Node, [string]$Name, $Default = $null)

    if ($null -eq $Node) { return $Default }
    if ($Node -is [System.Collections.IDictionary]) {
        if ($Node.Contains($Name)) { return $Node[$Name] }
        return $Default
    }
    $prop = $Node.PSObject.Properties[$Name]
    if ($null -eq $prop) { return $Default }
    return $prop.Value
}

function ConvertTo-TestLedgerEntry {
    <#
    .SYNOPSIS
        账本条目归一（缺字段显式置空，供校验函数逐项报违规）。
    #>
    param($Node, [string]$UnitId)

    return [pscustomobject]@{
        UnitId      = $UnitId
        Project     = [string](Get-TestNodeValue -Node $Node -Name 'Project' -Default '')
        Kind        = [string](Get-TestNodeValue -Node $Node -Name 'Kind' -Default '')
        Filters     = @(Get-TestNodeValue -Node $Node -Name 'Filters' -Default @())
        InputFp     = [string](Get-TestNodeValue -Node $Node -Name 'inputFp' -Default '')
        CaseSetFp   = [string](Get-TestNodeValue -Node $Node -Name 'caseSetFp' -Default '')
        KnownRedFp  = [string](Get-TestNodeValue -Node $Node -Name 'knownRedFp' -Default '')
        Outcome     = [string](Get-TestNodeValue -Node $Node -Name 'outcome' -Default '')
        Passed      = [int](Get-TestNodeValue -Node $Node -Name 'passed' -Default 0)
        Failed      = [int](Get-TestNodeValue -Node $Node -Name 'failed' -Default 0)
        Skipped     = [int](Get-TestNodeValue -Node $Node -Name 'skipped' -Default 0)
        Total       = [int](Get-TestNodeValue -Node $Node -Name 'total' -Default 0)
        FailedNames = @(Get-TestNodeValue -Node $Node -Name 'failedNames' -Default @())
        DurationMs  = [int](Get-TestNodeValue -Node $Node -Name 'durationMs' -Default 0)
        CompletedAt = [string](Get-TestNodeValue -Node $Node -Name 'completedAt' -Default '')
        ReuseCount  = [int](Get-TestNodeValue -Node $Node -Name 'reuseCount' -Default 0)
        Reused      = [bool](Get-TestNodeValue -Node $Node -Name 'reused' -Default $false)
        Reason      = [string](Get-TestNodeValue -Node $Node -Name 'reason' -Default '')
        RunId       = [string](Get-TestNodeValue -Node $Node -Name 'runId' -Default '')
    }
}

function New-TestResultLedger {
    <#
    .SYNOPSIS
        空账本（entries 为可写 hashtable）。
    #>
    param()

    return [pscustomobject]@{
        schema    = 'test-result-ledger-v1'
        entries   = @{}
        updatedAt = [DateTime]::UtcNow.ToString('o')
    }
}

function Read-TestResultLedger {
    <#
    .SYNOPSIS
        读取账本；缺件默认返回空账本（首轮全跑），-Strict 时缺件即 throw。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [switch]$Strict
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        if ($Strict) { throw ("[TestResultLedger] 账本缺失：{0}" -f $Path) }
        $empty = New-TestResultLedger
        $empty | Add-Member -NotePropertyName Path -NotePropertyValue $Path -Force
        $empty | Add-Member -NotePropertyName Present -NotePropertyValue $false -Force
        return $empty
    }

    try { $raw = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
    catch { throw ("[TestResultLedger] 账本不可解析：{0}（{1}）" -f $Path, $_.Exception.Message) }

    $entries = @{}
    $node = Get-TestNodeValue -Node $raw -Name 'entries'
    if ($null -ne $node) {
        $names = if ($node -is [System.Collections.IDictionary]) { @($node.Keys) } else { @($node.PSObject.Properties.Name) }
        foreach ($name in $names) {
            $entries[[string]$name] = ConvertTo-TestLedgerEntry -Node (Get-TestNodeValue -Node $node -Name $name) -UnitId ([string]$name)
        }
    }

    $ledger = [pscustomobject]@{
        schema    = [string](Get-TestNodeValue -Node $raw -Name 'schema' -Default '')
        entries   = $entries
        updatedAt = [string](Get-TestNodeValue -Node $raw -Name 'updatedAt' -Default '')
        Path      = $Path
        Present   = $true
    }
    return $ledger
}

function Write-TestResultLedger {
    <#
    .SYNOPSIS
        写账本（原子；结构不合格拒绝落盘）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Ledger,
        [Parameter(Mandatory = $true)][string]$Path
    )

    $violations = Test-TestResultLedgerSchema -Ledger $Ledger
    if (@($violations).Count -gt 0) { throw ("[TestResultLedger] 拒绝落盘（结构不合格）：{0}" -f ($violations -join '; ')) }

    $node = [ordered]@{}
    foreach ($k in ($Ledger.entries.Keys | Sort-Object)) {
        $e = $Ledger.entries[$k]
        $node[$k] = [ordered]@{
            project     = [string]$e.Project
            kind        = [string]$e.Kind
            filters     = @($e.Filters)
            inputFp     = [string]$e.InputFp
            caseSetFp   = [string]$e.CaseSetFp
            knownRedFp  = [string]$e.KnownRedFp
            outcome     = [string]$e.Outcome
            passed      = [int]$e.Passed
            failed      = [int]$e.Failed
            skipped     = [int]$e.Skipped
            total       = [int]$e.Total
            failedNames = @($e.FailedNames)
            durationMs  = [int]$e.DurationMs
            completedAt = [string]$e.CompletedAt
            reuseCount  = [int]$e.ReuseCount
            reused      = [bool]$e.Reused
            reason      = [string]$e.Reason
            runId       = [string]$e.RunId
        }
    }

    $payload = [pscustomobject]@{
        schema    = 'test-result-ledger-v1'
        updatedAt = [DateTime]::UtcNow.ToString('o')
        entries   = $node
    }
    Write-TestJsonAtomic -Path $Path -InputObject $payload -Depth 10
}

function Update-TestResultLedger {
    <#
    .SYNOPSIS
        按本轮执行结果 upsert 账本（写入规则唯一实现）。

    .PARAMETER Outcomes
        元素：@{ UnitId; Project; Kind; Filters; InputFp; CaseSetFp; KnownRedFp; Outcome(pass|fail|timeout|empty); Passed; Failed; Skipped; Total; FailedNames; DurationMs }

    .OUTPUTS
        pscustomobject { Upserted; Deleted; Unreusable }（均为主键清单）
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Ledger,
        [Parameter(Mandatory = $true)][object[]]$Outcomes
    )

    $upserted = New-Object System.Collections.Generic.List[string]
    $deleted = New-Object System.Collections.Generic.List[string]
    $unreusable = New-Object System.Collections.Generic.List[string]

    foreach ($o in @($Outcomes)) {
        if ($null -eq $o) { continue }
        $unitId = [string](Get-TestNodeValue -Node $o -Name 'UnitId' -Default '')
        if ([string]::IsNullOrWhiteSpace($unitId)) { throw '[TestResultLedger] Outcome 缺 UnitId：账本键不可为空' }

        $outcome = [string](Get-TestNodeValue -Node $o -Name 'Outcome' -Default '')
        if ($outcome -eq 'empty') {
            [void]$Ledger.entries.Remove($unitId)
            $deleted.Add($unitId)
            continue
        }
        if (@('pass', 'fail', 'timeout') -notcontains $outcome) {
            throw ("[TestResultLedger] 未知 outcome：{0}（{1}）" -f $outcome, $unitId)
        }

        $skipped = [int](Get-TestNodeValue -Node $o -Name 'Skipped' -Default 0)
        $stored = if ($outcome -eq 'pass' -and $skipped -gt 0) { 'pass-with-skip' } else { $outcome }

        $Ledger.entries[$unitId] = [pscustomobject]@{
            UnitId      = $unitId
            Project     = [string](Get-TestNodeValue -Node $o -Name 'Project' -Default '')
            Kind        = [string](Get-TestNodeValue -Node $o -Name 'Kind' -Default '')
            Filters     = @(Get-TestNodeValue -Node $o -Name 'Filters' -Default @())
            InputFp     = [string](Get-TestNodeValue -Node $o -Name 'InputFp' -Default '')
            CaseSetFp   = [string](Get-TestNodeValue -Node $o -Name 'CaseSetFp' -Default '')
            KnownRedFp  = [string](Get-TestNodeValue -Node $o -Name 'KnownRedFp' -Default '')
            Outcome     = $stored
            Passed      = [int](Get-TestNodeValue -Node $o -Name 'Passed' -Default 0)
            Failed      = [int](Get-TestNodeValue -Node $o -Name 'Failed' -Default 0)
            Skipped     = $skipped
            Total       = [int](Get-TestNodeValue -Node $o -Name 'Total' -Default 0)
            FailedNames = @(Get-TestNodeValue -Node $o -Name 'FailedNames' -Default @())
            DurationMs  = [int](Get-TestNodeValue -Node $o -Name 'DurationMs' -Default 0)
            CompletedAt = [DateTime]::UtcNow.ToString('o')
            ReuseCount  = 0
            Reused      = $false
            Reason      = [string](Get-TestNodeValue -Node $o -Name 'Reason' -Default '')
            RunId       = [string](Get-TestNodeValue -Node $o -Name 'RunId' -Default '')
        }
        $upserted.Add($unitId)
        if ($stored -ne 'pass') { $unreusable.Add($unitId) }
    }

    return [pscustomobject]@{
        Upserted   = @($upserted.ToArray())
        Deleted    = @($deleted.ToArray())
        Unreusable = @($unreusable.ToArray())
    }
}

function Test-LedgerEntryReusable {
    <#
    .SYNOPSIS
        唯一复用判据：同一身份上的既有 pass ∧ skipped=0。

    .OUTPUTS
        pscustomobject { Reusable; Reasons }（Reasons 取自封闭枚举）
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Ledger,
        [Parameter(Mandatory = $true)][string]$UnitId,
        [Parameter(Mandatory = $true)][string]$InputFp,
        [Parameter(Mandatory = $true)][string]$CaseSetFp,
        [Parameter(Mandatory = $true)][string]$KnownRedFp
    )

    $reasons = New-Object System.Collections.Generic.List[string]
    if (-not $Ledger.entries.ContainsKey($UnitId)) {
        $reasons.Add('ledger-miss')
        return [pscustomobject]@{ Reusable = $false; Reasons = @($reasons.ToArray()) }
    }

    $e = $Ledger.entries[$UnitId]
    if ([string]$e.Outcome -ne 'pass') { $reasons.Add($(if ([string]$e.Outcome -eq 'pass-with-skip') { 'skipped-cases' } else { 'outcome-not-pass' })) }
    if ([int]$e.Skipped -gt 0 -and -not $reasons.Contains('skipped-cases')) { $reasons.Add('skipped-cases') }
    if ([string]$e.InputFp -ne $InputFp) { $reasons.Add('input-fp-mismatch') }
    if ([string]$e.CaseSetFp -ne $CaseSetFp) { $reasons.Add('case-set-fp-mismatch') }
    if ([string]$e.KnownRedFp -ne $KnownRedFp) { $reasons.Add('known-red-fp-mismatch') }

    return [pscustomobject]@{ Reusable = ($reasons.Count -eq 0); Reasons = @($reasons.ToArray()) }
}

function Add-TestLedgerReuse {
    <#
    .SYNOPSIS
        记录复用（reuseCount 自增；不改 outcome / 身份字段）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Ledger,
        [string[]]$UnitIds = @()
    )

    $count = 0
    foreach ($id in @($UnitIds)) {
        if (-not $Ledger.entries.ContainsKey([string]$id)) { continue }
        $e = $Ledger.entries[[string]$id]
        $e.ReuseCount = [int]$e.ReuseCount + 1
        $count++
    }
    return $count
}

function Update-TestResultLedgerReuse {
    <#
    .SYNOPSIS
        记录「跳过复用」（R3 可见化）：只改 reused/reason/runId 与 reuseCount，不改 outcome / 身份 / 计数。

    .DESCRIPTION
        跳过不等于通过：复用的结论来自账本既有条目，故**不得**改写 inputFp / passed / completedAt
        （那会把「未执行」伪装成「本轮执行」）。reason 为空即拒绝（禁静默省略）。

    .PARAMETER Entries
        元素：@{ UnitId; Reason; RunId }

    .OUTPUTS
        pscustomobject { Updated; Missing }（账本无此身份 ⇒ Missing，禁静默当成功）
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Ledger,
        [Parameter(Mandatory = $true)][object[]]$Entries
    )

    $updated = New-Object System.Collections.Generic.List[string]
    $missing = New-Object System.Collections.Generic.List[string]
    foreach ($e in @($Entries)) {
        if ($null -eq $e) { continue }
        $unitId = [string](Get-TestNodeValue -Node $e -Name 'UnitId' -Default '')
        if ([string]::IsNullOrWhiteSpace($unitId)) { throw '[TestResultLedger] 复用记录缺 UnitId：账本键不可为空' }
        $reason = [string](Get-TestNodeValue -Node $e -Name 'Reason' -Default '')
        if ([string]::IsNullOrWhiteSpace($reason)) { throw ("[TestResultLedger] 复用记录缺 reason：{0}（跳过必须可见）" -f $unitId) }

        if (-not $Ledger.entries.ContainsKey($unitId)) { $missing.Add($unitId); continue }
        $entry = $Ledger.entries[$unitId]
        $entry.Reused = $true
        $entry.Reason = $reason
        $entry.RunId = [string](Get-TestNodeValue -Node $e -Name 'RunId' -Default '')
        $entry.ReuseCount = [int]$entry.ReuseCount + 1
        $updated.Add($unitId)
    }

    return [pscustomobject]@{
        Updated = @($updated.ToArray())
        Missing = @($missing.ToArray())
    }
}

function Remove-TestLedgerOrphans {
    <#
    .SYNOPSIS
        按保留集清理账本孤儿（catalog 差集后调用）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Ledger,
        [string[]]$RetainedUnitIds = @()
    )

    $keep = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    foreach ($id in @($RetainedUnitIds)) { [void]$keep.Add([string]$id) }

    $removed = New-Object System.Collections.Generic.List[string]
    foreach ($id in @($Ledger.entries.Keys)) {
        if (-not $keep.Contains([string]$id)) { $removed.Add([string]$id) }
    }
    foreach ($id in $removed) { [void]$Ledger.entries.Remove($id) }
    return , $removed.ToArray()
}

function Test-TestResultLedgerSchema {
    <#
    .SYNOPSIS
        账本结构校验（门禁与写前校验共用；违规项空 = 通过）。
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)]$Ledger)

    $v = New-Object System.Collections.Generic.List[string]
    if ([string]$Ledger.schema -ne 'test-result-ledger-v1') {
        $v.Add(('schema 非法：{0}（应为 test-result-ledger-v1）' -f [string]$Ledger.schema))
    }
    if ($null -eq $Ledger.entries -or -not ($Ledger.entries -is [hashtable])) {
        $v.Add('entries 必须是键值表')
        return , $v.ToArray()
    }

    foreach ($id in @($Ledger.entries.Keys | Sort-Object)) {
        $e = $Ledger.entries[$id]
        $u = [string]$id
        if ([string]::IsNullOrWhiteSpace($u)) { $v.Add('存在空 UnitId 条目'); continue }
        if ([string]::IsNullOrWhiteSpace([string]$e.Project)) { $v.Add(('{0}: 缺 project' -f $u)) }
        if ([string]::IsNullOrWhiteSpace([string]$e.Kind)) { $v.Add(('{0}: 缺 kind' -f $u)) }
        if ([string]::IsNullOrWhiteSpace([string]$e.InputFp)) { $v.Add(('{0}: 缺 inputFp（身份不可空）' -f $u)) }
        if ([string]::IsNullOrWhiteSpace([string]$e.CaseSetFp)) { $v.Add(('{0}: 缺 caseSetFp（身份不可空）' -f $u)) }
        if ([string]::IsNullOrWhiteSpace([string]$e.KnownRedFp)) { $v.Add(('{0}: 缺 knownRedFp（身份不可空）' -f $u)) }
        if (@('pass', 'pass-with-skip', 'fail', 'timeout') -notcontains [string]$e.Outcome) {
            $v.Add(('{0}: outcome 非法（{1}）' -f $u, [string]$e.Outcome))
        }
        if ([string]$e.Outcome -eq 'pass' -and [int]$e.Skipped -gt 0) {
            $v.Add(('{0}: pass 但 skipped={1}（未证伪用例不算绿）' -f $u, [int]$e.Skipped))
        }
        # R3：跳过必须可见（reused=true ⇒ reason 非空）；复用只允许绿结论（非绿不得跳过）。
        if ([bool]$e.Reused -and [string]::IsNullOrWhiteSpace([string]$e.Reason)) {
            $v.Add(('{0}: reused 但 reason 为空（跳过必须可见）' -f $u))
        }
        if ([bool]$e.Reused -and [string]$e.Outcome -ne 'pass') {
            $v.Add(('{0}: reused 但 outcome={1}（非绿结论不得复用）' -f $u, [string]$e.Outcome))
        }
        if ([int]$e.Total -lt 0 -or [int]$e.Passed -lt 0 -or [int]$e.Failed -lt 0) {
            $v.Add(('{0}: 计数为负' -f $u))
        }
    }

    return , $v.ToArray()
}

Export-ModuleMember -Function @(
    'New-TestResultLedger',
    'Read-TestResultLedger',
    'Write-TestResultLedger',
    'Update-TestResultLedger',
    'Test-LedgerEntryReusable',
    'Add-TestLedgerReuse',
    'Update-TestResultLedgerReuse',
    'Remove-TestLedgerOrphans',
    'Test-TestResultLedgerSchema'
)
