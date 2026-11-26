@{
    Schema = 'gate-baseline-v1'
    Gate   = 'UiControlSurface'
    # 判据载体 = 产物/声明面的结构计数（非执行者叙述）；正对照下限与精确值均在此单源，脚本内不写第二份。
    # 2026-11-26 实测（B2b/B3 后）：locs=339 / containers=21 / regions=5 / reason=26 / reason-alias=5。
    LocRecords        = @{ Value = 339; Origin = 'Derived'; DueWhen = '' }
    SurfaceContainers = @{ Value = 21;  Origin = 'Derived'; DueWhen = '' }
    DeclaredRegions   = @{ Value = 5;   Origin = 'Derived'; DueWhen = '' }
    ReasonRecords     = @{ Value = 26;  Origin = 'Derived'; DueWhen = '' }
    ReasonAliasRecords = @{ Value = 5;  Origin = 'Derived'; DueWhen = '' }
    # 运行时零判定（U-D）：区域枚举比较 / 面布尔 / 上下文面读点 = 0（棘轮只降不升）。
    RegionKindComparisons = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
}
