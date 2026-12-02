@{
    Schema = 'gate-baseline-v1'
    Gate   = 'SurfaceChainSingle'
    # 判据载体 = 源码结构计数（调用点/实现数/表达式数）；正对照与负对照在脚本内固定，不入基线。
    # 收敛方向：除 LegacyPageFieldBranches 为棘轮上界外，其余均为精确值（越线即红，双向）。
    WriteCardCallers           = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    FrameWriteCallers          = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    CompositorImplementations  = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    BoardPixelExits            = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    BoardBindCallers           = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    FieldSnapshotTypes         = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    MaterialResolutionExpr     = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    PortCarryField             = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    BoardStatsSource           = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    BoardStatsConsumer         = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    LegacyBranchCounter        = @{ Value = 2; Origin = 'Derived'; DueWhen = '' }
    LegacyBranchCounterWrite   = @{ Value = 1; Origin = 'Derived'; DueWhen = '删写点即红：恒 0 计数器不得充当运行期证据' }
    BoardIorPlaceholder        = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    HardcodedIncidentSin       = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    ViewIncidenceSource        = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    EvalCardIorFromDeclaration = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    LegacyPageFieldBranches    = @{ Value = 1; Origin = 'Derived'; DueWhen = 'composed 生效后降到 0（降级路不得先删）' }
    # A3 双类型载体收敛：改造前 5 处（C1-C5），收敛后 0；棘轮只降不升。
    BackdropTypeAdapterCalls   = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
}
