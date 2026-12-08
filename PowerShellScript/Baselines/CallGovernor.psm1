<#
.SYNOPSIS
    调用治理原语（CallGovernor）—— 票据 / 契约 / 预算 / 增益 / 相位 / 账本 的唯一实现点。

.DESCRIPTION
    5.1 兼容（硬约束）：本模块不使用 #requires -Version 7.0，也不使用 5.1 不支持的
    ConvertFrom-Json -AsHashtable / -Depth（读取账本 JSON 不需要 -Depth 参数）。
    治「执行者自证」：原调用约束只写在 .clinerules（声明层），无任何运行期执行体，
    判据载体 = 执行者叙述（违 SEP.JudgmentCarrierStructural）。本模块把四类判定搬成宿主代码：

      Import-CallGovernance     读策略声明（单一真源；缺失即抛，禁静默降级）
      Open-CallLedger           开批账（每批一账；总账不豁免分账）
      Resolve-CallAdmissibility 表驱动裁决 → @{Allowed; ReasonCode; Message; Warnings; Ledger}
      Write-CallOutcome         写账（唯一写入口；拒绝也入账）
      Get-CallLedgerReport      已用清单（拒绝时的可见化面）

    纪律：本模块零业务语义（不认识具体工具），只认「动作名 + 账别 + 票据字段」；
    所有原因码来自声明面，禁在代码里写字面量。
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

function Import-CallGovernance {
    <#
    .SYNOPSIS
        载入调用治理策略声明（唯一真源）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Path = ''
    )

    if (-not $Path) { $Path = Join-Path $RepoRoot 'Frame\PowerShellScript\Baselines\CallGovernance.psd1' }
    if (-not (Test-Path -LiteralPath $Path)) {
        throw "[CallGovernor] 策略声明缺失：$Path（禁以缺省值代跑，违 fail-closed）"
    }

    $policy = Import-PowerShellDataFile -LiteralPath $Path
    foreach ($required in @('Schema', 'Mode', 'ReasonCodes', 'Budgets', 'ActionClass', 'PhaseDeny', 'Attribution', 'LedgerDir', 'RequireBatch', 'RequirePhase', 'ShellDeny', 'EditPhaseShellDeny', 'LocateMaxPerBatch')) {
        if (-not $policy.ContainsKey($required)) {
            throw "[CallGovernor] 策略声明缺键 '$required'：$Path"
        }
    }

    foreach ($required in @('OK', 'R1', 'R2', 'R3', 'R4', 'R5', 'R6', 'R7', 'R8', 'R9', 'R10')) {
        if (-not $policy.ReasonCodes.ContainsKey($required)) {
            throw "[CallGovernor] 原因码缺项 '$required'（受控词不闭合）：$Path"
        }
    }

    $policy['PolicyPath'] = $Path
    return $policy
}

function Open-CallLedger {
    <#
    .SYNOPSIS
        开批账（已存在则续用；跨调用累积，达上限即 Must-Stop）。
    #>
    param(
        [Parameter(Mandatory = $true)]$Policy,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Batch = '',
        [string]$Phase = ''
    )

    $id = if ($Batch) { $Batch } else { 'adhoc-' + (Get-Date -Format 'yyyyMMdd') }
    $dir = Join-Path $RepoRoot $Policy.LedgerDir
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $path = Join-Path $dir ($id + '.json')

    $doc = $null
    if (Test-Path -LiteralPath $path) {
        try { $doc = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json } catch { $doc = $null }
    }

    if ($null -eq $doc) {
        $doc = [pscustomobject]@{
            schema  = 'call-ledger-v1'
            batch   = $id
            phase   = $Phase
            seq     = 0
            counts  = [pscustomobject]@{ shell = 0; diagnose = 0; verify = 0; rejected = 0; zeroGain = 0 }
            entries = @()
        }
        # 开批即落盘（批次开始置 0）：账本在位本身是「非裸调」的结构证据（门禁 G8 判据）。
        $doc | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $path -Encoding UTF8
    }

    return [pscustomobject]@{ Id = $id; Path = $path; Doc = $doc; Policy = $Policy }
}

function Get-CallActionClass {
    <#
    .SYNOPSIS
        动作 → 账别（未登记 ⇒ shell 总账）。
    #>
    param([Parameter(Mandatory = $true)]$Policy, [string]$Action)

    if ($Action -and $Policy.ActionClass.ContainsKey($Action)) { return [string]$Policy.ActionClass[$Action] }
    return 'shell'
}

