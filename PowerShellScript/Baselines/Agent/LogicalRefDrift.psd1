@{
    # ===== LogicalRefDrift 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-LogicalRefDrift.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'LogicalRefDrift'

    # 档位：shadow = 只计数并打印（不判红）；enforce = 按码表默认档判红。翻档只改这一行。
    Mode = @{ Value = 'shadow'; Origin = 'Derived'; DueWhen = '' }

    # 正对照下限：声明角色扫到的文件数不得低于此值（面坍缩 ⇒ 判据无标的 ⇒ 假绿）。
    # 40 = 当前 skills/**/SKILL.md 目录技能数（53 条声明 - L0 根级参考文件等），只升不降。
    ScanFloorSkillBody = @{ Value = 40; Origin = 'Derived'; DueWhen = '' }

    # RD3 判红载体类别（契约文本稳、代码天天变）：与 Semantics\reference_drift_codes.json 的 redKinds 同源，此处仅用于交叉核对。
    Rd3RedKinds = @('skill-body')
}
