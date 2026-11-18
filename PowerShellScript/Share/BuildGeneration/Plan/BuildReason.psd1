@{
    # 构建判定受控 reason 词表（单源）：门 / 计划只投影本表，禁各拼字面量。
    # 判据 = 词表外 reason 字面量写点 0（门禁 Check-BuildReasonVocabulary）。
    Schema = 'build-reason-v1'
    Codes  = @{
        Fresh                   = 'fresh'
        Adopted                 = 'adopted'
        RebuildRequired         = 'rebuild-required'
        BuildInterrupted        = 'build-interrupted'
        ArtifactsMissing        = 'artifacts-missing'
        StampIncompatible       = 'stamp-incompatible'
        ConfigChanged           = 'config-changed'
        WorktreeDirty           = 'worktree-dirty'
        StaleGeneration         = 'stale-generation'
        UpstreamGenerationNewer = 'upstream-generation-newer'
        ProvenanceUnrecorded    = 'provenance-unrecorded'
        ConsumerRecordMissing   = 'consumer-record-missing'
        ChangeAttributed        = 'change-attributed'
        PlanTicket              = 'plan-ticket'
        ScopeGap                = 'scope-gap'
        JudgeUnavailable        = 'judge-unavailable'
        ProvenanceDegenerate    = 'provenance-degenerate'
        ProvenanceNotConverged  = 'provenance-not-converged'
        UnknownDomain           = 'unknown-domain'
        SourceDrift             = 'source-drift'
        ReuseInflight           = 'reuse-inflight'
        AcceptanceRed           = 'acceptance-red'
    }
}
