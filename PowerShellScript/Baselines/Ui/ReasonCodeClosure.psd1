@{
    Schema = 'gate-baseline-v1'
    Gate   = 'ReasonCodeClosure'
    # 判据载体 = 产物 kind=reason / kind=reason-alias 记录集（正对照下限，防声明集坍缩成假绿）。
    ReasonRecords      = @{ Value = 26; Origin = 'Derived'; DueWhen = '' }
    ReasonAliasRecords = @{ Value = 5;  Origin = 'Derived'; DueWhen = '' }
    # UiReasonCodes 中尚未在声明面登记的码（实测缺口；中文文案待产品授权，见施工单 §5 U4）。
    # 显式登记：补齐声明后须从此表销账（双向漂移即红），禁静默放开闭集。
    UiReasonCodesPending = @('cost-not-attached', 'cost-query-failed')
    # SurfaceReasonCodes 尚未纳闭集（缺中文文案 → 需产品授权，见施工单 §5 U4）。
    # 该白名单是显式登记：码集变化即须同步；授权后逐条迁入 ui-loc.ushar（kind=reason）并从此表删除。
    SurfaceReasonCodesPending = @(
        'missing-value', 'kind-has-no-such-key', 'structured-parse-failed', 'not-applicable',
        'declarations-unavailable', 'frame-account-unavailable', 'not-presented-ledger-unavailable',
        'canon-not-materialized', 'balance-undetermined', 'lens-undeclared'
    )
}
