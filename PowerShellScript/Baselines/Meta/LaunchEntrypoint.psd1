@{
    # ===== LaunchEntrypoint 门禁基线（单源；守卫 = CentralTest\Tools\Gate\Meta\Check-LaunchEntrypoint.ps1）=====
    # 语义：入口零逻辑 —— 外部 bat 只是唯一入口的 2 行转发器（≤ MaxEffectiveLines，禁控制流/编码/pause）。
    #       判据载体 = 契约 Entries × bat 文本结构（去注释/空行后的行数 + 禁用 token），禁执行者叙述。
    #       入口根不在此声明：唯一出处 = 契约 EntryRoot（此处再写一份=给「移动扫描根」留第二入口）。
    Schema = 'gate-baseline-v1'
    Gate   = 'LaunchEntrypoint'

    MaxEffectiveLines  = @{ Value = 2; Origin = 'Derived'; DueWhen = '目标态 2 行（实测 2，原过渡白名单 5）；只减不增' }
    ForbiddenTokens    = @{ Value = @('if', 'set', 'pause', 'chcp', 'call', 'for'); Origin = 'Verdict'; DueWhen = 'K1 禁用 token 集（D6 解析事故面）' }
    RequiredPattern    = @{ Value = 'Invoke-LaunchBootstrap.ps1'; Origin = 'Verdict'; DueWhen = '唯一入口：bat 只经引导件解析 pwsh（禁裸调 pwsh，双击环境 PATH 无此命令）' }
    RequiredProductArg = @{ Value = '-Product'; Origin = 'Derived'; DueWhen = '' }
    MinEntryScripts    = @{ Value = 2; Origin = 'Derived'; DueWhen = 'Kind=launch 的契约入口数下限（正对照，防声明面坍缩）' }
    # K5 判据本体：工具入口（Kind=tool）禁以自身目录直取仓库根（移出仓库根 / 从别处调用即失效）。
    ToolSelfRootForbiddenPattern = @{ Value = '(?im)^\s*set\s+"?ROOT=%~dp0"?\s*$'; Origin = 'Verdict'; DueWhen = 'K5 判据本体：本次事故（Environment\ 副本 ROOT=Environment\）' }
}

