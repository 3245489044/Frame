@{
    Schema = 'gate-baseline-v1'
    Gate   = 'SurfacePresentSingle'
    # 判据载体 = 源码结构计数（三元式/字面量/写点/投影键）；正对照与负对照在脚本内固定，不入基线。
    PresentModelTernary         = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    GlassFidelityWordLiterals   = @{ Value = 5; Origin = 'Derived'; DueWhen = '' }
    FidelityInlineLiterals      = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    GlassFidelityNoneCalls      = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    LightReasonLiteralInEngine  = @{ Value = 0; Origin = 'Derived'; DueWhen = '' }
    DeliveredWriter             = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
    FailureDetailProjection     = @{ Value = 1; Origin = 'Derived'; DueWhen = '' }
}