function Test-CallShellCommand {
    <#
    .SYNOPSIS
        裸 shell 命令串裁决（纯函数；零执行）—— 拒绝表命中即判 R10/R6。
    .DESCRIPTION
        判据载体 = 命令原文 ∩ 声明面正则表（结构事实），不读执行者叙述。
        先判相位（编辑期禁构建/测试 ⇒ R6），再判检索绕道（⇒ R10）；命中即返回 Allowed=false。
        例外（封闭枚举）：无 —— 本函数只对 call-shell 入参生效，门禁/构建脚本内部自用不经此通道。
    .OUTPUTS
        @{ Allowed; ReasonCode; Message; MatchedPattern }
    #>
    param(
        [Parameter(Mandatory = $true)]$Policy,
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Command,
        [string]$Phase = ''
    )

    $codes = $Policy.ReasonCodes

    if ([string]::IsNullOrWhiteSpace($Command)) {
        return [pscustomobject]@{ Allowed = $false; ReasonCode = $codes.R2; Message = 'call-shell 缺命令原文（-Command 为空）'; MatchedPattern = '' }
    }

    if ($Phase -eq 'edit' -and $Policy.ContainsKey('EditPhaseShellDeny')) {
        foreach ($rule in @($Policy.EditPhaseShellDeny)) {
            if ($null -eq $rule) { continue }
            if ([regex]::IsMatch($Command, [string]$rule.Pattern)) {
                return [pscustomobject]@{
                    Allowed = $false; ReasonCode = $codes.R6
                    Message = ("编辑相位禁执行命令（{0}）" -f [string]$rule.Note)
                    MatchedPattern = [string]$rule.Pattern
                }
            }
        }
    }

    if ($Policy.ContainsKey('ShellDeny')) {
        foreach ($rule in @($Policy.ShellDeny)) {
            if ($null -eq $rule) { continue }
            if ([regex]::IsMatch($Command, [string]$rule.Pattern)) {
                return [pscustomobject]@{
                    Allowed = $false; ReasonCode = $codes.R10
                    Message = ("命令串命中禁用模式（{0}）；改走 search-repo / locate-batch / invoke-verify" -f [string]$rule.Note)
                    MatchedPattern = [string]$rule.Pattern
                }
            }
        }
    }

    return [pscustomobject]@{ Allowed = $true; ReasonCode = $codes.OK; Message = 'command-admitted'; MatchedPattern = '' }
}

