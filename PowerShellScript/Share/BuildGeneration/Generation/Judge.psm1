#requires -Version 5.1
<#
.SYNOPSIS
    世代判据（Generation Judge）—— 三态角色绑定 + 四态裁决（唯一实现）。

.DESCRIPTION
    同一身份谓词被三种角色绑定复用：
      SourceToProduct    源世代 ⊆ 产物自述
      ProductToConsumed  上游世代 ⊆ 消费记录
      ProductToFace      构建世代 ⊆ 装载自述
    四态（⊥ 不压平为 Fresh）：Fresh / Stale / Unrecorded / Degenerate。
    Reproducible 是独立项（同源世代两次构建字节相同），不参与身份判定。
#>

Import-Module (Join-Path $PSScriptRoot 'Identity.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'Records.psm1') -Force -DisableNameChecking

function ConvertTo-ProvenanceArtifactMap {
    <#
    .SYNOPSIS
        摘要表归一（唯一实现）：IDictionary / PSCustomObject → 有序 name→sha 表。
    .DESCRIPTION
        D-03：同一「表归一」此前在 Test-GenerationReproducible（$toTable）与
        Compare-ConsumedArtifacts（$toMap）各写一遍 ⇒ 收敛到本函数，比对方只做投影。
    #>
    param([AllowNull()]$Value = $null)

    $map = @{}
    if ($null -eq $Value) { return $map }
    if ($Value -is [System.Collections.IDictionary]) {
        foreach ($k in @($Value.Keys)) {
            $map[[string]$k] = [string]$Value[$k]
        }
        return $map
    }
    foreach ($p in @($Value.PSObject.Properties)) {
        if ($null -eq $p) { continue }
        $map[[string]$p.Name] = [string]$p.Value
    }
    return $map
}

function Compare-ArtifactMaps {
    <#
    .SYNOPSIS
        两份 name→sha 表比对（唯一实现）：三态分类 Changed / Missing / Extra。
    .PARAMETER Symmetry
        Union   = 键集并集（可复现性：任一侧差异都算漂移）；
        LeftOnly= 只看 Reference 侧键（消费身份：Candidate 侧独有键不计）。
    .OUTPUTS
        { Known; Symmetry; Changed[]; Missing[]; Extra[]; ReferenceCount; CandidateCount }
        Known=$false ⇔ 任一侧表为空（不可判，禁把它当「无差异」）。
    #>
    param(
        [AllowNull()]$Reference = $null,
        [AllowNull()]$Candidate = $null,
        [ValidateSet('Union', 'LeftOnly')][string]$Symmetry = 'LeftOnly'
    )

    $left = ConvertTo-ProvenanceArtifactMap -Value $Reference
    $right = ConvertTo-ProvenanceArtifactMap -Value $Candidate
    if ($left.Count -eq 0 -or $right.Count -eq 0) {
        return [pscustomobject]@{
            Known = $false; Symmetry = $Symmetry; Changed = @(); Missing = @(); Extra = @()
            ReferenceCount = $left.Count; CandidateCount = $right.Count
        }
    }

    $names = if ($Symmetry -eq 'Union') { @(($left.Keys + $right.Keys) | Sort-Object -Unique) } else { @($left.Keys) }
    $changed = [System.Collections.Generic.List[string]]::new()
    $missing = [System.Collections.Generic.List[string]]::new()
    $extra = [System.Collections.Generic.List[string]]::new()
    foreach ($name in $names) {
        $hasLeft = $left.ContainsKey($name)
        $hasRight = $right.ContainsKey($name)
        if (-not $hasRight) { $missing.Add([string]$name); continue }
        if (-not $hasLeft) { $extra.Add([string]$name); continue }
        if (-not [string]::Equals([string]$left[$name], [string]$right[$name], [System.StringComparison]::OrdinalIgnoreCase)) {
            $changed.Add([string]$name)
        }
    }

    return [pscustomobject]@{
        Known          = $true
        Symmetry       = $Symmetry
        Changed        = @($changed.ToArray())
        Missing        = @($missing.ToArray())
        Extra          = @($extra.ToArray())
        ReferenceCount = $left.Count
        CandidateCount = $right.Count
    }
}

function Test-GenerationReproducible {
    <#
    .SYNOPSIS
        可复现性（独立项）：同源世代两次构建的产物字节是否逐件相同。
    .OUTPUTS
        { Known; Same; Drift[] }；缺一侧产物表 ⇒ Known=$false（不可判，不猜）。
    #>
    param(
        [AllowNull()]$Recorded = $null,
        [AllowNull()]$Current = $null
    )

    $cmp = Compare-ArtifactMaps -Reference $Recorded -Candidate $Current -Symmetry 'Union'
    if (-not $cmp.Known) { return [pscustomobject]@{ Known = $false; Same = $null; Drift = @() } }

    # 可复现性判据 = 任一键任一差异都算漂移（并集语义：单侧缺失也算漂移）。
    $drift = @(@($cmp.Changed) + @($cmp.Missing) + @($cmp.Extra) | Sort-Object -Unique)
    return [pscustomobject]@{ Known = $true; Same = ($drift.Count -eq 0); Drift = @($drift) }
}

function Compare-ConsumedArtifacts {
    <#
    .SYNOPSIS
        逐件身份比对（唯一实现）：消费记录 linked{name:sha256} ↔ 上游当前 artifacts{name:sha256}。
    .DESCRIPTION
        判据载体 = 结构事实（两份摘要表），不含执行者叙述、不读 mtime。
        Changed = 两侧同名但摘要不同（上游件已变 ⇒ 消费方须重编）；
        Missing = 记录侧有、当前侧无（上游已不再产出该件 ⇒ 不可判，显式）；
        Known=false ⇔ 任一侧无逐件表（退化为世代粗判，由调用方处理）。
    .DESCRIPTION
        UpstreamScopeKnown=false ⇔ 既无记录内 upstreamArtifacts 快照、调用方也未注入上游域
        ⇒ Missing/OutOfScope 的区分无法落地（⊥ 须由调用方显式表达，禁静默按「超出域」处理）。
    .OUTPUTS
        { Known; Changed[]; Missing[]; OutOfScope[]; UpstreamScopeKnown; LinkedCount; CurrentCount }
    #>
    param(
        [AllowNull()]$Record = $null,
        [AllowNull()]$CurrentArtifacts = $null,
        [AllowNull()]$UpstreamArtifacts = $null
    )

    $linked = [ordered]@{}
    if ($null -ne $Record) {
        $prop = $Record.PSObject.Properties['linked']
        if ($null -ne $prop) {
            $linkedMap = ConvertTo-ProvenanceArtifactMap -Value $prop.Value
            foreach ($k in @($linkedMap.Keys)) {
                $sha = [string]$linkedMap[$k]
                if ([string]::IsNullOrWhiteSpace($sha)) { continue }
                $linked[[string]$k] = $sha
            }
        }
    }
    $current = ConvertTo-ProvenanceArtifactMap -Value $CurrentArtifacts

    # 逐件「缺件」必须有归属依据（记录侧该上游的产物名快照：upstream.names；旧记录回落 upstreamArtifacts）。
    # 无归属依据时 linked 是多上游并集（FileDriven/PrjBridge 的 163 项横跨多个产物根），
    # 按单域 artifacts 做差集会把别的域的件误判成「上游已移除」⇒ 永久 Unrecorded。
    $attribution = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($n in @($UpstreamNames)) {
        if (-not [string]::IsNullOrWhiteSpace([string]$n)) { [void]$attribution.Add([string]$n) }
    }
    if ($attribution.Count -eq 0 -and $null -ne $Record) {
        $uaProp = $Record.PSObject.Properties['upstreamArtifacts']
        if ($null -ne $uaProp -and $null -ne $uaProp.Value) {
            foreach ($k in @((ConvertTo-ProvenanceArtifactMap -Value $uaProp.Value).Keys)) { [void]$attribution.Add([string]$k) }
        }
    }
    $recordDomainDeclared = ($attribution.Count -gt 0)

    # 逐件比对 = 表比对投影（唯一实现 Compare-ArtifactMaps）；本函数只做「域内/域外」归类。
    $maps = Compare-ArtifactMaps -Reference $linked -Candidate $current -Symmetry 'LeftOnly'
    $missing = [System.Collections.Generic.List[string]]::new()
    $outOfScope = [System.Collections.Generic.List[string]]::new()
    foreach ($name in @($maps.Missing)) {
        if ($recordDomainDeclared -and $attribution.Contains([string]$name)) { $missing.Add([string]$name) }
        else { $outOfScope.Add([string]$name) }
    }

    return [pscustomobject]@{
        Known              = $maps.Known
        Changed            = @($maps.Changed)
        Missing            = @($missing.ToArray())
        OutOfScope         = @($outOfScope.ToArray())
        UpstreamScopeKnown = $recordDomainDeclared
        LinkedCount        = $linked.Count
        CurrentCount       = $current.Count
    }
}

function Resolve-ConsumedDrift {
    <#
    .SYNOPSIS
        消费闭包反查（唯一实现）：上游产物漂移 → 消费方集；无法归属的漂移单列。

    .DESCRIPTION
        判据单源 = Compare-ConsumedArtifacts（逐件比对的唯一实现），本函数只做投影与归属：
        输入 Records 每项 { RecordPath; Project; Scope; Document }（Document = consumed 记录）；
        Consumers 只含 Project 非空的记录；Project 为空的漂移进 Unmatched（⊥ 可见，禁静默丢弃）。
        Known=$false ⇔ 上游产物表不可得（不可判，禁当「无漂移」）。

    .OUTPUTS
        { Known; Consumers[]; Drift[]; Unmatched[]; Reason }
    #>
    param(
        [AllowEmptyCollection()]$Records = @(),
        [AllowNull()]$UpstreamArtifacts = $null
    )

    $known = $false
    $drift = [System.Collections.Generic.List[object]]::new()
    $consumers = [System.Collections.Generic.List[string]]::new()
    $unmatched = [System.Collections.Generic.List[object]]::new()
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    foreach ($record in @($Records)) {
        if ($null -eq $record) { continue }
        $document = $null
        $recordPath = ''
        $projectValue = ''
        $scopeValue = ''
        foreach ($field in @('Document', 'RecordPath', 'Project', 'Scope')) {
            $prop = $record.PSObject.Properties[$field]
            if ($null -eq $prop) { continue }
            switch ($field) {
                'Document' { $document = $prop.Value }
                'RecordPath' { $recordPath = [string]$prop.Value }
                'Project' { $projectValue = [string]$prop.Value }
                'Scope' { $scopeValue = [string]$prop.Value }
            }
        }

        $cmp = Compare-ConsumedArtifacts -Record $document -CurrentArtifacts $UpstreamArtifacts -UpstreamArtifacts $UpstreamArtifacts
        if (-not $cmp.Known) { continue }
        $known = $true

        $changed = @(@($cmp.Missing) + @($cmp.Changed) | Where-Object { $_ } | Select-Object -Unique)
        if ($changed.Count -eq 0) { continue }

        $assembly = ''
        if ($null -ne $document) {
            $asmProp = $document.PSObject.Properties['assembly']
            if ($null -ne $asmProp) { $assembly = [string]$asmProp.Value }
        }
        $row = [pscustomobject]@{
            RecordPath = $recordPath
            Project    = $projectValue
            Scope      = $scopeValue
            Assembly   = $assembly
            Changed    = @($changed)
        }
        $drift.Add($row)

        if ([string]::IsNullOrWhiteSpace($projectValue)) { $unmatched.Add($row); continue }
        if ($seen.Add($projectValue)) { $consumers.Add($projectValue) }
    }

    return [pscustomobject]@{
        Known     = $known
        Consumers = @($consumers.ToArray())
        Drift     = @($drift.ToArray())
        Unmatched = @($unmatched.ToArray())
        Reason    = $(if ($known) { 'measured' } else { 'upstream-artifacts-absent' })
    }
}

function Test-GenerationJudge {
    <#
    .SYNOPSIS
        世代判据本体（纯函数：无 I/O、无写入）。
    .OUTPUTS
        { Role; State; Reason; MissingSide; RecordedGeneration; CurrentGeneration;
          RecordedDigest; CurrentDigest; SameGeneration; Reproducible; ArtifactDrift[]; Changed[]; ChangedCount }
    #>
    param(
        [Parameter(Mandatory = $true)][ValidateSet('SourceToProduct', 'ProductToConsumed', 'ProductToFace')][string]$Role,
        [AllowNull()]$Record = $null,
        [AllowEmptyString()][string]$RecordPath = '',
        [AllowEmptyString()][string]$CurrentProvider = '',
        [AllowEmptyString()][string]$RecordedGeneration = '',
        [AllowEmptyString()][string]$CurrentGeneration = '',
        [AllowNull()]$CurrentArtifacts = $null,
        [AllowNull()]$UpstreamArtifacts = $null,
        [ValidateSet('ok', 'legacy', 'missing', 'unparsable', 'schema-unsupported')][string]$RecordState = 'ok',
        [AllowEmptyCollection()][string[]]$Changed = @(),
        # 记录侧「该上游产物名」快照（consumed.upstream[].names）：缺件归属的唯一依据。
        [AllowEmptyCollection()][string[]]$UpstreamNames = @(),
        [int]$TotalCount = 0
    )

    $result = [ordered]@{
        Role               = $Role
        State              = 'Fresh'
        Reason             = 'aligned'
        MissingSide        = ''
        RecordedGeneration = $RecordedGeneration
        CurrentGeneration  = $CurrentGeneration
        RecordedDigest     = $RecordedGeneration
        CurrentDigest      = $CurrentGeneration
        SameGeneration     = $false
        Reproducible       = 'unavailable'
        ArtifactDrift      = @()
        Changed            = @()
        ChangedCount       = 0
    }

    # 判据无区分力：记录侧与当前侧解析到同一 provider ⇒ 拒绝出结论。
    if (-not [string]::IsNullOrWhiteSpace($RecordPath) -and
        -not [string]::IsNullOrWhiteSpace($CurrentProvider) -and
        [string]::Equals($RecordPath, $CurrentProvider, [System.StringComparison]::OrdinalIgnoreCase)) {
        $result.State = 'Degenerate'
        $result.Reason = ('same-provider:{0}' -f $RecordPath)
        return [pscustomobject]$result
    }

    if ($RecordState -eq 'schema-unsupported') {
        $result.State = 'Unrecorded'
        $result.Reason = 'schema-v1-unsupported'
        $result.MissingSide = 'recorded'
        return [pscustomobject]$result
    }
    if ($RecordState -eq 'missing') {
        $result.State = 'Unrecorded'
        $result.Reason = 'record-missing'
        $result.MissingSide = 'recorded'
        return [pscustomobject]$result
    }
    if ($RecordState -eq 'unparsable') {
        $result.State = 'Unrecorded'
        $result.Reason = 'record-unparsable'
        $result.MissingSide = 'recorded'
        return [pscustomobject]$result
    }

    # 逐件身份（C1）：linked ↔ 上游 artifacts 优先于世代（域换代 ≠ 逐件变 ⇒ 不因整域换代而全量重建）。
    if ($Role -eq 'ProductToConsumed') {
        $cmp = Compare-ConsumedArtifacts -Record $Record -CurrentArtifacts $CurrentArtifacts -UpstreamArtifacts $UpstreamArtifacts
        if ($cmp.Known) {
            # ⊥ 可见化（E-12）：上游域不可得 ⇒ 逐件判据强度下降，Reason 必须自述（禁静默弱化）。
            $absentSuffix = if (-not $cmp.UpstreamScopeKnown) { '+upstream-artifacts-absent' } else { '' }
            $sameGen = (-not [string]::IsNullOrWhiteSpace($RecordedGeneration)) -and
                (-not [string]::IsNullOrWhiteSpace($CurrentGeneration)) -and
                [string]::Equals($RecordedGeneration, $CurrentGeneration, [System.StringComparison]::OrdinalIgnoreCase)
            $result.SameGeneration = $sameGen
            if ($cmp.Missing.Count -gt 0) {
                $result.State = 'Unrecorded'
                $result.Reason = 'upstream-artifact-missing' + $absentSuffix
                $result.MissingSide = 'current'
                $result.Changed = @($cmp.Missing | Select-Object -First 8)
                $result.ChangedCount = $cmp.Missing.Count
                return [pscustomobject]$result
            }
            if ($cmp.Changed.Count -gt 0) {
                $result.State = 'Stale'
                $result.Reason = 'artifact-changed' + $absentSuffix
                $result.Changed = @($cmp.Changed | Select-Object -First 8)
                $result.ChangedCount = $cmp.Changed.Count
                return [pscustomobject]$result
            }
            $result.Reason = if ($sameGen) { 'aligned' } else { 'artifacts-aligned' }
            $result.Reason += $absentSuffix
            return [pscustomobject]$result
        }
    }

    if ([string]::IsNullOrWhiteSpace($RecordedGeneration) -and [string]::IsNullOrWhiteSpace($CurrentGeneration)) {
        $result.State = 'Unrecorded'
        $result.Reason = 'both-sides-missing'
        $result.MissingSide = 'recorded,current'
        return [pscustomobject]$result
    }
    if ([string]::IsNullOrWhiteSpace($RecordedGeneration)) {
        $result.State = 'Unrecorded'
        $result.Reason = 'recorded-side-missing'
        $result.MissingSide = 'recorded'
        return [pscustomobject]$result
    }
    if ([string]::IsNullOrWhiteSpace($CurrentGeneration)) {
        $result.State = 'Unrecorded'
        $result.Reason = 'current-side-missing'
        $result.MissingSide = 'current'
        return [pscustomobject]$result
    }

    $items = @($Changed | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    if (-not (Test-GenerationSame -RecordedGeneration $RecordedGeneration -CurrentGeneration $CurrentGeneration)) {
        $result.State = 'Stale'
        $result.Reason = 'generation-mismatch'
        $result.ChangedCount = if ($TotalCount -gt 0) { $TotalCount } else { $items.Count }
        $result.Changed = @($items | Select-Object -First 8)
        return [pscustomobject]$result
    }

    $result.SameGeneration = $true

    # 可复现性（独立可见，不改变身份结论）：优先用记录自述，其次用调用方给出的当前产物表。
    $repro = $null
    if ($null -ne $Record) {
        $prop = $Record.PSObject.Properties['reproducible']
        if ($null -ne $prop) { $repro = [bool]$prop.Value }
    }
    if ($null -eq $repro -and $null -ne $CurrentArtifacts -and $null -ne $Record) {
        $recordedArtifacts = $Record.PSObject.Properties['artifacts']
        if ($null -ne $recordedArtifacts) {
            $cmp = Test-GenerationReproducible -Recorded $recordedArtifacts.Value -Current $CurrentArtifacts
            if ($cmp.Known) {
                $repro = [bool]$cmp.Same
                $result.ArtifactDrift = @($cmp.Drift)
            }
        }
    }
    if ($null -ne $repro) {
        $result.Reproducible = $repro
        if (-not $repro) { $result.Reason = 'reproducible-violation' }
    }

    return [pscustomobject]$result
}

function Get-ProvenanceScopes {
    <#
    .SYNOPSIS
        解析声明面（域 / 输入集 / 记录位置 / 消费边来源 / ⊥ 策略）。
    .DESCRIPTION
        声明缺失或不可解析 ⇒ @()（调用方按 ⊥ 处理，禁静默降级为「无域即有域」）。
    #>
    param([Parameter(Mandatory = $true)][string]$DeclarationsPath)

    if (-not (Test-Path -LiteralPath $DeclarationsPath)) { return @() }
    try { $doc = [xml](Get-Content -LiteralPath $DeclarationsPath -Raw) }
    catch { return @() }

    $scopes = [System.Collections.Generic.List[object]]::new()
    foreach ($node in @($doc.Project.ItemGroup.ProvenanceScope)) {
        if ($null -eq $node -or [string]::IsNullOrWhiteSpace([string]$node.Include)) { continue }
        # 多生产者（v3）：Upstream 为 ';' 分隔列表；Upstreams 为唯一消费形态，Upstream 只作首项兼容。
        $upstreams = @(([string]$node.Upstream) -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        $scopes.Add([pscustomobject]@{
            Scope         = [string]$node.Include
            Role          = [string]$node.Role
            # 域 → 构建目标（可空）：构建编排据此把「陈旧域」收敛为可执行的窄集，不靠域名字面相等。
            BuildTarget   = [string]$node.BuildTarget
            OutputRoot    = [string]$node.OutputRoot
            ProductRoot   = [string]$node.ProductRoot
            Upstream      = if ($upstreams.Count -gt 0) { [string]$upstreams[0] } else { '' }
            Upstreams     = @($upstreams)
            Record        = [string]$node.Record
            RecordGlob    = [string]$node.RecordGlob
            InputRoot     = [string]$node.InputRoot
            InputGlob     = [string]$node.InputGlob
            ConsumersFrom = [string]$node.ConsumersFrom
            OnUnrecorded  = [string]$node.OnUnrecorded
        })
    }
    return @($scopes)
}

function Get-ProvenanceScopeTargetMap {
    <#
    .SYNOPSIS
        声明面「消费域 Scope → BuildTarget」映射（唯一实现；缺 BuildTarget 时回落 Scope）。
    #>
    param([Parameter(Mandatory = $true)][string]$DeclarationsPath)

    $map = [hashtable]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($s in @(Get-ProvenanceScopes -DeclarationsPath $DeclarationsPath)) {
        $scope = [string]$s.Scope
        if ([string]::IsNullOrWhiteSpace($scope)) { continue }
        $target = [string]$s.BuildTarget
        if ([string]::IsNullOrWhiteSpace($target)) { $target = $scope }
        $map[$scope] = $target
    }
    return $map
}

function Resolve-ProvenanceDeclaredPath {
    <#
    .SYNOPSIS
        展开声明面路径（仅 `$(Configuration)` 一个令牌；相对路径按仓库根解析）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [AllowEmptyString()][string]$Path = '',
        [string]$Configuration = 'Debug'
    )

    if ([string]::IsNullOrWhiteSpace($Path)) { return '' }
    $expanded = $Path.Replace('$(Configuration)', $Configuration)
    if ([System.IO.Path]::IsPathRooted($expanded)) { return $expanded }
    return [System.IO.Path]::GetFullPath((Join-Path $RepoRoot $expanded))
}

function Get-ProvenanceScopeId {
    <#
    .SYNOPSIS
        域键（唯一实现）：路径 → 仓库相对形态（反斜杠、无尾分隔符、保留大小写）；越界 ⇒ 绝对路径。
    .DESCRIPTION
        来源域不使用名字登记：域键 = 实际产物目录。声明面与记录写者必须用同一函数，
        否则「同一域两种 id」会让上游解析失败（判据无区分力）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$RepoRoot
    )

    $full = [IO.Path]::GetFullPath($Path)
    $root = [IO.Path]::GetFullPath($RepoRoot).TrimEnd('\', '/')
    $prefix = $root + '\'
    if ($full.Length -ge $prefix.Length -and $full.Substring(0, $prefix.Length).Equals($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        return $full.Substring($prefix.Length).TrimEnd('\', '/')
    }
    return $full.TrimEnd('\', '/')
}

function Get-ProvenanceProducerTable {
    <#
    .SYNOPSIS
        解析全部生产者域 → { scope -> { RecordPath, Record, Generation, Inputs, ReadState } }。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$DeclarationsPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug'
    )

    $toolchain = Get-GenerationToolchainId -RepoRoot $RepoRoot
    $table = @{}
    foreach ($s in @(Get-ProvenanceScopes -DeclarationsPath $DeclarationsPath)) {
        $role = if ([string]::IsNullOrWhiteSpace($s.Role)) { 'Producer' } else { $s.Role }
        if ($role -ne 'Producer') { continue }
        $root = Resolve-ProvenanceDeclaredPath -RepoRoot $RepoRoot -Path $s.OutputRoot -Configuration $Configuration
        $recordPath = if ([string]::IsNullOrWhiteSpace($s.Record) -or [string]::IsNullOrWhiteSpace($root)) { '' } else { Join-Path $root $s.Record }
        $read = if ([string]::IsNullOrWhiteSpace($recordPath)) {
            [pscustomobject]@{ Kind = 'generation'; Path = ''; State = 'missing'; Schema = ''; Document = $null; Reason = 'missing' }
        }
        else { Read-GenerationRecord -Path $recordPath -Kind generation }

        $doc = $read.Document
        $generation = Get-GenerationRecordGeneration -ReadResult $read -Configuration $Configuration -ToolchainId $toolchain
        $inputs = @()
        if ($null -ne $doc) {
            if ($null -ne $doc.PSObject.Properties['inputs']) { $inputs = @($doc.inputs) }
            elseif ($null -ne $doc.PSObject.Properties['inputFiles']) { $inputs = @($doc.inputFiles) }
        }
        $table[$s.Scope] = [pscustomobject]@{
            Scope            = $s.Scope
            RecordPath       = $recordPath
            Record           = $doc
            Generation       = $generation
            Digest           = $generation
            Inputs           = @($inputs | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
            ReadState        = $read.State
            ReadReason       = $read.Reason
            OnUnrecorded     = $s.OnUnrecorded
            ToolchainId      = $toolchain
            DeclarationsPath = $DeclarationsPath
        }
    }
    return $table
}

function Test-ProvenanceConsumerAlignment {
    <#
    .SYNOPSIS
        消费者记录 ↔ 生产者当前世代 的对齐判定（唯一实现；启动门与验证门共用）。
    .DESCRIPTION
        判据粒度 = 世代身份（generation），不是逐件产物字节（字节降级为 Reproducible 独立项）。
    .OUTPUTS
        { Producers; Rows[] }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$DeclarationsPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string[]]$Scope = @()
    )

    $producers = Get-ProvenanceProducerTable -DeclarationsPath $DeclarationsPath -RepoRoot $RepoRoot -Configuration $Configuration
    $rows = [System.Collections.Generic.List[object]]::new()

    foreach ($c in @(Get-ProvenanceScopes -DeclarationsPath $DeclarationsPath)) {
        $rawUpstream = if ($null -ne $c.PSObject.Properties['Upstreams']) { @($c.Upstreams) } else { @($c.Upstream) }
        $upstreamScopes = @($rawUpstream | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        if ($upstreamScopes.Count -eq 0) { continue }
        if ($Scope.Count -gt 0 -and ($Scope -notcontains $c.Scope)) { continue }

        $productRoot = Resolve-ProvenanceDeclaredPath -RepoRoot $RepoRoot -Path $c.ProductRoot -Configuration $Configuration
        $glob = if ([string]::IsNullOrWhiteSpace($c.RecordGlob)) { '*.consumed.json' } else { $c.RecordGlob }
        $records = @()
        if (-not [string]::IsNullOrWhiteSpace($productRoot) -and (Test-Path -LiteralPath $productRoot)) {
            $records = @(Get-ChildItem -LiteralPath $productRoot -Filter $glob -File -Recurse -ErrorAction SilentlyContinue | Sort-Object FullName)
        }

        if ($records.Count -eq 0) {
            $producer = $producers[[string]$upstreamScopes[0]]
            # 未登记任何消费记录 ⇒ 该域未曾启用来源判定（记录是 opt-in；不是「记录丢失」）。
            # 与 Unrecorded（曾启用但记录缺失/不可读）区分：否则派生域越多，启动门越会永久判 Build。
            $rows.Add([pscustomobject]@{
                Scope = $c.Scope; Name = $c.Scope; RecordPath = $productRoot
                State = 'NotEnrolled'; Reason = 'no-consumed-record'; MissingSide = 'recorded'
                RecordedDigest = ''; CurrentDigest = $(if ($producer) { [string]$producer.Generation } else { '' })
                RecordedGeneration = ''; CurrentGeneration = $(if ($producer) { [string]$producer.Generation } else { '' })
                Reproducible = 'unavailable'
                Evidence = @(('未登记消费记录（未启用来源判定）: glob={0}; 域={1}' -f $glob, $productRoot))
            })
            continue
        }

        foreach ($rec in $records) {
            # D-05：迁移判定单点 = Read-GenerationRecord -MigrateLegacy（调用方不再自判 legacy）。
            $read = Read-GenerationRecord -Path $rec.FullName -Kind consumed -MigrateLegacy
            $recordState = [string]$read.State
            if ($recordState -eq 'legacy') {
                # 迁移后仍 legacy ⇔ 无逐件摘要（deps 缺失）⇒ 不可迁移（⊥，禁当同代）。
                $producer = $producers[[string]$upstreamScopes[0]]
                $rows.Add([pscustomobject]@{
                    Scope = $c.Scope; Name = [System.IO.Path]::GetFileNameWithoutExtension($rec.Name); RecordPath = $rec.FullName
                    State = 'Unrecorded'; Reason = 'legacy-unmigratable'; MissingSide = 'recorded'
                    RecordedDigest = ''; CurrentDigest = $(if ($producer) { [string]$producer.Generation } else { '' })
                    RecordedGeneration = ''; CurrentGeneration = $(if ($producer) { [string]$producer.Generation } else { '' })
                    Reproducible = 'unavailable'
                    Evidence = @(('旧记录无逐件摘要（deps 缺失）⇒ 不可迁移：{0}' -f $rec.FullName))
                })
                continue
            }
            elseif ($recordState -eq 'schema-unsupported') {
                $producer = $producers[[string]$upstreamScopes[0]]
                $rows.Add([pscustomobject]@{
                    Scope = $c.Scope; Name = [System.IO.Path]::GetFileNameWithoutExtension($rec.Name); RecordPath = $rec.FullName
                    State = 'Unrecorded'; Reason = [string]$read.Reason; MissingSide = 'recorded'
                    RecordedDigest = ''; CurrentDigest = $(if ($producer) { [string]$producer.Generation } else { '' })
                    RecordedGeneration = ''; CurrentGeneration = $(if ($producer) { [string]$producer.Generation } else { '' })
                    Reproducible = 'unavailable'
                    Evidence = @(('记录 schema 不可判（{0}）：{1}' -f $read.Reason, $rec.FullName))
                })
                continue
            }
            if ($recordState -ne 'ok') {
                $rows.Add([pscustomobject]@{
                    Scope = $c.Scope; Name = [System.IO.Path]::GetFileNameWithoutExtension($rec.Name); RecordPath = $rec.FullName
                    State = 'Unrecorded'; Reason = ('consumed-record-{0}' -f $read.State); MissingSide = 'recorded'
                    RecordedDigest = ''; CurrentDigest = ''
                    RecordedGeneration = ''; CurrentGeneration = ''
                    Reproducible = 'unavailable'
                    Evidence = @(('记录不可解析/缺字段（schema=consumed-v2）: {0}' -f $rec.FullName))
                })
                continue
            }

            $doc = $read.Document
            $upstreams = @($doc.upstream | Where-Object { $null -ne $_ })
            if ($upstreams.Count -eq 0) {
                $rows.Add([pscustomobject]@{
                    Scope = $c.Scope; Name = [string]$doc.assembly; RecordPath = $rec.FullName
                    State = 'Unrecorded'; Reason = 'upstream-empty'; MissingSide = 'recorded'
                    RecordedDigest = ''; CurrentDigest = ''; RecordedGeneration = ''; CurrentGeneration = ''
                    Reproducible = 'unavailable'
                    Evidence = @('consumed.upstream 为空（未记录上游域）')
                })
                continue
            }

            foreach ($up in $upstreams) {
                $upScope = [string]$up.scope
                $producer = $producers[$upScope]
                # 域键解析（单源）：声明面键 = 输出目录路径，而历史记录写的是符号域（如 frame-csharp）。
                # 键未命中时按「记录侧世代 == 唯一生产者世代」反查；多解视为 ⊥（不猜）。
                $resolvedBy = 'scope'
                if (($null -eq $producer -or [string]::IsNullOrWhiteSpace([string]$producer.Generation)) -and
                    -not [string]::IsNullOrWhiteSpace([string]$up.generation)) {
                    $byGeneration = @($producers.Values | Where-Object { [string]$_.Generation -eq [string]$up.generation })
                    if ($byGeneration.Count -eq 1) { $producer = $byGeneration[0]; $resolvedBy = 'generation' }
                }
                if ($null -eq $producer -or [string]::IsNullOrWhiteSpace([string]$producer.Generation)) {
                    $producerPath = if ($producer) { $producer.RecordPath } else { '(未声明)' }
                    $rows.Add([pscustomobject]@{
                        Scope = $c.Scope; Name = [string]$doc.assembly; RecordPath = $rec.FullName
                        State = 'Unrecorded'; Reason = 'producer-record-missing'; MissingSide = 'current'
                        RecordedDigest = [string]$up.generation; CurrentDigest = ''
                        RecordedGeneration = [string]$up.generation; CurrentGeneration = ''
                        Reproducible = 'unavailable'
                        Evidence = @(('生产者记录缺失/不可解析: scope={0} path={1} 期望写者=烘焙' -f $upScope, $producerPath))
                    })
                    continue
                }

                # 记录侧归属快照（upstream[].names）：只有它声称属于本上游的件才可判「上游已移除」。
                $upNames = @()
                foreach ($nameField in @('names', 'artifactNames')) {
                    $nameProp = $up.PSObject.Properties[$nameField]
                    if ($null -ne $nameProp -and $null -ne $nameProp.Value) { $upNames = @($nameProp.Value); break }
                }

                $judge = Test-GenerationJudge -Role 'ProductToConsumed' -Record $doc `
                    -RecordPath $rec.FullName -CurrentProvider $producer.RecordPath `
                    -RecordedGeneration ([string]$up.generation) -CurrentGeneration ([string]$producer.Generation) `
                    -RecordState $recordState -CurrentArtifacts $producer.Record.artifacts `
                    -UpstreamArtifacts $producer.Record.artifacts -UpstreamNames @($upNames)
                $evidence = @($judge.Changed | ForEach-Object { [string]$_ })
                if ($resolvedBy -eq 'generation') { $evidence += ('域键按世代解析: {0} ⇒ {1}' -f $upScope, [string]$producer.Scope) }
                $rows.Add([pscustomobject]@{
                    Scope = $c.Scope; Name = [string]$doc.assembly; RecordPath = $rec.FullName
                    State = $judge.State; Reason = $judge.Reason; MissingSide = $judge.MissingSide
                    RecordedDigest = $judge.RecordedDigest; CurrentDigest = $judge.CurrentDigest
                    RecordedGeneration = $judge.RecordedGeneration; CurrentGeneration = $judge.CurrentGeneration
                    Reproducible = $judge.Reproducible
                    Evidence = @($evidence)
                })
            }
        }
    }

    return [pscustomobject]@{ Producers = $producers; Rows = @($rows) }
}

function Test-ProvenanceLoadGroupAlignment {
    <#
    .SYNOPSIS
        装载组副本 ↔ 上游生产者 的同代判定（唯一实现；计划收敛面与启动门共用）。

    .DESCRIPTION
        身份面统一：装配闭包声明（assembly-closure.json）为每个装载组声明 copyPolicy：
          · producer   = 权威副本所在组（如 core / frame-csharp）
          · mirror     = 必须与 upstream 生产者组同代的复制组（产品装载面）
          · independent= 声明为独立副本面（不参与同代判定）
        比较载体 = 装配闭包 A5 的结构化副本事实（CopyFacts，唯一扫描/指纹实现），本函数只做
        「副本指纹 vs 权威指纹」的投影 ⇒ 不再需要每个消费工程各自产出 consumed 记录。

    .OUTPUTS
        { Ok; Reason; Groups[]; Rows[] }
        Rows 项：{ Scope(组 id); Upstream; Name(程序集); State(Fresh|Stale|Unrecorded); Reason;
                  RecordPath(组根); CopyFingerprint; AuthoritativeFingerprint }
        Ok=$false ⇒ 判据不可得（声明/模块缺失或未声明 copyPolicy），调用方只可见化。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$GroupDeclarationPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug',
        # 既定差异许可账（声明面；缺省 ⇒ 不豁免任何差异，全部判 Stale）。
        [string]$AcceptedDriftPath = '',
        # 产物指纹快照；缺省 = BuildOutput\.build-gate\artifact-fingerprint.json。
        # 显式传 '' 也使用缺省路径；条目失效时由 AssemblyClosure 逐件回退实时读取。
        [string]$FingerprintSnapshotPath = '',
        # 可选：调用方已枚举的组状态；$null=未提供（自动枚举），显式 @()=已测得空集。
        [AllowNull()][object[]]$States = $null
    )

    $result = [pscustomobject]@{ Ok = $false; Reason = ''; Groups = @(); Rows = @() }
    if (-not (Test-Path -LiteralPath $GroupDeclarationPath -PathType Leaf)) {
        $result.Reason = 'group-declaration-missing'
        return $result
    }
    $modulePath = Join-Path $RepoRoot 'Frame\PowerShellScript\Share\AssemblyClosure\AssemblyClosure.psm1'
    if (-not (Test-Path -LiteralPath $modulePath -PathType Leaf)) {
        $result.Reason = 'closure-module-missing'
        return $result
    }

    try { $decl = Get-Content -LiteralPath $GroupDeclarationPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { $result.Reason = 'group-declaration-unparsable'; return $result }

    $groups = @($decl.groups)
    if (@($groups | Where-Object { $null -ne $_.PSObject.Properties['copyPolicy'] }).Count -ne $groups.Count) {
        # 旧 schema（无 copyPolicy）⇒ 判据不可判：禁把「未声明」读成「无需对齐」。
        $result.Reason = 'copy-policy-undeclared'
        return $result
    }

    Import-Module $modulePath -Force -DisableNameChecking
    if ([string]::IsNullOrWhiteSpace($FingerprintSnapshotPath)) {
        $FingerprintSnapshotPath = Get-ClosureArtifactSnapshotPath -RepoRoot $RepoRoot
    }
    try {
        if ($null -eq $States) {
            $States = @(Get-AssemblyClosureStates -RepoRoot $RepoRoot -Configuration $Configuration -ConfigPath $GroupDeclarationPath)
        }
        $states = @($States)
        $drift = @(Get-ClosureDuplicateAssemblyDrift -RepoRoot $RepoRoot -Configuration $Configuration -ConfigPath $GroupDeclarationPath `
            -FingerprintSnapshotPath $FingerprintSnapshotPath -States $states)
    }
    catch {
        $result.Reason = ('closure-scan-exception:' + $_.Exception.Message)
        return $result
    }

    $producerGroups = @($groups | Where-Object { [string]$_.copyPolicy -eq 'producer' } | ForEach-Object { [string]$_.id })
    # 既定差异（在册）：声明过的第三方/独立构建面 —— 判据仍执行，但结论标 Accepted（不触发重建）。
    $accepted = @()
    if (-not [string]::IsNullOrWhiteSpace($AcceptedDriftPath)) {
        if (-not (Test-Path -LiteralPath $AcceptedDriftPath -PathType Leaf)) {
            $result.Reason = 'accepted-drift-missing'
            return $result
        }
        try {
            $ledger = Import-PowerShellDataFile -LiteralPath $AcceptedDriftPath
            $accepted = @($ledger.AcceptedDrift | ForEach-Object { [string]$_.Assembly })
        }
        catch {
            $result.Reason = 'accepted-drift-unparsable'
            return $result
        }
    }

    $rows = [System.Collections.Generic.List[object]]::new()
    foreach ($g in @($groups | Where-Object { [string]$_.copyPolicy -eq 'mirror' })) {
        $upstream = [string]$g.upstream
        $upstreamGroup = @($groups | Where-Object { [string]$_.buildTarget -eq $upstream -or [string]$_.id -eq $upstream }) |
            Select-Object -First 1
        if ($null -eq $upstreamGroup) {
            $rows.Add([pscustomobject]@{
                    Scope = [string]$g.id; Upstream = $upstream; Name = ''; State = 'Unrecorded'
                    Reason = 'upstream-group-undeclared'; RecordPath = ''
                    CopyFingerprint = ''; AuthoritativeFingerprint = ''
                })
            continue
        }
        $state = $states | Where-Object { [string]$_.Id -eq [string]$g.id } | Select-Object -First 1
        if ($null -eq $state -or -not $state.RootExists) {
            $rows.Add([pscustomobject]@{
                    Scope = [string]$g.id; Upstream = $upstream; Name = ''; State = 'Unrecorded'
                    Reason = 'group-root-missing'; RecordPath = ''
                    CopyFingerprint = ''; AuthoritativeFingerprint = ''
                })
            continue
        }
        foreach ($d in @($drift | Where-Object { $_.Drift })) {
            $facts = @($d.PSObject.Properties['CopyFacts'])
            if ($facts.Count -eq 0 -or $null -eq $d.CopyFacts) { continue }
            $authoritative = @($d.CopyFacts | Where-Object { $producerGroups -contains [string]$_.Group }) | Select-Object -First 1
            if ($null -eq $authoritative) { continue }
            $copy = @($d.CopyFacts | Where-Object { [string]$_.Group -eq [string]$g.id }) | Select-Object -First 1
            if ($null -eq $copy) { continue }
            $same = [string]::Equals([string]$copy.Fingerprint, [string]$authoritative.Fingerprint, [System.StringComparison]::OrdinalIgnoreCase)
            $isAccepted = ($accepted -contains [string]$d.Assembly)
            $rows.Add([pscustomobject]@{
                    Scope                  = [string]$g.id
                    Upstream               = $upstream
                    Name                   = [string]$d.Assembly
                    State                  = $(if ($same) { 'Fresh' } elseif ($isAccepted) { 'Accepted' } else { 'Stale' })
                    Reason                 = $(if ($same) { 'copy-aligned' } elseif ($isAccepted) { 'accepted-drift' } else { 'copy-mismatch' })
                    RecordPath             = [string]$state.Root
                    CopyFingerprint        = [string]$copy.Fingerprint
                    AuthoritativeFingerprint = [string]$authoritative.Fingerprint
                })
        }
    }

    $result.Ok = $true
    $result.Groups = @($groups | ForEach-Object { [pscustomobject]@{ Id = [string]$_.id; BuildTarget = [string]$_.buildTarget; CopyPolicy = [string]$_.copyPolicy; Upstream = [string]$_.upstream } })
    $result.Rows = @($rows.ToArray())
    $result.Reason = 'measured'
    return $result
}

function Test-ProvenanceAssemblyScope {
    <#
    .SYNOPSIS
        程序集级源新鲜度（消费面收窄，I2）：只判「本工程引用的程序集」的输入摘要。
    .DESCRIPTION
        载体 = provenance 的 assemblies{name:{inputs,sourceDigest}}（生产者自述；按程序集登记）。
        缺 assemblies 表（旧记录）⇒ Known=$false（调用方回落整区口径，兼容）。
        空程序集集 ⇒ Known=$false + Reason='assemblies-empty'（⊥ 不判，禁当 pass）。
    .OUTPUTS
        { Known; Fresh; Changed[]; Unrecorded[]; Reason }
    #>
    param(
        [AllowNull()]$Record,
        [AllowEmptyCollection()][string[]]$Assemblies = @(),
        [Parameter(Mandatory = $true)][string]$RepoRoot
    )

    $result = [pscustomobject]@{ Known = $false; Fresh = $false; Changed = @(); Unrecorded = @(); Reason = '' }
    if ($null -eq $Record) { $result.Reason = 'record-absent'; return $result }

    $names = @($Assemblies |
        Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } |
        ForEach-Object { ([string]$_).Trim() } |
        Select-Object -Unique)
    if ($names.Count -eq 0) { $result.Reason = 'assemblies-empty'; return $result }

    $scopeTable = $null
    if ($Record -is [System.Collections.IDictionary]) {
        if ($Record.Contains('assemblies')) { $scopeTable = $Record['assemblies'] }
    }
    elseif ($null -ne $Record.PSObject.Properties['assemblies']) {
        $scopeTable = $Record.assemblies
    }
    if ($null -eq $scopeTable) {
        $result.Reason = 'assemblies-not-recorded'
        return $result
    }

    $byName = @{}
    if ($scopeTable -is [System.Collections.IDictionary]) {
        foreach ($k in @($scopeTable.Keys)) { $byName[[string]$k] = $scopeTable[$k] }
    }
    else {
        foreach ($p in @($scopeTable.PSObject.Properties)) { $byName[[string]$p.Name] = $p.Value }
    }

    $changed = [System.Collections.Generic.List[string]]::new()
    $unrecorded = [System.Collections.Generic.List[string]]::new()
    foreach ($name in $names) {
        if (-not $byName.ContainsKey($name)) { $unrecorded.Add($name); continue }
        $entry = $byName[$name]
        $entryIsDict = $entry -is [System.Collections.IDictionary]
        $rawInputs = if ($entryIsDict) { if ($entry.Contains('inputs')) { $entry['inputs'] } }
                     elseif ($null -ne $entry.PSObject.Properties['inputs']) { $entry.inputs }
        $rawDigest = if ($entryIsDict) { if ($entry.Contains('sourceDigest')) { [string]$entry['sourceDigest'] } }
                     elseif ($null -ne $entry.PSObject.Properties['sourceDigest']) { [string]$entry.sourceDigest }
        $inputs = @($rawInputs | Where-Object { $_ })
        if ($inputs.Count -eq 0 -or [string]::IsNullOrWhiteSpace($rawDigest)) { $unrecorded.Add($name); continue }
        $abs = foreach ($rel in $inputs) { Join-Path $RepoRoot ([string]$rel).Replace('/', '\') }
        $current = Get-ProvenanceDigest -BasePath $RepoRoot -Path @($abs)
        if ([string]$current -ne $rawDigest) { $changed.Add($name) }
    }

    if ($unrecorded.Count -eq $names.Count) {
        $result.Reason = 'assemblies-unrecorded'
        $result.Unrecorded = @($unrecorded)
        return $result
    }

    $result.Known = $true
    $result.Fresh = ($changed.Count -eq 0)
    $result.Changed = @($changed)
    $result.Unrecorded = @($unrecorded)
    $result.Reason = if ($changed.Count -eq 0) { 'scoped-fresh' } else { 'scoped-stale' }
    return $result
}

function Test-ProvenanceSourceToProduct {
    <#
    .SYNOPSIS
        源 → 产物 的对齐判定（唯一实现；载体 = 源世代身份，不读 mtime）。
    .DESCRIPTION
        记录侧 = generation-v2 的 generation；当前侧 = 按记录自述的 inputs[] 复算源摘要，
        再用同一身份函数折算世代。产物字节不参与身份（Reproducible 独立项）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$DeclarationsPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string]$Scope = 'frame-csharp',
        [string]$IndexPath = '',
        [switch]$FullHash,
        [string]$ProvenancePath = '',
        # 程序集级判定（I2）：传入 = 只判这些程序集的输入摘要；缺省 = 整区（兼容）；空集 = 不判（⊥）。
        [AllowNull()][AllowEmptyCollection()][string[]]$Assemblies = $null
    )

    $toolchain = Get-GenerationToolchainId -RepoRoot $RepoRoot
    $producers = Get-ProvenanceProducerTable -DeclarationsPath $DeclarationsPath -RepoRoot $RepoRoot -Configuration $Configuration
    $producer = $producers[$Scope]
    # 域键 = 实际产物目录（派生表）：未按名字命中时按「记录所在目录 == 域 OutputRoot」反查唯一域。
    if ($null -eq $producer -and -not [string]::IsNullOrWhiteSpace($ProvenancePath)) {
        $probeDir = ''
        try { $probeDir = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($ProvenancePath)) } catch { $probeDir = '' }
        if (-not [string]::IsNullOrWhiteSpace($probeDir)) {
            foreach ($key in @($producers.Keys)) {
                $candidate = $producers[$key]
                if ([string]::IsNullOrWhiteSpace([string]$candidate.RecordPath)) { continue }
                $candidateDir = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath([string]$candidate.RecordPath))
                if ([string]::Equals($candidateDir, $probeDir, [StringComparison]::OrdinalIgnoreCase)) { $producer = $candidate; break }
            }
        }
    }
    if ($null -eq $producer) {
        return [pscustomobject]@{
            Scope = $Scope; State = 'Unrecorded'; Reason = 'scope-undeclared'; MissingSide = 'recorded'
            RecordedDigest = ''; CurrentDigest = ''; ChangedCount = 0; Changed = @()
            RecordedGeneration = ''; CurrentGeneration = ''; SameGeneration = $false; Reproducible = 'unavailable'
            Evidence = @(('声明面未登记域: {0}（{1}）' -f $Scope, $DeclarationsPath)); RecordPath = ''
        }
    }

    $read = [pscustomobject]@{
        Kind = 'generation'; Path = $producer.RecordPath; State = $producer.ReadState
        Schema = ''; Document = $producer.Record; Reason = $producer.ReadReason
    }
    if (-not [string]::IsNullOrWhiteSpace($ProvenancePath)) {
        $override = Read-GenerationRecord -Path $ProvenancePath -Kind generation
        if ([string]$override.State -eq 'ok' -or [string]$override.State -eq 'legacy') {
            $read = $override
            $producer = [pscustomobject]@{
                Scope            = $producer.Scope
                RecordPath       = $ProvenancePath
                Record           = $override.Document
                Generation       = (Get-GenerationRecordGeneration -ReadResult $override -Configuration $Configuration -ToolchainId $toolchain)
                Digest           = (Get-GenerationRecordGeneration -ReadResult $override -Configuration $Configuration -ToolchainId $toolchain)
                Inputs           = @()
                ReadState        = $override.State
                ReadReason       = $override.Reason
                OnUnrecorded     = $producer.OnUnrecorded
                ToolchainId      = $toolchain
                DeclarationsPath = $producer.DeclarationsPath
            }
        }
    }

    $doc = $producer.Record
    if ($null -eq $doc) {
        return [pscustomobject]@{
            Scope = $Scope; State = 'Unrecorded'; Reason = [string]$producer.ReadReason; MissingSide = 'recorded'
            RecordedDigest = ''; CurrentDigest = ''; ChangedCount = 0; Changed = @()
            RecordedGeneration = ''; CurrentGeneration = ''; SameGeneration = $false; Reproducible = 'unavailable'
            Evidence = @(('期望写者=烘焙；路径={0}' -f $producer.RecordPath)); RecordPath = $producer.RecordPath
        }
    }

    # 程序集级判定（I2）：只判本工程引用的程序集；空集 = ⊥（不判，禁当 pass）。
    $scopeFallbackNote = ''
    if ($null -ne $Assemblies) {
        $scoped = Test-ProvenanceAssemblyScope -Record $doc -Assemblies @($Assemblies) -RepoRoot $RepoRoot
        if ($scoped.Known) {
            return [pscustomobject]@{
                Scope = $Scope; State = $(if ($scoped.Fresh) { 'Fresh' } else { 'Stale' })
                Reason = [string]$scoped.Reason; MissingSide = $(if ($scoped.Fresh) { 'recorded' } else { 'current' })
                RecordedDigest = ''; CurrentDigest = ''; ChangedCount = @($scoped.Changed).Count; Changed = @($scoped.Changed)
                RecordedGeneration = [string]$producer.Generation; CurrentGeneration = ''; SameGeneration = [bool]$scoped.Fresh
                Reproducible = 'unavailable'
                Evidence = @(('assemblies=[{0}]；未登记=[{1}]' -f (@($Assemblies) -join ','), (@($scoped.Unrecorded) -join ',')))
                RecordPath = $producer.RecordPath
            }
        }
        if ([string]$scoped.Reason -eq 'assemblies-empty') {
            return [pscustomobject]@{
                Scope = $Scope; State = 'Unrecorded'; Reason = 'assemblies-empty'; MissingSide = 'recorded'
                RecordedDigest = ''; CurrentDigest = ''; ChangedCount = 0; Changed = @()
                RecordedGeneration = [string]$producer.Generation; CurrentGeneration = ''; SameGeneration = $false
                Reproducible = 'unavailable'
                Evidence = @('空引用集 ⇒ 新鲜度不判（⊥，不是 pass；回执须标 bakeAssemblies=[]）')
                RecordPath = $producer.RecordPath
            }
        }
        # 记录未按程序集登记（旧记录）⇒ 回落整区口径（兼容），但须可见化，禁静默降级。
        $scopeFallbackNote = ('程序集表不可用（{0}）⇒ 回落整区判定' -f [string]$scoped.Reason)
    }

    $inputRel = @()
    if ($null -ne $doc.PSObject.Properties['inputs']) { $inputRel = @($doc.inputs) }
    elseif ($null -ne $doc.PSObject.Properties['inputFiles']) { $inputRel = @($doc.inputFiles) }
    $inputRel = @($inputRel | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })

    $currentInput = ''
    if ($inputRel.Count -gt 0) {
        $abs = foreach ($rel in $inputRel) {
            Join-Path $RepoRoot ([string]$rel).Replace('/', '\')
        }
        $currentInput = if ([string]::IsNullOrWhiteSpace($IndexPath)) {
            Get-ProvenanceDigest -BasePath $RepoRoot -Path @($abs)
        }
        else {
            Get-ProvenanceIndexedDigest -BasePath $RepoRoot -Path @($abs) -IndexPath $IndexPath -FullHash:$FullHash
        }
    }
    $currentGeneration = Get-GenerationIdentityHash -SourceDigest $currentInput -Configuration $Configuration -ToolchainId $toolchain

    $judge = Test-GenerationJudge -Role 'SourceToProduct' -Record $doc `
        -RecordPath $producer.RecordPath -CurrentProvider ($RepoRoot + '::inputs') `
        -RecordedGeneration ([string]$producer.Generation) -CurrentGeneration $currentGeneration `
        -RecordState ([string]$read.State) -TotalCount $inputRel.Count

    return [pscustomobject]@{
        Scope = $Scope; State = $judge.State; Reason = $judge.Reason; MissingSide = $judge.MissingSide
        RecordedDigest = [string]$producer.Generation; CurrentDigest = $currentGeneration
        RecordedGeneration = $judge.RecordedGeneration; CurrentGeneration = $judge.CurrentGeneration
        SameGeneration = $judge.SameGeneration; Reproducible = $judge.Reproducible
        ChangedCount = $judge.ChangedCount; Changed = @($judge.Changed)
        Evidence = @(if (-not [string]::IsNullOrWhiteSpace($scopeFallbackNote)) { $scopeFallbackNote }); RecordPath = $producer.RecordPath
    }
}

function Invoke-ProvenanceSelfTest {
    <#
    .SYNOPSIS
        判据自证：摘要稳定性 + 世代身份 + 四态 + 可复现性 + N2b 负对照。
    .OUTPUTS
        { Passed; Failed; Cases[] }
    #>
    param([string]$FixtureRoot = '')

    $cases = [System.Collections.Generic.List[object]]::new()
    $ownFixture = [string]::IsNullOrWhiteSpace($FixtureRoot)
    $root = if ($ownFixture) { Join-Path ([System.IO.Path]::GetTempPath()) ('generation-selftest-' + [guid]::NewGuid().ToString('N')) } else { $FixtureRoot }
    if (-not (Test-Path -LiteralPath $root)) { New-Item -ItemType Directory -Path $root -Force | Out-Null }

    function Add-ProvenanceCase([string]$Id, [bool]$Ok, [string]$Note) {
        $cases.Add([pscustomobject]@{ Id = $Id; Ok = $Ok; Note = $Note })
    }

    try {
        $dirA = Join-Path $root 'a'
        $dirB = Join-Path $root 'b'
        foreach ($d in @($dirA, $dirB)) { if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null } }
        [System.IO.File]::WriteAllText((Join-Path $dirA 'x.dll'), 'alpha')
        [System.IO.File]::WriteAllText((Join-Path $dirB 'x.dll'), 'alpha')

        # D1 摘要只由内容决定：同内容同摘要（相对路径基准不同也必须相同）。
        $dA = Get-ProvenanceDigest -BasePath $dirA
        $dB = Get-ProvenanceDigest -BasePath $dirB
        Add-ProvenanceCase 'D1-same-content-same-digest' ([bool]($dA -and $dA -eq $dB)) "a=$dA b=$dB"

        # D2 负对照：内容变化必换摘要。
        [System.IO.File]::WriteAllText((Join-Path $dirB 'x.dll'), 'beta')
        $dB2 = Get-ProvenanceDigest -BasePath $dirB
        Add-ProvenanceCase 'D2-content-change-changes-digest' ([bool]($dA -ne $dB2)) "a=$dA b2=$dB2"

        # D3 不读时间戳：只改 mtime 摘要不变。
        [System.IO.File]::WriteAllText((Join-Path $dirB 'x.dll'), 'alpha')
        (Get-Item -LiteralPath (Join-Path $dirB 'x.dll')).LastWriteTimeUtc = [DateTime]::UtcNow.AddDays(2)
        $dB3 = Get-ProvenanceDigest -BasePath $dirB
        Add-ProvenanceCase 'D3-mtime-ignored' ([bool]($dA -eq $dB3)) "a=$dA b3=$dB3"

        # I1..I3 内容索引：与全量摘要逐字一致；内容变化必换摘要（索引只加速，不承担判定）。
        $indexPath = Join-Path $root 'index.json'
        $indexed1 = Get-ProvenanceIndexedDigest -BasePath $dirB -Path @(Join-Path $dirB 'x.dll') -IndexPath $indexPath
        Add-ProvenanceCase 'I1-indexed-equals-full' ([bool]($indexed1 -and $indexed1 -eq $dB3)) "indexed=$indexed1 full=$dB3"
        [System.IO.File]::WriteAllText((Join-Path $dirB 'x.dll'), 'gamma')
        $indexed2 = Get-ProvenanceIndexedDigest -BasePath $dirB -Path @(Join-Path $dirB 'x.dll') -IndexPath $indexPath
        Add-ProvenanceCase 'I2-indexed-change-detected' ([bool]($indexed2 -ne $indexed1)) "i1=$indexed1 i2=$indexed2"
        $indexed3 = Get-ProvenanceIndexedDigest -BasePath $dirB -Path @(Join-Path $dirB 'x.dll') -IndexPath $indexPath -FullHash
        Add-ProvenanceCase 'I3-fullhash-equals-indexed' ([bool]($indexed3 -eq $indexed2)) "i2=$indexed2 i3=$indexed3"

        # G1..G3 世代身份：同源同配置同工具链 ⇒ 同代；配置/工具链变 ⇒ 换代。
        $src = 'src-digest-1'
        $g1 = Get-GenerationIdentityHash -SourceDigest $src -Configuration 'Debug' -ToolchainId 'sdk:1.0'
        $g2 = Get-GenerationIdentityHash -SourceDigest $src -Configuration 'Debug' -ToolchainId 'sdk:1.0'
        Add-ProvenanceCase 'G1-generation-stable' ([bool]($g1 -and $g1 -eq $g2)) "g1=$g1 g2=$g2"
        $g3 = Get-GenerationIdentityHash -SourceDigest $src -Configuration 'Release' -ToolchainId 'sdk:1.0'
        Add-ProvenanceCase 'G2-configuration-in-identity' ([bool]($g1 -ne $g3)) "debug=$g1 release=$g3"
        $g4 = Get-GenerationIdentityHash -SourceDigest $src -Configuration 'Debug' -ToolchainId 'sdk:2.0'
        Add-ProvenanceCase 'G3-toolchain-in-identity' ([bool]($g1 -ne $g4)) "sdk1=$g1 sdk2=$g4"

        # N2b-1 只改 mtime ⇒ SameGen 仍真。
        $n1 = Test-GenerationJudge -Role 'SourceToProduct' -RecordedGeneration $g1 -CurrentGeneration $g1 -RecordPath 'rec' -CurrentProvider 'now'
        Add-ProvenanceCase 'N2b-1-mtime-only-same-generation' ([bool]($n1.State -eq 'Fresh' -and $n1.SameGeneration)) "state=$($n1.State)"

        # N2b-2 改内容 ⇒ 世代变 ⇒ SameGen 变假（源摘要变）。
        $g5 = Get-GenerationIdentityHash -SourceDigest 'src-digest-2' -Configuration 'Debug' -ToolchainId 'sdk:1.0'
        $n2 = Test-GenerationJudge -Role 'SourceToProduct' -RecordedGeneration $g1 -CurrentGeneration $g5 -RecordPath 'rec' -CurrentProvider 'now'
        Add-ProvenanceCase 'N2b-2-content-change-stale' ([bool]($n2.State -eq 'Stale' -and -not $n2.SameGeneration)) "state=$($n2.State)"

        # N2b-3 同源世代两次构建字节不同 ⇒ SameGen 真 ∧ Reproducible=false（独立可见）。
        $record3 = [pscustomobject]@{ generation = $g1; artifacts = [ordered]@{ a = 'aa'; b = 'bb' } }
        $current3 = [ordered]@{ a = 'aa'; b = 'cc' }
        $n3 = Test-GenerationJudge -Role 'SourceToProduct' -Record $record3 -RecordedGeneration $g1 -CurrentGeneration $g1 `
            -RecordPath 'rec' -CurrentProvider 'now' -CurrentArtifacts $current3
        Add-ProvenanceCase 'N2b-3-artifact-drift-not-identity' ([bool]($n3.State -eq 'Fresh' -and $n3.SameGeneration -and $n3.Reproducible -eq $false -and @($n3.ArtifactDrift) -contains 'b')) `
            "state=$($n3.State) repro=$($n3.Reproducible) drift=$(@($n3.ArtifactDrift) -join ',')"

        # N2b-5 记录与当前解析到同一 provider ⇒ Degenerate（拒绝出结论）。
        $n5 = Test-GenerationJudge -Role 'ProductToConsumed' -RecordedGeneration $g1 -CurrentGeneration $g1 `
            -RecordPath 'same' -CurrentProvider 'same'
        Add-ProvenanceCase 'N2b-5-same-provider-degenerate' ([bool]($n5.State -eq 'Degenerate')) "state=$($n5.State)"

        # N2b-6 旧 consumed-v1 ⇒ legacy 可读 + 逐件摘要可无损迁移（不折算世代）。
        $legacyDir = Join-Path $root 'legacy'
        if (-not (Test-Path -LiteralPath $legacyDir)) { New-Item -ItemType Directory -Path $legacyDir -Force | Out-Null }
        $legacyPath = Join-Path $legacyDir 'x.consumed.json'
        Write-ProvenanceRecord -Path $legacyPath -Record ([ordered]@{
            schema = 'consumed-v1'; assembly = 'x'
            buildId = 'b-legacy'
            upstream = @([ordered]@{ scope = 'p'; digest = ('0' * 64); buildId = 'b-up' })
            deps = [ordered]@{ 'Up.A' = [ordered]@{ path = 'Up.A.dll'; sha256 = ('a' * 64) } }
        })
        $legacyRead = Read-GenerationRecord -Path $legacyPath -Kind consumed
        $legacyMigrated = ConvertFrom-LegacyConsumedRecord -Document $legacyRead.Document
        Add-ProvenanceCase 'N2b-6-v1-legacy-migratable' ([bool](
                $legacyRead.State -eq 'legacy' -and $null -ne $legacyMigrated -and
                [string]$legacyMigrated.schema -eq (Get-GenerationRecordSchema -Kind consumed) -and
                [string]$legacyMigrated.linked['Up.A'] -eq ('a' * 64) -and
                [string]::IsNullOrWhiteSpace([string]$legacyMigrated.generation))) `
            "readState=$($legacyRead.State) linked=$($legacyMigrated.linked.Count) gen=''"

        # N2b-7 域换代但逐件摘要相同 ⇒ Fresh（不因整域换代而重建；消 ANTI-BLAST-TOLERANCE 式全量）。
        $rec7 = [pscustomobject]@{ linked = [ordered]@{ 'Up.A' = 'aa'; 'Up.B' = 'bb' } }
        $cur7 = [ordered]@{ 'Up.A' = 'aa'; 'Up.B' = 'bb'; 'Up.C' = 'cc' }
        $n7 = Test-GenerationJudge -Role 'ProductToConsumed' -Record $rec7 -CurrentArtifacts $cur7 `
            -RecordedGeneration $g1 -CurrentGeneration $g5 -RecordPath 'rec' -CurrentProvider 'now'
        Add-ProvenanceCase 'N2b-7-domain-changed-artifacts-same-fresh' ([bool]($n7.State -eq 'Fresh' -and -not $n7.SameGeneration)) `
            "state=$($n7.State) reason=$($n7.Reason) sameGen=$($n7.SameGeneration)"

        # N2b-8 一件字节变 ⇒ Stale 且只点名该件（精确到程序集，非整域）。
        $cur8 = [ordered]@{ 'Up.A' = 'aa'; 'Up.B' = 'bX'; 'Up.C' = 'cc' }
        $n8 = Test-GenerationJudge -Role 'ProductToConsumed' -Record $rec7 -CurrentArtifacts $cur8 `
            -RecordedGeneration $g1 -CurrentGeneration $g1 -RecordPath 'rec' -CurrentProvider 'now'
        Add-ProvenanceCase 'N2b-8-one-artifact-changed-stale' ([bool](
                $n8.State -eq 'Stale' -and [string]$n8.Reason -like 'artifact-changed*' -and
                [string]$n8.Reason -like '*upstream-artifacts-absent*' -and
                @($n8.Changed) -contains 'Up.B' -and @($n8.Changed) -notcontains 'Up.A')) `
            "state=$($n8.State) reason=$($n8.Reason) changed=$(@($n8.Changed) -join ',')"

        # N2b-9 上游不再产出记录侧某件 ⇒ Unrecorded（⊥ 可见，禁当 Fresh）。
        $cur9 = [ordered]@{ 'Up.A' = 'aa' }
        $rec9 = [pscustomobject]@{
            linked            = [ordered]@{ 'Up.A' = 'aa'; 'Up.B' = 'bb' }
            upstreamArtifacts = [ordered]@{ 'Up.A' = 'aa'; 'Up.B' = 'bb' }
        }
        $n9 = Test-GenerationJudge -Role 'ProductToConsumed' -Record $rec9 -CurrentArtifacts $cur9 `
            -RecordedGeneration $g1 -CurrentGeneration $g1 -RecordPath 'rec' -CurrentProvider 'now'
        Add-ProvenanceCase 'N2b-9-upstream-artifact-missing-unrecorded' ([bool](
                $n9.State -eq 'Unrecorded' -and $n9.Reason -eq 'upstream-artifact-missing')) `
            "state=$($n9.State) reason=$($n9.Reason)"

        # N2b-11 记录侧非上游件（BCL/NuGet）⇒ OutOfScope，不参与身份（禁假 Stale/假 Unrecorded）。
        $rec11 = [pscustomobject]@{ linked = [ordered]@{ 'Up.A' = 'aa'; 'mscorlib' = 'x'; 'OpenAI' = 'y' } }
        $cur11 = [ordered]@{ 'Up.A' = 'aa'; 'Up.B' = 'bb' }
        $c11 = Compare-ConsumedArtifacts -Record $rec11 -CurrentArtifacts $cur11
        $n11 = Test-GenerationJudge -Role 'ProductToConsumed' -Record $rec11 -CurrentArtifacts $cur11 `
            -RecordedGeneration $g1 -CurrentGeneration $g1 -RecordPath 'rec' -CurrentProvider 'now'
        Add-ProvenanceCase 'N2b-11-out-of-scope-ignored' ([bool](
                $n11.State -eq 'Fresh' -and @($c11.OutOfScope) -contains 'mscorlib' -and @($c11.Missing).Count -eq 0)) `
            "state=$($n11.State) oos=$(@($c11.OutOfScope) -join ',')"

        # N2b-12 ⊥ 可见化（E-12）：记录无 upstreamArtifacts 且未注入上游域 ⇒ Reason 自述缺域（禁静默弱化）。
        $rec12 = [pscustomobject]@{ linked = [ordered]@{ 'Up.A' = 'aa' } }
        $cur12 = [ordered]@{ 'Up.A' = 'bb' }
        $n12 = Test-GenerationJudge -Role 'ProductToConsumed' -Record $rec12 -CurrentArtifacts $cur12 `
            -RecordedGeneration $g1 -CurrentGeneration $g1 -RecordPath 'rec' -CurrentProvider 'now'
        Add-ProvenanceCase 'N2b-12-upstream-absent-visible' ([bool](
                $n12.State -eq 'Stale' -and [string]$n12.Reason -like '*upstream-artifacts-absent*')) `
            "state=$($n12.State) reason=$($n12.Reason)"

        # N2b-13 注入上游域 ⇒ 记录侧缺件判 Missing（旧 sidecar 不再静默按「超出上游域」处理）。
        $rec13 = [pscustomobject]@{ linked = [ordered]@{ 'Up.A' = 'aa'; 'Up.B' = 'bb' } }
        $cur13 = [ordered]@{ 'Up.A' = 'aa' }
        $up13 = [ordered]@{ 'Up.A' = 'aa'; 'Up.B' = 'bb' }
        $n13 = Test-GenerationJudge -Role 'ProductToConsumed' -Record $rec13 -CurrentArtifacts $cur13 -UpstreamArtifacts $up13 `
            -RecordedGeneration $g1 -CurrentGeneration $g1 -RecordPath 'rec' -CurrentProvider 'now'
        Add-ProvenanceCase 'N2b-13-injected-domain-recovers-missing' ([bool](
                $n13.State -eq 'Unrecorded' -and [string]$n13.Reason -like 'upstream-artifact-missing*' -and
                [string]$n13.Reason -notlike '*upstream-artifacts-absent*')) `
            "state=$($n13.State) reason=$($n13.Reason)"

        # N2b-14 零消费字段已删（R-02）：比对结果不得再有 Unchanged（观测字段不得冒充判据）。
        $cmp14 = Compare-ConsumedArtifacts -Record $rec13 -CurrentArtifacts $cur13 -UpstreamArtifacts $up13
        Add-ProvenanceCase 'N2b-14-no-unchanged-field' ([bool]($null -eq $cmp14.PSObject.Properties['Unchanged'])) `
            "fields=$((@($cmp14.PSObject.Properties.Name)) -join ',')"

        # N3-1/2/3 表比对单一实现（D-03）：Union 看双侧差异 / LeftOnly 只计左侧缺键 / 空侧不可判。
        $mapRef = [ordered]@{ 'A' = '1'; 'B' = '2' }
        $mapCand = [ordered]@{ 'A' = '1'; 'C' = '3' }
        $mapUnion = Compare-ArtifactMaps -Reference $mapRef -Candidate $mapCand -Symmetry 'Union'
        Add-ProvenanceCase 'N3-1-union-three-way' ([bool](
                $mapUnion.Known -and @($mapUnion.Missing) -contains 'B' -and @($mapUnion.Extra) -contains 'C' -and
                @($mapUnion.Changed).Count -eq 0)) `
            "missing=$(@($mapUnion.Missing) -join ',') extra=$(@($mapUnion.Extra) -join ',')"
        $mapLeft = Compare-ArtifactMaps -Reference $mapRef -Candidate $mapCand -Symmetry 'LeftOnly'
        Add-ProvenanceCase 'N3-2-left-only-ignores-extra' ([bool](
                @($mapLeft.Missing) -contains 'B' -and @($mapLeft.Extra).Count -eq 0 -and @($mapLeft.Changed).Count -eq 0)) `
            "missing=$(@($mapLeft.Missing) -join ',') extra=$(@($mapLeft.Extra) -join ',')"
        $mapUnknown = Compare-ArtifactMaps -Reference $null -Candidate $mapCand
        Add-ProvenanceCase 'N3-3-empty-side-unknown' ([bool](-not $mapUnknown.Known)) "known=$($mapUnknown.Known)"

        # N4-1 域声明恢复 Missing（R-04）：记录仅有 artifactsDigest（无内联表）时，linked−current 仍判「上游已移除」。
        $recR04 = [pscustomobject]@{
            linked   = [ordered]@{ 'Up.A' = 'aa'; 'Up.Z' = 'zz' }
            upstream = [ordered]@{ scope = 'p'; generation = $g1; buildId = 'b1'; artifactCount = 2; artifactsDigest = 'deadbeef' }
        }
        $cmpR04 = Compare-ConsumedArtifacts -Record $recR04 -CurrentArtifacts ([ordered]@{ 'Up.Z' = 'zz' })
        Add-ProvenanceCase 'N4-1-domain-digest-keeps-missing' ([bool](
                [bool]$cmpR04.UpstreamScopeKnown -and @($cmpR04.Missing) -contains 'Up.A' -and
                @($cmpR04.OutOfScope).Count -eq 0)) `
            "missing=$(@($cmpR04.Missing) -join ',') oos=$(@($cmpR04.OutOfScope) -join ',')"

        # N2b-10 无逐件表（两侧皆空）⇒ 退回世代粗判（不静默 Fresh）。
        $n10 = Test-GenerationJudge -Role 'ProductToConsumed' -Record ([pscustomobject]@{ linked = [ordered]@{} }) `
            -RecordedGeneration $g1 -CurrentGeneration $g5 -RecordPath 'rec' -CurrentProvider 'now'
        Add-ProvenanceCase 'N2b-10-no-artifacts-falls-back-to-generation' ([bool]($n10.State -eq 'Stale' -and $n10.Reason -eq 'generation-mismatch')) `
            "state=$($n10.State) reason=$($n10.Reason)"

        # AS1..AS5 程序集级新鲜度（I2）：只判被引用的程序集；不相关程序集陈旧不得判红。
        $scopeRepo = Join-Path $root 'scoperepo'
        $scopeProjA = Join-Path $scopeRepo 'Frame\KernelArea\A'
        $scopeProjB = Join-Path $scopeRepo 'Frame\KernelArea\B'
        foreach ($d in @($scopeProjA, $scopeProjB)) {
            if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
        }
        $fileA = Join-Path $scopeProjA 'A.cs'
        $fileB = Join-Path $scopeProjB 'B.cs'
        [IO.File]::WriteAllText($fileA, 'class A {}')
        [IO.File]::WriteAllText($fileB, 'class B {}')
        $recScope = [pscustomobject]@{
            assemblies = [ordered]@{
                A = [pscustomobject]@{ inputs = @((Get-ProvenanceRelativePath -BasePath $scopeRepo -FullPath $fileA)); sourceDigest = (Get-ProvenanceDigest -BasePath $scopeRepo -Path @($fileA)) }
                B = [pscustomobject]@{ inputs = @((Get-ProvenanceRelativePath -BasePath $scopeRepo -FullPath $fileB)); sourceDigest = (Get-ProvenanceDigest -BasePath $scopeRepo -Path @($fileB)) }
            }
        }
        $as1 = Test-ProvenanceAssemblyScope -Record $recScope -Assemblies @('A') -RepoRoot $scopeRepo
        Add-ProvenanceCase 'AS1-scoped-fresh' ([bool]($as1.Known -and $as1.Fresh)) "known=$($as1.Known) reason=$($as1.Reason)"
        [IO.File]::WriteAllText($fileA, 'class A { int x; }')
        $as2 = Test-ProvenanceAssemblyScope -Record $recScope -Assemblies @('A') -RepoRoot $scopeRepo
        Add-ProvenanceCase 'AS2-referenced-stale' ([bool]($as2.Known -and -not $as2.Fresh -and @($as2.Changed) -contains 'A')) "reason=$($as2.Reason)"
        $as3 = Test-ProvenanceAssemblyScope -Record $recScope -Assemblies @('B') -RepoRoot $scopeRepo
        Add-ProvenanceCase 'AS3-unrelated-change-not-red' ([bool]($as3.Known -and $as3.Fresh)) "reason=$($as3.Reason)"
        $as4 = Test-ProvenanceAssemblyScope -Record $recScope -Assemblies @() -RepoRoot $scopeRepo
        Add-ProvenanceCase 'AS4-empty-set-not-judged' ([bool](-not $as4.Known -and $as4.Reason -eq 'assemblies-empty')) "reason=$($as4.Reason)"
        $as5 = Test-ProvenanceAssemblyScope -Record ([pscustomobject]@{ generation = $g1 }) -Assemblies @('A') -RepoRoot $scopeRepo
        Add-ProvenanceCase 'AS5-legacy-falls-back' ([bool](-not $as5.Known -and $as5.Reason -eq 'assemblies-not-recorded')) "reason=$($as5.Reason)"

        # R1/R2 记录读写往返 + 缺字段不可解析。
        $recordPath = Join-Path $root 'record.json'
        Write-ProvenanceRecord -Path $recordPath -Record ([ordered]@{
            schema = (Get-GenerationRecordSchema -Kind generation); scope = 'selftest'; generation = $g1; sourceDigest = $src
            buildId = 'b1'; toolchain = 'sdk:1.0'; artifacts = [ordered]@{}; inputs = @()
        })
        $readBack = Read-GenerationRecord -Path $recordPath -Kind generation
        Add-ProvenanceCase 'R1-record-roundtrip' ([bool]($readBack.State -eq 'ok' -and [string]$readBack.Document.generation -eq $g1)) 'write/read'
        $missingField = Read-ProvenanceRecord -Path $recordPath -Schema (Get-GenerationRecordSchema -Kind generation) -RequiredField @('outputDigest')
        Add-ProvenanceCase 'R2-missing-field-null' ([bool]($null -eq $missingField)) '缺字段必须 $null'

        # R3/R4 legacy 迁移单点（D-05）：可迁移 ⇒ ok+Legacy；不可迁移 ⇒ 仍 legacy（⊥，禁产伪记录）。
        $legacyPath = Join-Path $root 'legacy.consumed.json'
        [ordered]@{
            schema = 'consumed-v1'; assembly = 'x'; buildId = 'b1'
            deps = [ordered]@{ 'Up.A' = [ordered]@{ path = 'a.dll'; sha256 = 'aa' } }
            upstream = @([ordered]@{ scope = 'p'; digest = 'd' })
        } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $legacyPath -Encoding UTF8
        $legacyRead = Read-GenerationRecord -Path $legacyPath -Kind consumed -MigrateLegacy
        Add-ProvenanceCase 'R3-legacy-migrated' ([bool](
                [string]$legacyRead.State -eq 'ok' -and [bool]$legacyRead.Legacy -and
                [string]$legacyRead.Document.linked['Up.A'] -eq 'aa')) `
            "state=$($legacyRead.State) reason=$($legacyRead.Reason)"
        $barePath = Join-Path $root 'legacy-bare.consumed.json'
        [ordered]@{ schema = 'consumed-v1'; assembly = 'x'; buildId = 'b1'; upstream = @() } |
            ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $barePath -Encoding UTF8
        $bareRead = Read-GenerationRecord -Path $barePath -Kind consumed -MigrateLegacy
        Add-ProvenanceCase 'R4-legacy-unmigratable' ([bool](
                [string]$bareRead.State -eq 'legacy' -and [bool]$bareRead.Legacy)) `
            "state=$($bareRead.State) reason=$($bareRead.Reason)"

        # A1..A3 对齐判据（声明驱动）正/负对照：同代 ⇒ Fresh；换代 ⇒ Stale；删记录 ⇒ Unrecorded。
        $prodDir = Join-Path $root 'prod'
        $consDir = Join-Path $root 'cons'
        foreach ($d in @($prodDir, $consDir)) { if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null } }
        $declPath = Join-Path $root 'ProvenanceSets.props'
        $decl = @"
<Project>
  <ItemGroup>
    <ProvenanceScope Include="p" Role="Producer">
      <OutputRoot>$(Join-Path $root 'prod')</OutputRoot>
      <Record>provenance.json</Record>
      <OnUnrecorded>Fail</OnUnrecorded>
    </ProvenanceScope>
    <ProvenanceScope Include="c" Role="Consumer" Upstream="p">
      <ProductRoot>$(Join-Path $root 'cons')</ProductRoot>
      <RecordGlob>*.consumed.json</RecordGlob>
      <ConsumersFrom>BuildTargetMap</ConsumersFrom>
      <OnUnrecorded>Fail</OnUnrecorded>
    </ProvenanceScope>
  </ItemGroup>
</Project>
"@
        [System.IO.File]::WriteAllText($declPath, $decl)
        Write-ProvenanceRecord -Path (Join-Path $prodDir 'provenance.json') -Record ([ordered]@{
            schema = (Get-GenerationRecordSchema -Kind generation); scope = 'p'; generation = $g1; sourceDigest = $src
            buildId = 'b1'; toolchain = 'sdk:1.0'; artifacts = [ordered]@{}; inputs = @()
        })
        $consPath = Join-Path $consDir 'x.consumed.json'
        Write-ProvenanceRecord -Path $consPath -Record ([ordered]@{
            schema = (Get-GenerationRecordSchema -Kind consumed); assembly = 'x'; generation = $g1
            upstream = [ordered]@{ scope = 'p'; generation = $g1; buildId = 'b1' }; linked = [ordered]@{}
        })
        $aligned = Test-ProvenanceConsumerAlignment -DeclarationsPath $declPath -RepoRoot $root
        Add-ProvenanceCase 'A1-alignment-fresh' ([bool](@($aligned.Rows | Where-Object { $_.State -eq 'Fresh' }).Count -ge 1)) '同代 ⇒ Fresh'
        Write-ProvenanceRecord -Path $consPath -Record ([ordered]@{
            schema = (Get-GenerationRecordSchema -Kind consumed); assembly = 'x'; generation = $g5
            upstream = [ordered]@{ scope = 'p'; generation = $g5; buildId = 'b1' }; linked = [ordered]@{}
        })
        $staleAlign = Test-ProvenanceConsumerAlignment -DeclarationsPath $declPath -RepoRoot $root
        Add-ProvenanceCase 'A2-alignment-stale' ([bool](@($staleAlign.Rows | Where-Object { $_.State -eq 'Stale' }).Count -ge 1)) '换代 ⇒ Stale'
        Remove-Item -LiteralPath $consPath -Force
        $unrecordedAlign = Test-ProvenanceConsumerAlignment -DeclarationsPath $declPath -RepoRoot $root
        Add-ProvenanceCase 'A3-alignment-unrecorded' ([bool](@($unrecordedAlign.Rows | Where-Object { $_.State -eq 'Unrecorded' }).Count -ge 1)) '无记录 ⇒ Unrecorded'
    }
    finally {
        if ($ownFixture -and (Test-Path -LiteralPath $root)) { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
    }

    $failed = @($cases | Where-Object { -not $_.Ok })
    return [pscustomobject]@{
        Passed = ($failed.Count -eq 0)
        Failed = $failed.Count
        Cases  = @($cases)
    }
}

Export-ModuleMember -Function Test-GenerationReproducible, Compare-ConsumedArtifacts, Compare-ArtifactMaps, Resolve-ConsumedDrift, Test-GenerationJudge, Get-ProvenanceScopes,
    Get-ProvenanceScopeTargetMap, Resolve-ProvenanceDeclaredPath, Get-ProvenanceScopeId, Get-ProvenanceProducerTable, Test-ProvenanceConsumerAlignment,
    Test-ProvenanceLoadGroupAlignment,
    Test-ProvenanceSourceToProduct, Test-ProvenanceAssemblyScope, Invoke-ProvenanceSelfTest
