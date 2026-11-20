@{
    Schema = 'gate-baseline-v1'
    Gate   = 'VisualFrameSingle'
    # 判据载体 = 源码静态计数（调用点/实现数）；正/负对照固定在脚本内，不入基线。
    # 收敛方向：Legacy 类恒为 0（双向），其余为精确值（越线即红）。
    # 发布点按产物族分账：路由族（Frame 源）与会话快照族各自单点，互不算第二发布点。
    FrameSourceImplementations   = @{ Value = 5; Origin = 'Derived'; DueWhen = '' }
    SceneProjectionCallers       = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    MeshProjectionCallers        = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    ScenePublishCallers          = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    MeshPublishCallers           = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    SessionSnapshotPublishCallers= @{ Value = 2; Origin = 'Derived'; DueWhen = '' }
    AssemblyRegistrationPoints   = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    SourceSelfRegistrations      = @{ Value = 5; Origin = 'Derived'; DueWhen = '' }
    RevisionNextCallers          = @{ Value = 2; Origin = 'Derived'; DueWhen = '' }
    LegacyRevisionCounterWrites  = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    StatusKeySource              = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    StatusKeyStats               = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    StatusKeyDropped             = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    StatusKeyTruncated           = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    IterationViewKeyPrefix       = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    SizePolicyImplementations    = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    SizePolicyCallers            = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    LegacySceneMotionScale       = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    LegacySizeLiterals           = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
}