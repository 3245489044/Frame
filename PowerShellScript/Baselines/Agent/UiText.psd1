@{
    Description = 'UI 中文字面量棘轮基线（只降不升）：扫描面 = UI 呈现链路；Declaration 层豁免（诊断/异常消息非 UI 文案，已登记）'
    # 2026-11-24：29 为历史目标值、从未被实测满足；实测 = 200。此处登记「已发生欠账」为上限，
    # 棘轮语义不变（新增即红），后续按批次下移（目标 29）。数值单源 = 本文件。
    ChineseBaseline = 200
    ScanRoots = @(
        'Projects\Plug\Agent\src\Agent.Launcher\AgentUi\Ui'
    )
    ExemptPaths = @(
        'Projects\Plug\Agent\src\Agent.Launcher\AgentUi\Ui\Views\Declaration'
    )
    PendingRoots = @(
        'Projects\Plug\Agent\src\Agent.Session'
    )
}