function Get-VerifyPathRecord {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Path
    )

    $raw = $Path.Trim()
    if (-not $raw) { return $null }
    $full = if ([IO.Path]::IsPathRooted($raw)) { $raw } else { Join-Path $RepoRoot ($raw -replace '/', '\') }
    $normalized = $raw -replace '/', '\'
    if ([IO.Path]::IsPathRooted($normalized)) {
        $root = $RepoRoot.TrimEnd('\') + '\'
        if ($normalized.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
            $normalized = $normalized.Substring($root.Length)
        }
    }
    $normalized = $normalized -replace '^\.\\', ''
    $rel = $normalized.Replace('\', '/').Trim('/').ToLowerInvariant()
    if (-not $rel) { return $null }
    return [pscustomobject]@{ Rel = $rel; Full = $full }
}

function Get-VerifyPathRecords {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string[]]$Paths = @()
    )

    $byRel = @{}
    foreach ($raw in @($Paths)) {
        if ([string]::IsNullOrWhiteSpace([string]$raw)) { continue }
        # 防御性入参归一：不依赖上游编码形态（数组可能被拼成逗号/分号/换行混合的单一串；空格不拆，合法路径可含空格）。
        # 多路径去重成一个不存在的路径会让摘要恒为 missing ⇒ 源码改了指纹不变 ⇒ R11 误判同闭包。
        # 只按分隔符拆分，路径内的空格与反斜杠保留（Windows 路径必须完整）。
        $separators = [char[]]@(',', ';', [char]13, [char]10)
        foreach ($part in ([string]$raw).Split($separators, [System.StringSplitOptions]::None)) {
            if ([string]::IsNullOrWhiteSpace($part)) { continue }
            $record = Get-VerifyPathRecord -RepoRoot $RepoRoot -Path $part.Trim()
            if ($null -ne $record) { $byRel[$record.Rel] = $record }
        }
    }
    return @($byRel.Values | Sort-Object -Property Rel)
}

function Add-VerifyPathDigest {
    param(
        [Parameter(Mandatory = $true)]$Builder,
        [Parameter(Mandatory = $true)][string]$Kind,
        [Parameter(Mandatory = $true)]$Record
    )

    $hash = 'missing'
    if (Test-Path -LiteralPath $Record.Full -PathType Leaf) {
        $hash = (Get-FileHash -LiteralPath $Record.Full -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    [void]$Builder.Append($Kind).Append('|').Append($Record.Rel).Append('|').Append($hash).Append("`n")
}

function Get-VerifyObjectProperty {
    param($Object, [Parameter(Mandatory = $true)][string]$Name)

    if ($null -eq $Object) { return $null }
    if ($Object -is [System.Collections.IDictionary]) {
        foreach ($key in @($Object.Keys)) {
            if ([string]::Equals([string]$key, $Name, [StringComparison]::OrdinalIgnoreCase)) { return $Object[$key] }
        }
        return $null
    }
    foreach ($property in @($Object.PSObject.Properties)) {
        if ([string]::Equals($property.Name, $Name, [StringComparison]::OrdinalIgnoreCase)) { return $property.Value }
    }
    return $null
}

function Get-VerifyPathList {
    param($Object, [Parameter(Mandatory = $true)][string]$Name)

    $value = Get-VerifyObjectProperty -Object $Object -Name $Name
    if ($null -eq $value) { return @() }
    if ($value -is [string]) { return @([string]$value) }
    return @($value | ForEach-Object { [string]$_ } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
}

function Test-VerifyScopeGlob {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Pattern
    )

    $normalizedPath = $Path.Replace('\', '/').Trim('/').ToLowerInvariant()
    $normalizedPattern = $Pattern.Replace('\', '/').Trim('/').ToLowerInvariant()
    if (-not $normalizedPattern) { return $false }
    if ($normalizedPattern -notmatch '[*?]') {
        return ($normalizedPath -eq $normalizedPattern -or $normalizedPath.StartsWith($normalizedPattern + '/'))
    }

    $regex = [System.Text.StringBuilder]::new()
    for ($i = 0; $i -lt $normalizedPattern.Length; $i++) {
        $char = $normalizedPattern[$i]
        if ($char -eq '*') {
            if ($i + 1 -lt $normalizedPattern.Length -and $normalizedPattern[$i + 1] -eq '*') {
                while ($i + 1 -lt $normalizedPattern.Length -and $normalizedPattern[$i + 1] -eq '*') { $i++ }
                if ($i + 1 -lt $normalizedPattern.Length -and $normalizedPattern[$i + 1] -eq '/') {
                    [void]$regex.Append('(?:.*/)?')
                    $i++
                } else {
                    [void]$regex.Append('.*')
                }
            } else {
                [void]$regex.Append('[^/]*')
            }
        } elseif ($char -eq '?') {
            [void]$regex.Append('[^/]')
        } else {
            [void]$regex.Append([regex]::Escape([string]$char))
        }
    }
    return [regex]::IsMatch($normalizedPath, '^' + $regex.ToString() + '$', [Text.RegularExpressions.RegexOptions]::IgnoreCase)
}

function Get-VerifyGateRecords {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)]$Gate
    )

    $records = @()
    foreach ($field in @('script', 'baselines', 'specPath', 'testProjects')) {
        foreach ($path in @(Get-VerifyPathList -Object $Gate -Name $field)) {
            $record = Get-VerifyPathRecord -RepoRoot $RepoRoot -Path $path
            if ($null -ne $record) {
                $records += [pscustomobject]@{ Category = $field; Rel = $record.Rel; Full = $record.Full }
            }
        }
    }
    return $records
}

function Get-VerifyScopeFingerprintInternal {
    <#
    .SYNOPSIS
        验证作用域指纹：Action + changed/closure 内容 + 命中调度门禁的脚本、基线、spec、测试工程。
    .DESCRIPTION
        无 Changed 也不再回退到易漂移的 git HEAD/status；空匹配会保守纳入全部调度门禁。
        IndexPath 为可选 gate _index.json；不存在的显式路径以 missing 入摘要，不静默忽略。
    .OUTPUTS
        稳定的小写 SHA256 hex 字符串。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Action,
        [string[]]$Changed = @(),
        [string[]]$ClosurePath = @(),
        [string]$IndexPath = '',
        [string[]]$ScopeArgs = @(),
        [switch]$DebugPayload
    )

    $changedRecords = @(Get-VerifyPathRecords -RepoRoot $RepoRoot -Paths $Changed)
    $builder = [System.Text.StringBuilder]::new()
    [void]$builder.Append('verify-scope-v2|action|').Append($Action).Append("`n")
    [void]$builder.Append('changed-count|').Append($changedRecords.Count).Append("`n")
    # 验证面选择参数（-Project/-Test/-Case/-Class/...）是指定闭包的结构事实：
    # 不入摘要时不同测试工程得到同一指纹（实测撞到历史 fail 条目 ⇒ 永久拒绝复验）。
    foreach ($scopeArg in @($ScopeArgs | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ } | Sort-Object)) {
        [void]$builder.Append('scope-arg|').Append($scopeArg).Append("`n")
    }
    foreach ($record in $changedRecords) { Add-VerifyPathDigest -Builder $builder -Kind 'changed' -Record $record }
    foreach ($record in @(Get-VerifyPathRecords -RepoRoot $RepoRoot -Paths $ClosurePath)) {
        Add-VerifyPathDigest -Builder $builder -Kind 'closure' -Record $record
    }

    $projectPaths = [System.Collections.Generic.List[string]]::new()
    $projectDirectoryCache = @{}
    $repoRootFull = [IO.Path]::GetFullPath($RepoRoot)
    $rootPrefix = $repoRootFull.TrimEnd('\') + '\'
    foreach ($record in $changedRecords) {
        $extension = [IO.Path]::GetExtension($record.Rel)
        if ($extension -in @('.csproj', '.props', '.targets')) { [void]$projectPaths.Add($record.Full) }

        # 只走 Changed 的祖先链：文件目录 → … → RepoRoot；每层仅取直接 *.csproj。
        # 不递归扫描旁支/全仓；索引 testProjects 另行按显式清单哈希。
        $current = if (Test-Path -LiteralPath $record.Full -PathType Container) {
            $record.Full
        } else {
            Split-Path -Parent $record.Full
        }
        while (-not [string]::IsNullOrWhiteSpace($current)) {
            $currentFull = [IO.Path]::GetFullPath($current)
            $atRoot = [string]::Equals($currentFull.TrimEnd('\'), $repoRootFull.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)
            $insideRoot = $atRoot -or $currentFull.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)
            if (-not $insideRoot) { break }
            if ((Test-Path -LiteralPath $currentFull -PathType Container) -and -not $projectDirectoryCache.ContainsKey($currentFull)) {
                $projectDirectoryCache[$currentFull] = $true
                foreach ($project in @(Get-ChildItem -LiteralPath $currentFull -Filter '*.csproj' -File -ErrorAction SilentlyContinue)) {
                    [void]$projectPaths.Add($project.FullName)
                }
            }
            if ($atRoot) { break }
            $parent = Split-Path -Parent $currentFull
            if (-not $parent -or [string]::Equals($parent, $currentFull, [StringComparison]::OrdinalIgnoreCase)) { break }
            $current = $parent
        }
    }
    foreach ($record in @(Get-VerifyPathRecords -RepoRoot $RepoRoot -Paths $projectPaths)) {
        Add-VerifyPathDigest -Builder $builder -Kind 'relatedProject' -Record $record
    }

    if (-not [string]::IsNullOrWhiteSpace($IndexPath)) {
        $indexRecord = Get-VerifyPathRecord -RepoRoot $RepoRoot -Path $IndexPath
        $indexFull = $indexRecord.Full
        if (-not (Test-Path -LiteralPath $indexFull -PathType Leaf)) {
            [void]$builder.Append('index-missing|').Append($indexRecord.Rel).Append("`n")
        } else {
            if ([IO.Path]::GetExtension($indexFull) -ieq '.psd1') {
                $indexDoc = Import-PowerShellDataFile -LiteralPath $indexFull
            } else {
                $indexDoc = Get-Content -LiteralPath $indexFull -Raw | ConvertFrom-Json
            }
            $gates = Get-VerifyObjectProperty -Object $indexDoc -Name 'gates'
            $gateEntries = @()
            if ($gates -is [System.Collections.IDictionary]) {
                foreach ($key in @($gates.Keys)) { $gateEntries += $gates[$key] }
            } elseif ($gates -is [System.Collections.IEnumerable] -and $gates -isnot [string]) {
                $gateEntries = @($gates)
            } elseif ($null -ne $gates) {
                foreach ($property in @($gates.PSObject.Properties)) { $gateEntries += $property.Value }
            }

            $scheduledGates = @()
            foreach ($gate in $gateEntries) {
                if ($null -eq $gate) { continue }
                $scheduled = Get-VerifyObjectProperty -Object $gate -Name 'scheduled'
                if ($null -ne $scheduled) {
                    if ($scheduled -is [bool] -and -not $scheduled) { continue }
                    if (-not ($scheduled -is [bool]) -and [string]$scheduled -match '^(?:0|false)$') { continue }
                }
                $scheduledGates += $gate
            }

            $matchedGates = @()
            $anyScopeMatch = $false
            $hasMissingScope = $false
            foreach ($gate in $scheduledGates) {
                $scopePaths = @(Get-VerifyPathList -Object $gate -Name 'scopePaths')
                $matched = $false
                if ($scopePaths.Count -eq 0) { $hasMissingScope = $true }
                if ($scopePaths.Count -gt 0) {
                    foreach ($changedRecord in $changedRecords) {
                        foreach ($scope in $scopePaths) {
                            if (Test-VerifyScopeGlob -Path $changedRecord.Rel -Pattern $scope) { $matched = $true; break }
                        }
                        if ($matched) { break }
                    }
                    if ($matched) { $anyScopeMatch = $true }
                }
                if ($scopePaths.Count -eq 0 -or $matched) { $matchedGates += $gate }
            }
            if (-not $anyScopeMatch -or $hasMissingScope) { $matchedGates = @($scheduledGates) }

            $dependencyMap = @{}
            foreach ($gate in $matchedGates) {
                foreach ($dependency in @(Get-VerifyGateRecords -RepoRoot $RepoRoot -Gate $gate)) {
                    $key = $dependency.Category + '|' + $dependency.Rel
                    $dependencyMap[$key] = $dependency
                }
            }
            foreach ($dependency in @($dependencyMap.Values | Sort-Object -Property Category, Rel)) {
                Add-VerifyPathDigest -Builder $builder -Kind ('gate.' + $dependency.Category) -Record $dependency
            }
        }
    } else {
        [void]$builder.Append("index|<empty>`n")
    }

    $payload = $builder.ToString()
    if ($PSCmdlet.MyInvocation.BoundParameters['DebugPayload'] -or $DebugPreference -eq 'Continue') {
        return $payload
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($payload)
        return (@($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join '')
    }
    finally { $sha.Dispose() }
}

function Get-VerifyScopeFingerprint {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Action,
        [string[]]$Changed = @(),
        [string[]]$ClosurePath = @(),
        [string]$IndexPath = '',
        [string[]]$ScopeArgs = @(),
        [switch]$DebugPayload
    )
    return (Get-VerifyScopeFingerprintInternal @PSBoundParameters)
}

function Get-LegacyVerifyScopeFingerprint {
    # 仅用于 v1 旧账的同键识别；新指纹计算不再回退到 git HEAD/status。
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Action,
        [string[]]$Changed = @()
    )

    $builder = [System.Text.StringBuilder]::new()
    if ($Changed -and $Changed.Count -gt 0) {
        $paths = @($Changed | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
            ForEach-Object { ($_ -replace '/', '\').Trim() } | Sort-Object -Unique)
        foreach ($rel in $paths) {
            $full = if ([IO.Path]::IsPathRooted($rel)) { $rel } else { Join-Path $RepoRoot $rel }
            $hash = if (Test-Path -LiteralPath $full -PathType Leaf) {
                (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash
            } else { 'missing' }
            [void]$builder.Append($rel.ToLowerInvariant()).Append('|').Append($hash).Append("`n")
        }
    } else {
        $head = ''
        $status = @()
        try { $head = [string](& git -C $RepoRoot rev-parse HEAD 2>$null) } catch { $head = '' }
        try { $status = @(& git -C $RepoRoot status --porcelain 2>$null) } catch { $status = @() }
        [void]$builder.Append('HEAD=').Append($head).Append("`n")
        foreach ($line in ($status | Sort-Object)) { [void]$builder.Append($line).Append("`n") }
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($Action + "`n" + $builder.ToString())
        return (@($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join '')
    } finally { $sha.Dispose() }
}

function Get-VerifyOnceStorePath {
    param([Parameter(Mandatory = $true)]$Policy, [Parameter(Mandatory = $true)][string]$RepoRoot)

    $rel = if ($Policy.ContainsKey('VerifyOncePath') -and -not [string]::IsNullOrWhiteSpace([string]$Policy.VerifyOncePath)) {
        [string]$Policy.VerifyOncePath
    } else { 'Data\Tests\call-ledger\_verify-once.json' }
    if ([IO.Path]::IsPathRooted($rel)) { return $rel }
    return (Join-Path $RepoRoot $rel)
}

function Read-VerifyOnceDocument {
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return [pscustomobject]@{ schema = 'verify-once-v2'; entries = @() }
    }
    $raw = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ($null -eq $raw) { throw "[CallGovernor] verify-once 账本为空：$Path（ fail-closed，禁重置绕过）" }
    $schema = [string]$raw.schema
    if ($schema -notin @('verify-once-v1', 'verify-once-v2')) {
        throw "[CallGovernor] 未知 verify-once schema '$schema'：$Path（ fail-closed，禁重置绕过）"
    }

    $entries = @()
    foreach ($old in @($raw.entries)) {
        if ($null -eq $old) { continue }
        $at = [string]$old.at
        if ($schema -eq 'verify-once-v1') {
            $outcome = 'pass'
            $attempts = 1
            $reason = 'legacy-v1-treated-pass'
        } else {
            $outcome = [string]$old.outcome
            if ($outcome -notin @('claimed', 'pass', 'fail', 'infra-fail')) {
                throw "[CallGovernor] verify-once 条目 outcome 非法 '$outcome'：$Path（fail-closed）"
            }
            $attempts = [int]$old.attempts
            if ($attempts -lt 1) { $attempts = 1 }
            $reason = [string]$old.reason
        }
        $entries += [pscustomobject]@{
            fingerprint = [string]$old.fingerprint
            action      = [string]$old.action
            at          = $at
            outcome     = $outcome
            attempts    = $attempts
            updatedAt   = if ($old.PSObject.Properties.Name -contains 'updatedAt') { [string]$old.updatedAt } else { $at }
            reason      = $reason
        }
    }
    return [pscustomobject]@{ schema = 'verify-once-v2'; entries = $entries }
}

function Write-VerifyOnceDocument {
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)]$Document)

    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $json = $Document | ConvertTo-Json -Depth 8
    Set-Content -LiteralPath $Path -Value $json -Encoding UTF8
}

function Test-VerifyOnceEntryKey {
    param(
        [Parameter(Mandatory = $true)]$Entry,
        [Parameter(Mandatory = $true)][string]$Action,
        [Parameter(Mandatory = $true)][string]$Fingerprint,
        [string]$LegacyFingerprint = ''
    )

    if ([string]$Entry.action -ne $Action) { return $false }
    if ([string]$Entry.fingerprint -eq $Fingerprint) { return $true }
    return ([string]$Entry.reason -eq 'legacy-v1-treated-pass' -and
        -not [string]::IsNullOrWhiteSpace($LegacyFingerprint) -and
        [string]$Entry.fingerprint -eq $LegacyFingerprint)
}

function Test-VerifyOnceClaim {
    <#
    .SYNOPSIS
        原子领取 claimed；pass/fail 永久拒绝，infra-fail/未完成 claimed 在限制内允许一次新 claimed。
    .OUTPUTS
        Admitted / Entry / Fingerprint / RetryAllowed。
    #>
    param(
        [Parameter(Mandatory = $true)]$Policy,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Action,
        [Parameter(Mandatory = $true)][string]$Fingerprint,
        [string]$LegacyFingerprint = ''
    )

    $path = Get-VerifyOnceStorePath -Policy $Policy -RepoRoot $RepoRoot
    $dir = Split-Path -Parent $path
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $limit = if ($Policy.ContainsKey('VerifyInfraRetryLimit')) { [int]$Policy.VerifyInfraRetryLimit } else { 1 }
    if ($limit -lt 0) { throw '[CallGovernor] VerifyInfraRetryLimit 不得为负数' }

    $mutexName = 'Local\WFVerifyOnce_' + ([regex]::Replace($RepoRoot.ToLowerInvariant(), '[^a-z0-9]', '_'))
    $mutex = [System.Threading.Mutex]::new($false, $mutexName)
    $acquired = $false
    try {
        $acquired = $mutex.WaitOne(30000)
        if (-not $acquired) {
            return [pscustomobject]@{ Admitted = $false; Entry = $null; Fingerprint = $Fingerprint; RetryAllowed = $false }
        }

        $doc = Read-VerifyOnceDocument -Path $path
        $entries = @($doc.entries)
        $matching = @($entries | Where-Object { Test-VerifyOnceEntryKey -Entry $_ -Action $Action -Fingerprint $Fingerprint -LegacyFingerprint $LegacyFingerprint })
        $terminal = @($matching | Where-Object { $_.outcome -in @('pass', 'fail') }) | Select-Object -Last 1
        if ($null -ne $terminal) {
            return [pscustomobject]@{ Admitted = $false; Entry = $terminal; Fingerprint = $Fingerprint; RetryAllowed = $false }
        }
        $hit = $matching | Select-Object -Last 1
        if ($null -ne $hit) {
            $attempts = [int]$hit.attempts
            if ($attempts -gt $limit) {
                return [pscustomobject]@{ Admitted = $false; Entry = $hit; Fingerprint = $Fingerprint; RetryAllowed = $false }
            }
            $hit.outcome = 'claimed'
            $hit.attempts = $attempts + 1
            $hit.updatedAt = (Get-Date).ToString('o')
            $entry = $hit
        } else {
            $now = (Get-Date).ToString('o')
            $entry = [pscustomobject]@{
                fingerprint = $Fingerprint
                action      = $Action
                at          = $now
                outcome     = 'claimed'
                attempts    = 1
                updatedAt   = $now
                reason      = ''
            }
            $entries += $entry
        }
        $doc.entries = @($entries)
        Write-VerifyOnceDocument -Path $path -Document $doc
        return [pscustomobject]@{
            Admitted     = $true
            Entry        = $entry
            Fingerprint  = $Fingerprint
            RetryAllowed = ([int]$entry.attempts -le $limit)
        }
    }
    finally {
        if ($acquired) { [void]$mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}

function Complete-VerifyOnceClaim {
    <#
    .SYNOPSIS
        在领取互斥锁内把当前 claimed 更新为 pass/fail/infra-fail；拒绝覆盖终态。
    .OUTPUTS
        Updated / Entry / Fingerprint。
    #>
    param(
        [Parameter(Mandatory = $true)]$Policy,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Action,
        [Parameter(Mandatory = $true)][string]$Fingerprint,
        [Parameter(Mandatory = $true)][ValidateSet('pass', 'fail', 'infra-fail')][string]$Outcome,
        [string]$Reason = ''
    )

    $path = Get-VerifyOnceStorePath -Policy $Policy -RepoRoot $RepoRoot
    $mutexName = 'Local\WFVerifyOnce_' + ([regex]::Replace($RepoRoot.ToLowerInvariant(), '[^a-z0-9]', '_'))
    $mutex = [System.Threading.Mutex]::new($false, $mutexName)
    $acquired = $false
    try {
        $acquired = $mutex.WaitOne(30000)
        if (-not $acquired) { throw '[CallGovernor] Complete-VerifyOnceClaim 等待互斥锁超时' }
        $doc = Read-VerifyOnceDocument -Path $path
        $entries = @($doc.entries)
        $hit = $entries | Where-Object {
            [string]$_.action -eq $Action -and [string]$_.fingerprint -eq $Fingerprint -and [string]$_.outcome -eq 'claimed'
        } | Select-Object -Last 1
        if ($null -eq $hit) {
            $current = $entries | Where-Object { [string]$_.action -eq $Action -and [string]$_.fingerprint -eq $Fingerprint } | Select-Object -Last 1
            return [pscustomobject]@{ Updated = $false; Entry = $current; Fingerprint = $Fingerprint }
        }

        $hit.outcome = $Outcome
        $hit.reason = $Reason
        $hit.updatedAt = (Get-Date).ToString('o')
        $doc.entries = @($entries)
        Write-VerifyOnceDocument -Path $path -Document $doc
        return [pscustomobject]@{ Updated = $true; Entry = $hit; Fingerprint = $Fingerprint }
    }
    finally {
        if ($acquired) { [void]$mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}

function Resolve-CallAdmissibility {
    <#
    .SYNOPSIS
        表驱动裁决：相位 → 环境完整性 → 票据/区分力 → 参数契约 → 分账预算 → 零增益重复。
    .OUTPUTS
        @{ Allowed; ReasonCode; Message; Hard; Warnings; Ledger; ActionClass }
    #>
    param(
        [Parameter(Mandatory = $true)]$Policy,
        [Parameter(Mandatory = $true)]$Ledger,
        [Parameter(Mandatory = $true)][string]$Action,
        [string]$Phase = '',
        [string[]]$DroppedParams = @(),
        [string]$Ticket = '',
        [string]$Discriminates = '',
        [string]$RepoRoot = '',
        [string[]]$Changed = @(),
        [string[]]$ClosurePath = @(),
        [string]$IndexPath = '',
        [string[]]$ScopeArgs = @(),
        [switch]$SkipVerifyClaim,
        [string]$VerifyFingerprint = ''
    )

    $warnings = [System.Collections.Generic.List[string]]::new()
    $codes = $Policy.ReasonCodes
    $enforce = ([string]$Policy.Mode -eq 'enforce')
    $fingerprint = ''
    $claim = $null

    function New-Verdict([string]$Code, [string]$Message, [bool]$Hard) {
        return [pscustomobject]@{
            Allowed     = -not ($Hard -and $enforce)
            ReasonCode  = $Code
            Message     = $Message
            Hard        = $Hard
            Warnings    = @($warnings)
            Ledger      = $Ledger
            ActionClass = Get-CallActionClass -Policy $Policy -Action $Action
            Fingerprint = $fingerprint
            Claim       = $claim
        }
    }

    # R6 相位禁止（登记相位禁列出的动作；未登记相位不施加约束）
    if ($Phase -and $Policy.PhaseDeny.ContainsKey($Phase)) {
        if (@($Policy.PhaseDeny[$Phase]) -contains $Action) {
            return New-Verdict $codes.R6 ("相位 '$Phase' 禁执行动作 '$Action'（相位白名单外）") $true
        }
    }

    # R1 票据 + 区分力（写不出「结果A⇒H1 / 结果B⇒H2」⇒ 不该调用）
    # 例外：LowRiskActions（产品运行时归一面）不承担证据采集职责 ⇒ 免票据/免区分力（判据载体 = 表项）。
    $lowRisk = $Policy.ContainsKey('LowRiskActions') -and (@($Policy.LowRiskActions) -contains $Action)

    # R9 环境完整性（批次/相位 = 调用前凭证；缺失即越权，事后补记不构成许可）
    if (-not $lowRisk) {
        if ($Policy.ContainsKey('RequireBatch') -and [bool]$Policy.RequireBatch) {
            $batchId = [string]$Ledger.Doc.batch
            if ([string]::IsNullOrWhiteSpace($batchId) -or $batchId -like 'adhoc-*') {
                return New-Verdict $codes.R9 '缺批次声明（-Batch；无批次 ⇒ 无法账实对账，禁以 adhoc 代跑）' $true
            }
        }
        if ($Policy.ContainsKey('RequirePhase') -and [bool]$Policy.RequirePhase) {
            if ([string]::IsNullOrWhiteSpace($Phase)) {
                return New-Verdict $codes.R9 '缺相位声明（-Phase diagnose|edit|verify；相位不可逆，事后补记不构成许可）' $true
            }
        }
    }

    if (-not $lowRisk) {
        if ($Policy.RequireTicket -and [string]::IsNullOrWhiteSpace($Ticket)) {
            return New-Verdict $codes.R1 '缺调用票据（须声明 Purpose/ExpectedOutcome/Discriminates/CostClass）' $true
        }
        if ($Policy.RequireDiscrimination -and [string]::IsNullOrWhiteSpace($Discriminates)) {
            return New-Verdict $codes.R1 '缺区分力 Discriminates（结果A⇒H1 / 结果B⇒H2；写不出即不该调用）' $true
        }
    }

    # R2 参数契约（未声明参数被静默丢弃 ⇒ 语义静默改变，如 -Switch value 错位）
    if (@($DroppedParams).Count -gt 0) {
        return New-Verdict $codes.R2 ("未声明参数被丢弃：{0}（禁静默改语义）" -f (@($DroppedParams) -join ', ')) $true
    }

    # R11 验证一次性（跨批次不可重置）：指纹含 changed + closure + 命中门禁依赖。
    # SkipVerifyClaim 只用于将在子进程实际领取的父进程；指纹仍完整计算并随 verdict 返回。
    $classForOnce = Get-CallActionClass -Policy $Policy -Action $Action
    if ($classForOnce -eq 'verify') {
        if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
            return New-Verdict 'R11' '验证一次性判据缺 RepoRoot（无法计算源码状态指纹；拒绝而非放行）' $true
        }
        if (-not [string]::IsNullOrWhiteSpace($VerifyFingerprint)) {
            $fingerprint = $VerifyFingerprint
        } else {
            $fingerprint = Get-VerifyScopeFingerprint -RepoRoot $RepoRoot -Action $Action -Changed $Changed `
                -ClosurePath $ClosurePath -IndexPath $IndexPath -ScopeArgs $ScopeArgs
        }
        if (-not $SkipVerifyClaim) {
            $legacyFingerprint = Get-LegacyVerifyScopeFingerprint -RepoRoot $RepoRoot -Action $Action -Changed $Changed
            $claim = Test-VerifyOnceClaim -Policy $Policy -RepoRoot $RepoRoot -Action $Action -Fingerprint $fingerprint `
                -LegacyFingerprint $legacyFingerprint
            if (-not $claim.Admitted) {
                $at = if ($null -ne $claim.Entry) { [string]$claim.Entry.at } else { 'unknown' }
                $outcome = if ($null -ne $claim.Entry) { [string]$claim.Entry.outcome } else { 'unknown' }
                $attempts = if ($null -ne $claim.Entry) { [int]$claim.Entry.attempts } else { 0 }
                return New-Verdict 'R11' ("同一验证闭包已有结论或未完成领取（action={0}, outcome={1}, attempts={2}, at={3}, fingerprint={4}）；pass/fail 不重复，infra 重试受限" -f $Action, $outcome, $attempts, $at, $fingerprint.Substring(0, 12)) $true
            }
        }
    }

    # R4 分账预算（总账不豁免分账）
    # LowRiskActions 例外：产品运行时归一面不占「证据采集」预算（与 R1 免票口径一致，否则免票是半截的）。
    $class = Get-CallActionClass -Policy $Policy -Action $Action
    if (-not $lowRisk) {
        $shellUsed = [int]$Ledger.Doc.counts.shell
        if ($shellUsed -ge [int]$Policy.Budgets.shell) {
            return New-Verdict $codes.R4 ("本批 shell 调用已达上限 {0}" -f $Policy.Budgets.shell) $true
        }
        if ($class -eq 'verify' -and [int]$Ledger.Doc.counts.verify -ge [int]$Policy.Budgets.verify) {
            return New-Verdict $codes.R4 ("本批验证调用已达上限 {0}" -f $Policy.Budgets.verify) $true
        }
        if ($class -eq 'diagnose' -and [int]$Ledger.Doc.counts.diagnose -ge [int]$Policy.Budgets.diagnose) {
            return New-Verdict $codes.R4 ("本批诊断调用已达上限 {0}" -f $Policy.Budgets.diagnose) $true
        }
    }

    # R5 零增益重复（同区分力 + 同动作 = 命题已判定）
    if (-not $lowRisk -and -not [string]::IsNullOrWhiteSpace($Discriminates)) {
        foreach ($entry in @($Ledger.Doc.entries)) {
            if ($null -eq $entry) { continue }
            if ([string]$entry.discriminates -eq $Discriminates -and [string]$entry.action -eq $Action) {
                return New-Verdict $codes.R5 ("同区分力命题已执行过（seq={0}）；再跑无新增判据" -f $entry.seq) $true
            }
        }
    }

    return [pscustomobject]@{
        Allowed     = $true
        ReasonCode  = $codes.OK
        Message     = 'admitted'
        Hard        = $false
        Warnings    = @($warnings)
        Ledger      = $Ledger
        ActionClass = $class
        Fingerprint = $fingerprint
        Claim       = $claim
    }
}

function Write-CallOutcome {
    <#
    .SYNOPSIS
        写账（唯一写入口）：**拒绝也入账**，保证「试过什么」可复算。
    #>
    param(
        [Parameter(Mandatory = $true)]$Ledger,
        [Parameter(Mandatory = $true)][string]$Action,
        [Parameter(Mandatory = $true)][string]$ReasonCode,
        [string]$Discriminates = '',
        [string]$Phase = '',
        [int]$ExitCode = -1,
        [bool]$Admitted = $true,
        [string]$Note = ''
    )

    $doc = $Ledger.Doc
    $doc.seq = [int]$doc.seq + 1

    $class = Get-CallActionClass -Policy $Ledger.Policy -Action $Action
    $doc.counts.shell = [int]$doc.counts.shell + 1
    if ($class -eq 'verify') { $doc.counts.verify = [int]$doc.counts.verify + 1 }
    elseif ($class -eq 'diagnose') { $doc.counts.diagnose = [int]$doc.counts.diagnose + 1 }
    if (-not $Admitted) { $doc.counts.rejected = [int]$doc.counts.rejected + 1 }

    $doc.entries = @($doc.entries) + [pscustomobject]@{
        seq           = [int]$doc.seq
        at            = (Get-Date).ToString('O')
        action        = $Action
        class         = $class
        phase         = $Phase
        admitted      = $Admitted
        reasonCode    = $ReasonCode
        discriminates = $Discriminates
        exitCode      = $ExitCode
        note          = $Note
    }

    $doc | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $Ledger.Path -Encoding UTF8
    return $doc
}

function Get-CallLedgerReport {
    <#
    .SYNOPSIS
        已用清单（拒绝/收批时的可见化面：禁只说「超限」而不给已用明细）。
    #>
    param([Parameter(Mandatory = $true)]$Ledger)

    $doc = $Ledger.Doc
    $lines = @(
        ("[CallGovernor] 批次={0} 相位={1} | shell={2}/{3} diagnose={4}/{5} verify={6}/{7} rejected={8}" -f
            $doc.batch, $doc.phase,
            $doc.counts.shell, $Ledger.Policy.Budgets.shell,
            $doc.counts.diagnose, $Ledger.Policy.Budgets.diagnose,
            $doc.counts.verify, $Ledger.Policy.Budgets.verify,
            $doc.counts.rejected)
    )
    foreach ($entry in @($doc.entries)) {
        if ($null -eq $entry) { continue }
        $lines += ("  #{0} {1} [{2}/{3}] {4}" -f $entry.seq, $entry.action, $entry.class, $entry.reasonCode, $entry.discriminates)
    }

    return $lines
}

Export-ModuleMember -Function Import-CallGovernance, Open-CallLedger, Get-CallActionClass, Test-CallShellCommand,
    Resolve-CallAdmissibility, Write-CallOutcome, Get-CallLedgerReport,
    Get-VerifyScopeFingerprint, Test-VerifyOnceClaim, Complete-VerifyOnceClaim
