#requires -Version 5.1
<#
.SYNOPSIS
    世代记录（Generation Records）—— 三类记录的读写与 schema 判定（唯一实现）。

.DESCRIPTION
    记录契约（B2b 冻结）：
      generation-v2  { schema, scope, generation, sourceDigest, buildId, toolchain, artifacts{name:sha256}, inputs[] }
      consumed-v3    { schema, assembly, generation, upstream[{scope,generation,buildId,record,artifactCount,artifactsDigest}], linked{name:sha256} }
      consumed-v2    { schema, assembly, generation, upstream{scope,generation,buildId}, linked{name:sha256} }  （读侧兼容一代）
      attestation-v1 { schema, buildId, loaded{name:sha256} }

    读侧只允许「读旧一版」：
      provenance-v1 以 legacy 返回，由调用方按同一身份函数折算世代；
      consumed-v1 以 legacy 返回，逐件摘要（deps）可无损搬成 linked（ConvertFrom-LegacyConsumedRecord），
      但 v1 的 upstream[].digest 是产物摘要、与 generation=H(sourceDigest,cfg,toolchain) 不同源 ⇒ 不折算
      （写入 legacyUpstreamDigest 作证据，generation 留空 ⇒ 判据必须走逐件分支）；
      consumed-v2 按单元素 upstream 列表读入（迁移不判红，一代兼容）。

    身份载体（C1）：消费方重建判据 = linked{name:sha256} 与上游 artifacts{name:sha256} 逐件比对；
    generation 降级为粗判与报告字段（域换代不等于逐件变）。
#>

$script:GenerationSchema = 'generation-v2'
$script:ConsumedSchema = 'consumed-v3'
$script:ConsumedSchemaV2 = 'consumed-v2'
$script:AttestationSchema = 'attestation-v1'
$script:LegacyProducerSchema = 'provenance-v1'
$script:LegacyConsumedSchema = 'consumed-v1'

function Get-GenerationRecordSchema {
    <#
    .SYNOPSIS
        记录 schema 常量（唯一来源；避免消费方另写一份字面量）。
    #>
    param([Parameter(Mandatory = $true)][ValidateSet('generation', 'consumed', 'attestation')][string]$Kind)

    switch ($Kind) {
        'generation' { return $script:GenerationSchema }
        'consumed' { return $script:ConsumedSchema }
        default { return $script:AttestationSchema }
    }
}

function Read-ProvenanceRecord {
    <#
    .SYNOPSIS
        读取并校验来源记录（缺文件/不可解析/缺字段/ schema 不符 ⇒ $null，不猜）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [string]$Schema = '',
        [string[]]$RequiredField = @()
    )

    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path)) { return $null }
    try { $doc = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { return $null }
    if ($null -eq $doc) { return $null }

    if (-not [string]::IsNullOrWhiteSpace($Schema) -and [string]$doc.schema -ne $Schema) { return $null }
    foreach ($field in @($RequiredField)) {
        if ($null -eq $doc.PSObject.Properties[$field]) { return $null }
    }
    return $doc
}

function Write-ProvenanceRecord {
    <#
    .SYNOPSIS
        原子写来源记录（临时文件 + 替换）；唯一写者约定由调用方保证（INV-P1）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Record
    )

    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }

    $json = ($Record | ConvertTo-Json -Depth 8) + "`n"
    $tmp = "$Path.tmp-" + [guid]::NewGuid().ToString('N')
    [System.IO.File]::WriteAllText($tmp, $json, (New-Object System.Text.UTF8Encoding($false)))
    # 覆盖写用 Move-Item -Force（原子替换；File.Replace 的 3 参重载在 pwsh 7 下对 null 备份名报 path empty）
    Move-Item -LiteralPath $tmp -Destination $Path -Force
}

