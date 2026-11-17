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

Import-Module (Join-Path $PSScriptRoot 'Identity.psm1') -Force -Global -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'Records.psm1') -Force -Global -DisableNameChecking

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

    $toTable = {
        param($artifacts)
        $table = @{}
        if ($null -eq $artifacts) { return $table }
        if ($artifacts -is [System.Collections.IDictionary]) {
            foreach ($k in @($artifacts.Keys)) { $table[[string]$k] = [string]$artifacts[$k] }
            return $table
        }
        foreach ($p in @($artifacts.PSObject.Properties)) { $table[[string]$p.Name] = [string]$p.Value }
        return $table
    }

    $a = & $toTable $Recorded
    $b = & $toTable $Current
    if ($a.Count -eq 0 -or $b.Count -eq 0) { return [pscustomobject]@{ Known = $false; Same = $null; Drift = @() } }

    $drift = [System.Collections.Generic.List[string]]::new()
    foreach ($name in @(($a.Keys + $b.Keys) | Sort-Object -Unique)) {
        $left = [string]$a[$name]
        $right = [string]$b[$name]
        if (-not [string]::Equals($left, $right, [System.StringComparison]::OrdinalIgnoreCase)) { $drift.Add([string]$name) }
    }
    return [pscustomobject]@{ Known = $true; Same = ($drift.Count -eq 0); Drift = @($drift) }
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
        [ValidateSet('ok', 'legacy', 'missing', 'unparsable', 'schema-unsupported')][string]$RecordState = 'ok',
        [AllowEmptyCollection()][string[]]$Changed = @(),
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
        $scopes.Add([pscustomobject]@{
            Scope         = [string]$node.Include
            Role          = [string]$node.Role
            # 域 → 构建目标（可空）：构建编排据此把「陈旧域」收敛为可执行的窄集，不靠域名字面相等。
            BuildTarget   = [string]$node.BuildTarget
            OutputRoot    = [string]$node.OutputRoot
            ProductRoot   = [string]$node.ProductRoot
            Upstream      = [string]$node.Upstream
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
        if ([string]::IsNullOrWhiteSpace($c.Upstream)) { continue }
        if ($Scope.Count -gt 0 -and ($Scope -notcontains $c.Scope)) { continue }

        $productRoot = Resolve-ProvenanceDeclaredPath -RepoRoot $RepoRoot -Path $c.ProductRoot -Configuration $Configuration
        $glob = if ([string]::IsNullOrWhiteSpace($c.RecordGlob)) { '*.consumed.json' } else { $c.RecordGlob }
        $records = @()
        if (-not [string]::IsNullOrWhiteSpace($productRoot) -and (Test-Path -LiteralPath $productRoot)) {
            $records = @(Get-ChildItem -LiteralPath $productRoot -Filter $glob -File -Recurse -ErrorAction SilentlyContinue | Sort-Object FullName)
        }

        if ($records.Count -eq 0) {
            $producer = $producers[$c.Upstream]
            $rows.Add([pscustomobject]@{
                Scope = $c.Scope; Name = $c.Scope; RecordPath = $productRoot
                State = 'Unrecorded'; Reason = 'no-consumed-record'; MissingSide = 'recorded'
                RecordedDigest = ''; CurrentDigest = $(if ($producer) { [string]$producer.Generation } else { '' })
                RecordedGeneration = ''; CurrentGeneration = $(if ($producer) { [string]$producer.Generation } else { '' })
                Reproducible = 'unavailable'
                Evidence = @(('期望写者=消费方构建（{0}）; 声明面={1}' -f $glob, $DeclarationsPath))
            })
            continue
        }

        foreach ($rec in $records) {
            $read = Read-GenerationRecord -Path $rec.FullName -Kind consumed
            if ([string]$read.State -eq 'schema-unsupported') {
                $producer = $producers[$c.Upstream]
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
            if ([string]$read.State -ne 'ok') {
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

                $judge = Test-GenerationJudge -Role 'ProductToConsumed' -Record $doc `
                    -RecordPath $rec.FullName -CurrentProvider $producer.RecordPath `
                    -RecordedGeneration ([string]$up.generation) -CurrentGeneration ([string]$producer.Generation) `
                    -RecordState 'ok'
                $rows.Add([pscustomobject]@{
                    Scope = $c.Scope; Name = [string]$doc.assembly; RecordPath = $rec.FullName
                    State = $judge.State; Reason = $judge.Reason; MissingSide = $judge.MissingSide
                    RecordedDigest = $judge.RecordedDigest; CurrentDigest = $judge.CurrentDigest
                    RecordedGeneration = $judge.RecordedGeneration; CurrentGeneration = $judge.CurrentGeneration
                    Reproducible = $judge.Reproducible
                    Evidence = @($judge.Changed | ForEach-Object { [string]$_ })
                })
            }
        }
    }

    return [pscustomobject]@{ Producers = $producers; Rows = @($rows) }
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
        [string]$ProvenancePath = ''
    )

    $toolchain = Get-GenerationToolchainId -RepoRoot $RepoRoot
    $producer = (Get-ProvenanceProducerTable -DeclarationsPath $DeclarationsPath -RepoRoot $RepoRoot -Configuration $Configuration)[$Scope]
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
        Evidence = @(); RecordPath = $producer.RecordPath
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

        # N2b-6 旧 consumed-v1 ⇒ 显式 Unrecorded schema-v1-unsupported（不猜）。
        $legacyDir = Join-Path $root 'legacy'
        if (-not (Test-Path -LiteralPath $legacyDir)) { New-Item -ItemType Directory -Path $legacyDir -Force | Out-Null }
        $legacyPath = Join-Path $legacyDir 'x.consumed.json'
        Write-ProvenanceRecord -Path $legacyPath -Record ([ordered]@{ schema = 'consumed-v1'; assembly = 'x'; upstream = @(); deps = [ordered]@{} })
        $legacyRead = Read-GenerationRecord -Path $legacyPath -Kind consumed
        $n6 = Test-GenerationJudge -Role 'ProductToConsumed' -RecordState ([string]$legacyRead.State)
        Add-ProvenanceCase 'N2b-6-v1-schema-unsupported' ([bool]($legacyRead.State -eq 'schema-unsupported' -and $n6.State -eq 'Unrecorded' -and $n6.Reason -eq 'schema-v1-unsupported')) `
            "readState=$($legacyRead.State) judge=$($n6.State)/$($n6.Reason)"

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

Export-ModuleMember -Function Test-GenerationReproducible, Test-GenerationJudge, Get-ProvenanceScopes,
    Get-ProvenanceScopeTargetMap, Resolve-ProvenanceDeclaredPath, Get-ProvenanceProducerTable, Test-ProvenanceConsumerAlignment,
    Test-ProvenanceSourceToProduct, Invoke-ProvenanceSelfTest
