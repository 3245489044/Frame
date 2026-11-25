@{
    # ===== 标识符卫生基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Agent\Contract\Check-DiscardShadowing.ps1）=====
    # 语义：同一文件「形参名 `_`」∧「out _/ref _」⇒ discard 静默改绑（D8 实测 CS1503）。
    # MaxViolations 只降不升；MinFiles 是正对照下限（防扫面坍缩 ⇒ 恒绿）。
    Schema = 'gate-baseline-v1'
    Gate   = 'DiscardShadowing'

    MaxViolations = @{ Value = 27; Origin = 'Debt'; DueWhen = '标识符卫生批：逐文件把形参 `_` 改名（每修一处下调本值），降至 0' }
    MinFiles      = @{ Value = 100; Origin = 'Derived'; DueWhen = '' }
}