function Read-GenerationRecord {
    <#
    .SYNOPSIS
        读取一代记录并给出 schema 状态（不猜、不折算）。
    .PARAMETER MigrateLegacy
        consumed-v1 ⇒ 就地折算为 v2 结构（`ConvertFrom-LegacyConsumedRecord`），State 归 ok 并置 `Legacy=$true`。
        不可迁移（无逐件摘要）⇒ 仍返回 legacy（⊥，禁产出伪记录）。
        D-05：迁移判定单点在此，调用方禁再写 `eq 'legacy'` 分支。
    .OUTPUTS
        { Kind; Path; State; Schema; Document; Reason; Legacy }
        State ∈ { ok, legacy, missing, unparsable, schema-unsupported }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][ValidateSet('generation', 'consumed', 'attestation')][string]$Kind,
        [switch]$MigrateLegacy
    )

    $result = [ordered]@{
        Kind     = $Kind
        Path     = $Path
        State    = 'missing'
        Schema   = ''
        Document = $null
        Reason   = 'missing'
        Legacy   = $false
    }

    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return [pscustomobject]$result
    }

    try { $doc = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { $doc = $null }
    if ($null -eq $doc) {
        $result.State = 'unparsable'
        $result.Reason = 'unparsable'
        return [pscustomobject]$result
    }

    $schema = [string]$doc.schema
    $result.Schema = $schema
    $result.Document = $doc

    $required = switch ($Kind) {
        'generation' { @('scope') }
        'consumed' { @('assembly', 'upstream') }
        default { @('buildId') }
    }
    foreach ($field in $required) {
        if ($null -eq $doc.PSObject.Properties[$field]) {
            $result.State = 'unparsable'
            $result.Reason = ('missing-field:{0}' -f $field)
            $result.Document = $null
            return [pscustomobject]$result
        }
    }

    switch ($Kind) {
        'generation' {
            if ($schema -eq $script:GenerationSchema) {
                if ([string]::IsNullOrWhiteSpace([string]$doc.generation) -or [string]::IsNullOrWhiteSpace([string]$doc.sourceDigest)) {
                    $result.State = 'unparsable'
                    $result.Reason = 'missing-field:generation|sourceDigest'
                    $result.Document = $null
                }
                else {
                    $result.State = 'ok'
                    $result.Reason = 'generation-v2'
                }
            }
            elseif ($schema -eq $script:LegacyProducerSchema -and -not [string]::IsNullOrWhiteSpace([string]$doc.inputDigest)) {
                $result.State = 'legacy'
                $result.Reason = 'schema-v1-legacy'
            }
            else {
                $result.State = 'schema-unsupported'
                $result.Reason = ('schema-unsupported:{0}' -f $schema)
                $result.Document = $null
            }
        }
        'consumed' {
            if ($schema -eq $script:ConsumedSchema) {
                # 身份载体 = linked（逐件）或 generation（粗判）；两者皆空 ⇒ 不可判（禁当 Fresh）。
                $hasGeneration = -not [string]::IsNullOrWhiteSpace([string]$doc.generation)
                $linkedCount = 0
                $linkedProp = $doc.PSObject.Properties['linked']
                if ($null -ne $linkedProp -and $null -ne $linkedProp.Value) {
                    if ($linkedProp.Value -is [System.Collections.IDictionary]) {
                        $linkedCount = @($linkedProp.Value.Keys).Count
                    }
                    else {
                        $linkedCount = @($linkedProp.Value.PSObject.Properties).Count
                    }
                }
                if (-not $hasGeneration -and $linkedCount -eq 0) {
                    $result.State = 'unparsable'
                    $result.Reason = 'missing-field:generation|linked'
                    $result.Document = $null
                }
                else {
                    $result.State = 'ok'
                    $result.Reason = 'consumed-v3'
                }
            }
            elseif ($schema -eq $script:ConsumedSchemaV2) {
                # 一代兼容：v2 的 upstream 为单对象；读侧按单元素列表消费（Legacy=$true，不判红）。
                $result.State = 'ok'
                $result.Reason = 'consumed-v2-legacy'
                $result.Legacy = $true
            }
            elseif ($schema -eq $script:LegacyConsumedSchema) {
                # v1 读侧 legacy：deps 逐件摘要可无损搬成 linked；上游世代不可折算（禁猜）。
                # D-05：迁移判定单点在此（-MigrateLegacy），调用方只消费结果，不再各写一份 legacy 分支。
                $result.Legacy = $true
                if ($MigrateLegacy) {
                    $migrated = ConvertFrom-LegacyConsumedRecord -Document $doc
                    if ($null -ne $migrated) {
                        $result.State = 'ok'
                        $result.Reason = 'migrated-from-consumed-v1'
                        $result.Document = $migrated
                        break
                    }
                }
                $result.State = 'legacy'
                $result.Reason = 'schema-v1-legacy'
            }
            else {
                $result.State = 'schema-unsupported'
                $result.Reason = ('schema-unsupported:{0}' -f $schema)
                $result.Document = $null
            }
        }
        default {
            if ($schema -eq $script:AttestationSchema) {
                $result.State = 'ok'
                $result.Reason = 'attestation-v1'
            }
            else {
                $result.State = 'schema-unsupported'
                $result.Reason = ('schema-unsupported:{0}' -f $schema)
                $result.Document = $null
            }
        }
    }

    return [pscustomobject]$result
}

