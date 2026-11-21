@{
    # ===== PipelineFrameSingle 门禁基线（单源；守卫 = Tools\Gate\Agent\Gather\Check-PipelineFrameSingle.ps1）=====
    # pipeline: 族只允许一个帧源（第二实现 ⇒ 红；禁并行帧源）。
    Schema          = 'gate-baseline-v1'
    Gate            = 'PipelineFrameSingle'
    PipelineSources = @{ Value = 1; Origin = 'Derived'; DueWhen = '帧源合并时只降不升（终态 1）' }
}
