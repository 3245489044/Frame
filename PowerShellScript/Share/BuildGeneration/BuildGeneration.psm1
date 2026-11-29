#requires -Version 5.1
<#
.SYNOPSIS
    BuildGeneration —— 构建世代判据内核（通用框架，唯一实现）。

.DESCRIPTION
    本件只作 facade（B2b）：函数体按职责分居三件，调用面不变。
      Generation\Identity.psm1  摘要 + 世代身份（H(sourceDigest, configuration, toolchain)）
      Generation\Records.psm1   记录读写 + schema 判定（generation-v2 / consumed-v2 / attestation-v1）
      Generation\Judge.psm1     三角色四态裁决 + 可复现性 + 声明面解析 + 自证

    身份判据：SameGen(a,b) ⇔ Generation(a) = Generation(b)。
    产物字节降级为「装载面证据」(Reproducible)，不参与身份。

    权威：«axioms:Strategy.SingleImplementation»（同一事实单一实现）
          «axioms:AX.NoSilentOutlet»（⊥ 须可见，禁静默 pass）
          «axioms:SEP.JudgmentCarrierStructural»（判据载体只用结构事实）
    约束：本目录零领域词（守卫 Check-FrameDomainLeak）。
#>

$ErrorActionPreference = 'Stop'

# 子件按依赖序嵌套导入（.psm1 不能 dot-source；Import-Module -Scope Local 后由本 facade 统一导出）。
# Fingerprint 先行：Identity 以「无 -Force」引用同一实例（禁重载顶掉调用方实例，D-08）。
Import-Module (Join-Path $PSScriptRoot 'Generation\Fingerprint.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'Generation\Identity.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'Generation\Records.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'Generation\Judge.psm1') -Force -DisableNameChecking

Export-ModuleMember -Function Get-FingerprintTextHash, Get-FingerprintFileHash, Get-FingerprintRelativePath,
    Get-FingerprintFiles, Get-FingerprintSetDigest, Get-FingerprintAggregate,
    Get-ProvenanceSha256Text, Get-ProvenanceFileHash, Get-ProvenanceDigest, Get-ProvenanceDigestFromHashes,
    Get-ProvenanceQuickHash, Read-ProvenanceIndex, Write-ProvenanceIndex, Get-ProvenanceIndexedFileHashes,
    Get-ProvenanceIndexedDigest, ConvertTo-ProvenanceMtimeTicks, Read-ProvenanceRecord, Write-ProvenanceRecord, Get-ProvenanceScopes,
    Get-ProvenanceScopeTargetMap,
    Get-ProvenanceRelativePath, New-ProvenanceBuildId, Resolve-ProvenanceDeclaredPath, Get-ProvenanceScopeId,
    Get-ProvenanceProducerTable, Test-ProvenanceConsumerAlignment, Test-ProvenanceLoadGroupAlignment, Test-ProvenanceSourceToProduct,
    Test-ProvenanceAssemblyScope,
    Invoke-ProvenanceSelfTest,
    Get-GenerationToolchainId, Get-GenerationIdentityHash, Test-GenerationSame, New-GenerationRecord,
    Read-GenerationRecord, Get-GenerationRecordGeneration, Get-GenerationRecordSchema,
    ConvertFrom-LegacyConsumedRecord,
    Test-GenerationReproducible, Compare-ConsumedArtifacts, Compare-ArtifactMaps, Resolve-ConsumedClosure, Test-GenerationJudge

