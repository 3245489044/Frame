#requires -Version 5.1
<#
.SYNOPSIS
    世代记录（Generation Records）—— 三类记录的读写与 schema 判定（唯一实现）。

.DESCRIPTION
    记录契约（B2b 冻结）：
      generation-v2  { schema, scope, generation, sourceDigest, buildId, toolchain, artifacts{name:sha256}, inputs[] }
      consumed-v2    { schema, assembly, generation, upstream{scope,generation,buildId}, linked{name:sha256} }
      attestation-v1 { schema, buildId, loaded{name:sha256} }

    读侧只允许「读旧一版」：provenance-v1 以 legacy 状态返回并由调用方按同一身份函数折算；
    consumed-v1 无法折算上游世代 ⇒ schema-unsupported（显式 Unrecorded，禁猜）。
#>

$script:GenerationSchema = 'generation-v2'
$script:ConsumedSchema = 'consumed-v2'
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
    .OUTPUTS
        { Kind; Path; State; Schema; Document; Reason }
        State ∈ { ok, legacy, missing, unparsable, schema-unsupported }
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][ValidateSet('generation', 'consumed', 'attestation')][string]$Kind
    )

    $result = [ordered]@{
        Kind     = $Kind
        Path     = $Path
        State    = 'missing'
        Schema   = ''
        Document = $null
        Reason   = 'missing'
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
                if ([string]::IsNullOrWhiteSpace([string]$doc.generation)) {
                    $result.State = 'unparsable'
                    $result.Reason = 'missing-field:generation'
                    $result.Document = $null
                }
                else {
                    $result.State = 'ok'
                    $result.Reason = 'consumed-v2'
                }
            }
            elseif ($schema -eq $script:LegacyConsumedSchema) {
                # v1 只有 deps 逐件摘要，无法折算上游世代（B2b N2b-6：显式 Unrecorded，不猜）。
                $result.State = 'schema-unsupported'
                $result.Reason = 'schema-v1-unsupported'
                $result.Document = $null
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

Export-ModuleMember -Function Read-ProvenanceRecord, Write-ProvenanceRecord, Read-GenerationRecord, Get-GenerationRecordGeneration, Get-GenerationRecordSchema
