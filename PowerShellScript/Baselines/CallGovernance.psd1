@{
    # ===== 调用治理注册表（CallGovernance）=====
    # 语义：把「是否允许这次调用 / 调用是否有效 / 是否有增益 / 失败归谁」从执行者判断搬成宿主判定。
    #   权威公理 = .clinerules\axioms.md AX.CallAdmissibility（缺一即拒绝）
    #   裁决原语单源 = Baselines\CallGovernor.psm1（禁各消费方手写解析）
    #   消费方 = Frame\Invoke\Invoke-Frame.ps1（唯一 shell 入口）· Operation\DSL\Tooling\Locate-Failure.ps1（归属查表）
    #   守卫 = Operation\DSL\Tooling\Check-CallGovernance.ps1
    # 本文件非单件门禁基线（`_` 前缀族外），不进入 GateBaselines 单件判据。
    Schema = 'call-governance-v1'

    # shadow = 只记录+可见化（不拒绝）；enforce = 按 ReasonCodes 拒绝（fail-closed）
    # 已翻档 enforce（2026-11-08）：shadow 期暴露「裸调绕过入口」——只有 enforce 能让
    # 缺票据/缺相位/超预算在调用点被拒（exit 3）并留下拒绝条目。
    Mode = 'enforce'

    # 环境完整性（R9）：批次/相位 = 调用前凭证；缺失即越权（事后补记不构成许可）。
    RequireBatch = $true
    RequirePhase = $true

    # 迁移边界：shadow→enforce 之前的账本不追溯（条目 at 早于该时刻 ⇒ 整账跳过）。
    DisciplineSince = '2026-11-08T00:00:00'

    # 低风险动作（免票据/免区分力）：产品运行时归一面，不承担「证据采集」职责。
    # 判据载体 = 动作名表项（结构事实）；新增项须同时说明为何不产生 verifiable 结论。
    LowRiskActions = @('launch', 'invoke-launch-selftest', 'launch-smoke')

    # 无票据是否拒绝（AX.CallAdmissibility I1）；shadow 下仅记 R1 可见化
    RequireTicket = $true

    # 区分力必填（新增第五要素）；缺 ⇒ R1
    RequireDiscrimination = $true

    # 拒绝原因码（受控词 → 线格式值；判据见 axioms AX.CallAdmissibility）
    ReasonCodes = @{
        OK = 'ok'
        R1 = 'no-ticket'          # 票据/区分力缺失
        R2 = 'arg-contract'       # 未声明参数被静默丢弃（-Switch value 错位类）
        R3 = 'echo-mismatch'      # 生效 ≠ 声明
        R4 = 'budget-exhausted'   # 分账/总账达上限
        R5 = 'zero-gain-repeat'   # 同区分力二次执行 / 零增益累计
        R6 = 'phase-violation'    # 相位白名单外
        R7 = 'attribution-unsettled' # 归属未判即继续探索
        R8 = 'mergeable'          # 同批同目的可合并
        R9 = 'envelope-missing'   # 缺批次/相位（调用前凭证不完整）
        R10 = 'shell-pattern-forbidden' # 命令串命中禁用枚举/绕道模式（ANTI-SHELL-LOCATE / ANTI-RAW-SHELL-BYPASS）
        R11 = 'verify-once-consumed'    # 同一源码状态的验证已执行过（跨批次不可重置）
    }

    # 分账上限（数值权威 = .clinerules\axioms.md §9；本表仅操作口径）
    # verify = 验证判定 1 + 生效断言 1（invoke-buildeffective），两子账独立
    Budgets = @{
        shell    = 8
        diagnose = 4
        verify   = 2
    }

    # 单批批量定位上限（机制 1）：locate-batch 条目数超限 ⇒ ANTI-SHELL-LOCATE。
    # 只约束 locate-batch（符号批量定位）；locate-test/locate-build 等问题不同，不受此限。
    LocateMaxPerBatch = 1

    # 验证一次性账（跨批次不可重置）：同一 (源码状态指纹, 动作) 只允许一次。
    VerifyOncePath = 'Data\Tests\call-ledger\_verify-once.json'
    # infra-fail（退出 2/7、构建/环境/锁等前置失败）同闭包最多重试一次；pass/fail 不重试。
    VerifyInfraRetryLimit = 1

    # 动作 → 账别（未登记动作计入 shell 总账）
    ActionClass = @{
        'invoke-verify'        = 'verify'
        'invoke-regression'    = 'verify'
        'invoke-buildeffective'= 'verify'
        'invoke-gatecheck'     = 'verify'
        'search-repo'          = 'diagnose'
        'locate-batch'         = 'diagnose'
        # 裸 shell 唯一合规形态：经入口记账后执行（命令串拒绝表见 ShellDeny）
        'call-shell'           = 'shell'
        'locate-test'          = 'diagnose'
        'locate-build'         = 'diagnose'
        'locate-port'          = 'diagnose'
        'locate-failure'       = 'diagnose'
        'read-agentdb'         = 'diagnose'
        'test-jsonfiles'       = 'diagnose'
        'state-root-audit'     = 'diagnose'
        'task-consistency-audit' = 'diagnose'
    }

    # 相位禁止表（default-deny 的显式清单；未登记相位 = 不施加相位约束）
    PhaseDeny = @{
        diagnose = @('invoke-verify', 'invoke-regression', 'invoke-buildeffective', 'invoke-gatecheck')
        edit     = @('invoke-verify', 'invoke-regression', 'invoke-buildeffective', 'invoke-gatecheck', 'search-repo', 'locate-test', 'locate-build', 'locate-port', 'locate-batch', 'read-agentdb', 'test-jsonfiles')
        verify   = @()
    }

    # 归属查表（R7）：已知红名单 + 改动面来源
    Attribution = @{
        KnownFailures = 'Environment\CentralTest\Manifests\known-failures.json'
        ChangedSource = 'git'      # git = git status --porcelain（含子模块）
    }

    # 裸 shell 命令串拒绝表（R10）：判据载体 = 命令原文的正则结构事实（非执行者叙述）。
    # 覆盖 anti-pattern：ANTI-SHELL-LOCATE（手写递归枚举）/ ANTI-RAW-SHELL-BYPASS（绕开检索入口）。
    # 例外（封闭枚举）：门禁/构建脚本内部自用 —— 只能经 Invoke-Frame 的正规动作触发，
    #   不得作为 -Command 原文执行（本表对 call-shell 的入参一律生效）。
    # 判据边界（ERR-6）：`-Depth` 单独出现不递归（只在 -Recurse 下生效），故不作为独立条目；
    # 若需限深，写成 `-Recurse[^\r\n]*-Depth` 的组合式（与下一条合并，禁两条各写一套）。
    ShellDeny = @(
        @{ Pattern = '(?i)Get-ChildItem\b[^\r\n]*-Recurse\b[^\r\n]*\|[^\r\n]*Select-String\b'; Note = '手写递归枚举 + 文本匹配（用 locate-batch / search-repo）' }
        @{ Pattern = '(?i)Get-ChildItem\b[^\r\n]*-Recurse\b'; Note = '手写递归枚举（用 search-repo -PathSpec 限界）' }
        @{ Pattern = '(?i)\bdir\s+/s\b'; Note = 'cmd 递归枚举' }
        @{ Pattern = '(?i)\bfindstr\b[^\r\n]*\s/s\b'; Note = 'findstr 递归' }
        @{ Pattern = '(?i)(^|[\s;&|])rg\s'; Note = 'rg 直呼（检索须经 search-repo/locate-batch）' }
        @{ Pattern = '(?i)(^|[\s;&|])git\s+grep\b'; Note = 'git grep 直呼（检索须经 search-repo/locate-batch）' }
        @{ Pattern = '(?i)\[IO\.Directory\]::(Enumerate|Get)Files?\b[^\r\n]*AllDirectories'; Note = '.NET 递归枚举（用 search-repo/locate-batch）' }
        @{ Pattern = '(?i)\brobocopy\b[^\r\n]*\s/s\b'; Note = 'robocopy 递归复制/枚举' }
    )

    # 编辑相位命令串拒绝表（R6）：编辑期 0 构建/0 测试（BATCH_BOUNDARY_RULE）。
    # 判据载体 = 命令原文；与 ShellDeny 分表（原因码不同：相位越权 ≠ 检索绕道）。
    EditPhaseShellDeny = @(
        @{ Pattern = '(?i)(^|[\s;&|])dotnet\s+(build|test|run)\b'; Note = '编辑相位禁构建/测试（验证相位唯一命令 = invoke-verify）' }
        @{ Pattern = '(?i)(^|[\s;&|])msbuild\b'; Note = '编辑相位禁直呼 msbuild' }
    )

    # 账本落点（唯一可写数据根）
    LedgerDir = 'Data\Tests\call-ledger'
}
