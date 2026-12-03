@{
    # ===== LogChannelSingle 门禁基线（出口唯一化棘轮；守卫 = Environment\CentralTest\Tools\Gate\Meta\Check-LogChannelSingle.ps1）=====
    # 语义：日志出口只允许 LogRepository（设备面 msgId=raw.device.output）。
    #   C1 = 白名单外 Console.Write 命中数上限（只降不升；白名单见门禁脚本）
    #   其余判据（C2/C3/C4/C5）要求恒 0 / 恰 1，不入棘轮（结构事实，不存在"基线"）。
    Schema = 'gate-baseline-v1'
    Gate   = 'LogChannelSingle'

    Budgets = @{
        # 口径（与判据同源）：**白名单过滤后**的 Console.Write 行数（见 Check-LogChannelSingle.ps1 的 $consoleWhitelist）。
        # 2026-12-03 实测：git grep 'Console\.Write' -- 'Projects/*.cs' 共 443 行；白名单外 368 行。
        # 旧值 470 来自「未过滤白名单的 453」⇒ 基线数字与判据载体不同源（分析 E9），已按判据口径重冻。
        ConsoleWriteMax = @{ Value = 368; Origin = 'Derived'; DueWhen = '' }
    }
}
