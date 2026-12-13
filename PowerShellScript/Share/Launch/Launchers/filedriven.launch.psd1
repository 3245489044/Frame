@{
    # ============================================================
    # 启动契约（LaunchContract）—— filedriven
    #   唯一真源：启动面的全部常量（退出口 / 参数白名单 / 环境 / 窗口 / trace / 前置）
    #   消费方：Share\Launch\Invoke-LaunchEntry.ps1（S0–S7）· Invoke-LaunchSelfTest.ps1
    #           · Operation\DSL\Meta\Check-LaunchContract.ps1 / Check-LaunchExitCodes.ps1 / Check-LaunchTrace.ps1
    #   判据载体：表项 + 文件存在性（结构事实）；装载面根只写 Group，由装配闭包解析，禁写路径。
    # ============================================================
    Schema = 'launch-contract-v1'
    Product = 'filedriven'

    # 缺省入口（入口 id ↔ 批文件名的映射见 Entries；id 用 ASCII，批文件名可含中文）
    DefaultEntry = 'gui'

    Host = @{
        Group       = 'filedriven'
        Entry       = 'FileDriven.Launcher.exe'
        WorkingRoot = 'RepoRoot'
        Interactive = @{
            Script = 'Frame\PowerShellScript\FileDriven\FileDriven\运行测试GUI模式.ps1'
        }
    }

    Build = @{
        Required      = $true
        Entry         = 'Projects\BuildFramework\Entry\Build-Effective.ps1'
        Mode          = 'dev'
        Configuration = 'Debug'
        # 启动构建作用域 = launch 计划（kind=launch）；唯一执行体 = Plan\Invoke-BuildPlan.ps1。
        PlanId        = 'launch'
        # fail-open：构建失败 / 产物陈旧 / 跨代拒编只打印警告，仍以现有产物启动。
        # 例外：--build-only 是纯构建命令（无运行意图）⇒ 仍按构建结果返回非零。
        FailOpen      = $true
        # 跨代（本仓产物与上游不同代）处置：Run 意图下由人选择是否编译（prompt）。
        # Policy 受控词：prompt=交互询问 / skip=不编译 / refuse=拒绝启动；
        # NonInteractive=不可交互（管道/自动化）时的处置（skip|refuse；禁挂起）。
        # Accept / --build-only / --fast / --no-build 为显式意图，不询问（见执行体 S3.5）。
        # Accept 下 stale-generation 视为可修复态：进入增量补齐构建；其它 Refuse 仍 fail-closed。
        StaleGeneration = @{
            Policy         = 'prompt'
            NonInteractive = 'skip'
        }
    }

    # 意图分道（D2）：Run = 人工开窗（允许 fail-open）/ Accept = 验收（不绿不入）/ Diagnose = 只读取证。
    # 缺省 Run ⇒ 与历史行为完全一致（灰度安全）；Accept 的强制项写在本块（结构事实），
    # 执行体 S2 之后按此改写 fail-open 与 ContractPreflight——不接受调用方自述。
    Intent = @{
        Default = 'Run'
        Allowed = @('Run', 'Accept', 'Diagnose')
        Accept  = @{
            FailOpen          = $false
            ContractPreflight = 'load'
            RequireClosure    = 'ok'
            RequireProvenance = 'converged'
        }
    }

    Preconditions = @('assembly-closure', 'binary-contract')

    # 二进制契约前置（P1 类型级 + P1m 成员级 BC-2）：启动前默认判，失败即阻断（exit 3）。
    # 不保留 'off'：构建失败 ⇒ fail-open 放行半代产物，正是 2026-11-30 MissingMethodException 的入口；
    # 唯一逃生 = 显式授权 WF_ALLOW_MIXED_GENERATION=1（与装配闭包同一条，不新增开关）。
    ContractPreflight = @{
        Script  = 'Projects\BuildFramework\Safety\Assert-UiLaunchContract.ps1'
        Default = 'load'
        Allowed = @('load', 'stale')
    }

    Smoke = @{
        Script         = 'Frame\PowerShellScript\Share\Launch\Invoke-LaunchSmoke.ps1'
        TimeoutSeconds = 90
        AliveSeconds   = 5
        Default        = $false
    }

    ExitCodes = @{
        0 = 'ok'
        2 = 'precondition'
        3 = 'closure'
        4 = 'build'
        5 = 'busy'
        6 = 'smoke'
        7 = 'refuse'
        # B7：生效面不成立（编译成功但 face/attestation 不成立）——执行体常量见 Plan\Invoke-BuildPlan.ps1。
        8 = 'not-effective'
    }

    # 框架开关白名单（白名单外的一律报错退出 2，禁静默透传）
    Parameters = @{
        '--no-build'           = 'flag'
        '--fast'               = 'flag'
        '--full'               = 'flag'
        '--build-only'         = 'flag'
        '--gate-only'          = 'flag'
        '--diagnose'           = 'flag'
        '--kill-host'          = 'flag'
        '--any-instance'       = 'flag'
        '--smoke'              = 'flag'
        '--no-pause'           = 'flag'
        '--interactive'        = 'flag'
        # 验收收集模式：断言失败不熔断，跑完整脚本后统一入账（FILEDRIVEN_HALT_ON_FAILURE=off）。
        # 名字避开 Invoke-Frame 的 -Collection 前缀，否则会在分发器层被参数绑定吞掉。
        '--collect-all'        = 'flag'
        # 交互入口用例直通：值 = 路径式编号（1-12-2 / 2-*），转发为运行器的位置参数 $ScriptName。
        # 名字避开 Invoke-Frame 的 -Case / -Launch 参数，否则进不了 RawArgs。
        '--launch-case'        = 'value'
        '--contract-preflight' = 'value'
        '--intent'             = 'value'
        '--log'                = 'value'
        '--configuration'      = 'value'
    }

    # 原样转交宿主的参数（值型：无 '=' 时吞下一个非 '--' token）
    Passthrough = @('--file', '--script', '--exec', '--cli', '--config', '--mode', '--batch', '--no-gui', '--help')

    # 入口根（覆盖范围的唯一定义，K7 判据的扫描面由此推导；门禁不得自选扫描根）
    # 该值参与 K7：移动它=改声明，改声明就必须重新满足「登记的必须存在」。
    EntryRoot = 'EnableMent'

    # 入口映射：入口根下每个 *.bat（递归）恰映射到一个 id（K7 判据：双向覆盖，禁扫到谁算谁）
    #   Kind = launch：启动入口（经 Invoke-LaunchBootstrap 转发；受零逻辑/产品绑定约束）
    #   Kind = tool  ：非启动入口（双击可用的工具；须给 Reason 显式豁免，且不得 `set ROOT=%~dp0` 直取自身目录）
    Entries = @{
        gui          = @{
            Kind        = 'launch'
            Script      = 'UI启动.bat'
            Args        = @()
            Env         = @{}
            Interactive = $false
        }
        interactive  = @{
            Kind        = 'launch'
            Script      = '交互启动.bat'
            # Args 为空：Interactive 模式由本表 Interactive=$true 表达（Invoke-LaunchEntry S2），
            # 且 --log 在交互宿主是「日志查询命令」，与 Launcher 的「日志分类过滤」同名不同义。
            Args        = @()
            Env         = @{
                FILEDRIVEN_BATCH_NAME   = '交互启动测试'
                FILEDRIVEN_BATCH_SOURCE = '交互启动.bat'
                FILEDRIVEN_BATCH_DESC   = '从交互启动.bat 启动的测试运行'
                # 过程日志回显：运行测试GUI模式.ps1 读此值并以 --log-mode 传给 Launcher；
                # 缺省 database 只落库不打印（旧 bat 的 console 语义在启动面重构时丢失）。
                LOG_OUTPUT_MODE         = 'console'
            }
            Interactive = $true
        }
        distribution = @{
            Kind        = 'tool'
            Script      = 'Build-Distribution.bat'
            Reason      = 'Runtime 分发构建工具（双击入口，非 GUI/交互启动）：不承担 -Product 绑定与 Invoke-LaunchBootstrap 转发，受工具入口自定位判据约束'
            Args        = @()
            Env         = @{}
            Interactive = $false
        }
    }

    # 启动上下文（空值才注入；调用方显式设置优先）
    # FILEDRIVEN_LAUNCH_DECISION 不登记于此：判定行是运行期产物（执行体 S3 单点写入，子进程继承），
    # 常量表登记空串会让 K8「禁注入空值」与占位语义互斥（S1 先于 S3 判定 ⇒ 每次启动都 exit 2）。
    Environment = @{
        AGENT_DATACENTER_ROOT_CELL          = '1'
        FILEDRIVEN_REQUIRE_ASSEMBLY_CLOSURE = '1'
        FILEDRIVEN_BATCH_NAME               = 'UI 启动测试'
        FILEDRIVEN_BATCH_SOURCE             = 'UI启动.bat'
        FILEDRIVEN_BATCH_DESC               = '从 UI启动.bat 启动的 GUI 模式运行'
    }

    Window = @{
        HoldOnExit    = 'until-key'
        HoldOnFailure = 'always'
        Title         = 'FileDriven Launcher'
    }

    Trace = @{
        Dir      = 'Data\Tests\launch'
        Tee      = @('stdout', 'stderr')
        KeepDays = 14
    }

    Gates = @('LaunchEntrypoint', 'LaunchContract', 'LaunchExitCodes', 'LaunchTrace')
}
