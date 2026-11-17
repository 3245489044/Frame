@{
    # ============================================================
    # BuildGeneration —— 构建世代判据内核（通用框架，唯一实现）
    #
    # 职责（B2b：身份升级为源世代）：
    #   · 摘要 / 世代身份（Generation\Identity.psm1）
    #   · 记录读写与 schema 判定（Generation\Records.psm1）
    #   · 三角色四态裁决 + 可复现性 + 自证（Generation\Judge.psm1）
    # 约束：本目录零领域词；领域事实只在声明面。
    # 守卫：Check-ProvenanceSingle（摘要单源/内核零领域词）· Check-FrameDomainLeak
    # ============================================================
    RootModule        = 'BuildGeneration.psm1'
    ModuleVersion     = '2.1.0'
    GUID              = '6f3d9a1e-2c4b-4c7e-9a1d-2f8b5c0d4e11'
    Author            = 'WorkFlowPrj'
    Description       = '构建世代判据内核：摘要 / 世代身份 / 记录读写 / 四态裁决（零领域词）。'
    PowerShellVersion = '5.1'

    FunctionsToExport = @(
        # 内容身份（文件/文本哈希、相对路径、剪枝枚举、文件集指纹）
        'Get-FingerprintTextHash'
        'Get-FingerprintFileHash'
        'Get-FingerprintRelativePath'
        'Get-FingerprintFiles'
        'Get-FingerprintSetDigest'
        'Get-FingerprintAggregate'
        # 摘要
        'Get-ProvenanceSha256Text'
        'Get-ProvenanceFileHash'
        'Get-ProvenanceDigest'
        'Get-ProvenanceQuickHash'
        'Read-ProvenanceIndex'
        'Write-ProvenanceIndex'
        'Get-ProvenanceIndexedFileHashes'
        'Get-ProvenanceIndexedDigest'
        'Get-ProvenanceRelativePath'
        # 世代身份
        'Get-GenerationToolchainId'
        'Get-GenerationIdentityHash'
        'Test-GenerationSame'
        'New-ProvenanceBuildId'
        # 记录
        'Read-ProvenanceRecord'
        'Write-ProvenanceRecord'
        'Read-GenerationRecord'
        'Get-GenerationRecordGeneration'
        'Get-GenerationRecordSchema'
        'ConvertFrom-LegacyConsumedRecord'
        # 裁决
        'Test-GenerationReproducible'
        'Compare-ConsumedArtifacts'
        'Compare-ArtifactMaps'
        'Test-GenerationJudge'
        'Get-ProvenanceScopes'
        'Get-ProvenanceScopeTargetMap'
        'Resolve-ProvenanceDeclaredPath'
        'Get-ProvenanceProducerTable'
        'Test-ProvenanceConsumerAlignment'
        'Test-ProvenanceSourceToProduct'
        'Test-ProvenanceAssemblyScope'
        'Invoke-ProvenanceSelfTest'
    )

    CmdletsToExport   = @()
    VariablesToExport = @()
    AliasesToExport   = @()
}
