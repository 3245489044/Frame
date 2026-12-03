@{
    # ===== 配置新鲜度判定词单源（Schema: freshness-verdict-v1）=====
    # 语义：Auto/-Check 对外只允许输出本表的 States 之一（禁各处手写中文判定句）。
    #   Stale(*) = 有记录但内容不一致；Unrecorded(*) = 无从判定（⊥，不冒充通过）。
    #   ReasonCodes 是机器可读原因码 → 判定词的唯一映射。
    Schema      = 'freshness-verdict-v1'
    States      = @(
        'Fresh'
        'Stale(config)'
        'Stale(tool)'
        'Stale(tool-diagnostics)'
        'Unrecorded(config)'
        'Unrecorded(tool)'
    )
    ReasonCodes = @{
        'source-changed'       = 'Stale(config)'
        'intermediate-changed' = 'Stale(config)'
        'artifact-changed'     = 'Stale(config)'
        'pipeline-diverged'    = 'Stale(config)'
        'tool-changed'         = 'Stale(tool)'
        'tool-missing'         = 'Stale(tool)'
        'tool-diagnostics'     = 'Stale(tool-diagnostics)'
        'no-record'            = 'Unrecorded(config)'
        'no-tool'              = 'Unrecorded(tool)'
    }
}