function Get-GenerationRecordGeneration {
    <#
    .SYNOPSIS
        从生产者记录折算世代标识（v2 直读；v1 legacy 用同一身份函数补折算）。
    .PARAMETER ReadResult
        Read-GenerationRecord 的返回值。
    #>
    param(
        [Parameter(Mandatory = $true)]$ReadResult,
        [string]$Configuration = 'Debug',
        [string]$ToolchainId = 'unspecified'
    )

    if ($null -eq $ReadResult -or $null -eq $ReadResult.Document) { return '' }
    $doc = $ReadResult.Document
    if ([string]$ReadResult.State -eq 'ok' -and -not [string]::IsNullOrWhiteSpace([string]$doc.generation)) {
        return [string]$doc.generation
    }
    if ([string]$ReadResult.State -eq 'legacy') {
        return (Get-GenerationIdentityHash -SourceDigest ([string]$doc.inputDigest) -Configuration $Configuration -ToolchainId $ToolchainId)
    }
    return ''
}

function ConvertFrom-LegacyConsumedRecord {
    <#
    .SYNOPSIS
        旧消费记录（consumed-v1）→ v2 结构（只搬逐件摘要；不折算世代）。
    .DESCRIPTION
        v1 的 deps{name:{path,sha256}} 与 v2 linked{name:sha256} 同语义（「本工程编译时链接的上游字节」）
        ⇒ 无损搬运。v1 的 upstream[].digest 是**产物摘要**，与 generation=H(sourceDigest,cfg,toolchain)
        不同源 ⇒ 不折算（写入 legacyUpstreamDigest 作证据，generation 留空）。
        linked 为空 ⇒ $null（不可迁移即不可判，禁产出伪记录）。
    .OUTPUTS
        [ordered] v2 记录 | $null
    #>
    param(
        [AllowNull()]$Document = $null,
        [string]$Assembly = ''
    )

    if ($null -eq $Document) { return $null }
    if ([string]$Document.schema -ne $script:LegacyConsumedSchema) { return $null }

    $linked = [ordered]@{}
    $depsProp = $Document.PSObject.Properties['deps']
    if ($null -ne $depsProp -and $null -ne $depsProp.Value) {
        foreach ($p in @($depsProp.Value.PSObject.Properties)) {
            $sha = [string]$p.Value.sha256
            if ([string]::IsNullOrWhiteSpace($sha)) { continue }
            $linked[[string]$p.Name] = $sha
        }
    }
    if ($linked.Count -eq 0) { return $null }

    $upstreams = @($Document.upstream | Where-Object { $null -ne $_ })
    $upScope = if ($upstreams.Count -gt 0) { [string]$upstreams[0].scope } else { '' }
    $upDigest = if ($upstreams.Count -gt 0) { [string]$upstreams[0].digest } else { '' }
    $asm = if (-not [string]::IsNullOrWhiteSpace($Assembly)) { $Assembly } else { [string]$Document.assembly }

    return [ordered]@{
        schema               = $script:ConsumedSchema
        assembly             = $asm
        generation           = ''
        upstream             = @([ordered]@{ scope = $upScope; generation = ''; buildId = [string]$Document.buildId })
        linked               = $linked
        migratedFrom         = $script:LegacyConsumedSchema
        legacyUpstreamDigest = $upDigest
    }
}

Export-ModuleMember -Function Read-ProvenanceRecord, Write-ProvenanceRecord, Read-GenerationRecord,
    Get-GenerationRecordGeneration, Get-GenerationRecordSchema, ConvertFrom-LegacyConsumedRecord
