@{
    # ═══════════════════════════════════════════════════════════════════════════════════════
    # 守卫登记面（guard-roster-v1）—— 单一真源：守卫「是否在跑」由本文件回答。
    #   为什么需要：Guard/ 目录里的脚本不会自动被 launcher/build 调用；不登记 = 死脚本。
    #   两条硬规则：
    #     1) 登记必须带 ReverseVerification（伪造违规会红的证据命令 + 实测退出码），否则视为未登记；
    #     2) Kind='PeriodicGate' 的守卫必须同时有 GateManifests 行（两条腿都要在）；
    #        Kind='PreDeleteTool' 的守卫必须写 CallSite（谁在什么流程里调用），否则视为未接线。
    #   成本实测（2026-11-11，本机）：Rendering 边界 2.7s；跨模块符号扫描 83.5s（全量递归）。
    # ═══════════════════════════════════════════════════════════════════════════════════════
    Schema = 'guard-roster-v1'

    Guards = @(
        @{
            Name   = 'FrontEndDrivenRenderingBoundary'
            Script = 'Frame\PowerShellScript\Guard\Assert-RenderingPlatformBoundary.ps1'
            Kind   = 'PeriodicGate'
            GateKey = 'FrontEndDrivenRenderingBoundary'
            Owner  = 'FrontEndDriven'
            Purpose = 'Rendering 平台边界白名单闭包：只允许 8 个已登记文件使用平台命名空间；新增即红、白名单条目失效也红'
            Cost   = '2.7s（Rendering 下 41 个 .cs）'
            Tier   = 'fast'
            ReverseVerification = @{
                Command = 'Assert-RenderingPlatformBoundary.ps1 -MinFileCount 100'
                Expect  = 1
                Evidence = '2026-11-11 实测 EXIT=1：[FAIL] 假绿防护：Rendering 下 *.cs 仅 41 个，低于下限 100'
            }
        }
        @{
            Name   = 'CrossModuleTypeReferences'
            Script = 'Frame\PowerShellScript\Guard\Assert-CrossModuleTypeReferences.ps1'
            Kind   = 'PreDeleteTool'
            # 工具本体是参数化的（-OwnerPath/-Symbols），只能按次调用；
            # 它在调度里的「在跑」由自测门禁 CrossModuleGuardSelfTest 证明（见 GateManifests）。
            GateKey = 'CrossModuleGuardSelfTest'
            Owner  = 'WorkFlowMethod'
            Purpose = '删除/改名类型或命名空间前，扫归属模块外的引用；有命中即 exit 1 拒绝删除'
            Cost   = '83.5s（Frame/CsharpPrj + Projects + Environment 全量 .cs/.json/.ps1/.csproj；参数化，非周期）'
            Tier   = 'manual'
            CallSite = '删除/移动/改签名流程的前置步骤：Assert-CrossModuleTypeReferences -OwnerPath <模块根> -Symbols @(''A'',''B'')'
            SelfTest = 'Frame\PowerShellScript\Guard\Tests\Test-AssertCrossModuleTypeReferences.ps1'
            ExitContract = @{
                Pass        = 0
                Violation   = 1
                Undecidable = 2
                Invocation  = 'powershell -NoProfile -ExecutionPolicy Bypass -File <script>'
                Note        = '必须用 -File：`powershell -Command "& ''<script>''"` 会把子进程的 exit 2 压成 1，「不可判定」会被误读成「有违规」'
                Evidence    = '2026-11-11 实测：正确数组调用 → [REFUSE] exit 1（TypeConverterAdapter 4 个跨仓消费者，第一条命中在 Environment\CentralTest）；-Symbols "A,B" → [INVALID] exit 2；干净用例 → exit 0'
            }
            ReverseVerification = @{
                Command = 'powershell -NoProfile -ExecutionPolicy Bypass -File Frame\PowerShellScript\Guard\Tests\Test-AssertCrossModuleTypeReferences.ps1'
                Expect  = 0
                Cases   = '6 用例：REFUSE(exit1) / 干净(exit0) / 参数非法单串逗号(exit2) / 配置命中不可判定(exit2) / 文件不可读(exit2) / 子串排除不误报(exit0)'
                Evidence = '2026-11-11 实测 PASS=6 FAIL=0（10.9s）；另侧：以 WorkFlowMethod.LoopFramework 3 个命名空间实测 [REFUSE] exit 1，命中 72 处、头三条即 3 个 Agent 文件'
            }
        }
        @{
            Name   = 'SymbolLivenessEvidence'
            Script = 'Frame\PowerShellScript\Guard\Assert-SymbolLiveness.ps1'
            Kind   = 'PreDeleteTool'
            # 参数化工具（-SymbolList / -ExpectDead）：无参数调用 exit 2，不构成周期门禁，
            # 故**不登记 GateKey**（悬空 GateKey 等于「指向不存在的门」）。「在跑」由 CallSite 规定的
            # 删除前置流程 + 本档 ReverseVerification 的实测退出码证明。
            Owner  = 'FrontEndDriven'
            Purpose = '删除结论多轴证据卡：大小写不敏感 + 配置词表 + new/static-new/DI/反射；-ExpectDead 有任一证据即 exit 1'
            Cost   = '参数化非周期；全量 10083 文件（.cs 8585）'
            Tier   = 'manual'
            CallSite = '删除/判死前置：Assert-SymbolLiveness -SymbolList ''A,B'' -ExpectDead（与 Assert-CrossModuleTypeReferences 成对）'
            ExitContract = @{
                Pass        = 0
                Violation   = 1
                Undecidable = 2
                Invocation  = 'powershell -NoProfile -ExecutionPolicy Bypass -File <script>'
                Note        = '2 = 参数非法（未给符号 / 逗号串 / Root 或三个扫描根不存在）；扫描面低于 -MinFiles 走 exit 1（假绿防护，与违规同码，调用方必须读 [FAIL] 文案区分）'
                Evidence    = '2026-11-11 实测：-SymbolList SkinDecorator -ExpectDead → exit 1；不带参数 → exit 2'
            }
            ReverseVerification = @{
                Command = 'Assert-SymbolLiveness.ps1 -SymbolList SkinDecorator -ExpectDead'
                Expect  = 1
                Evidence = '2026-11-11 实测 EXIT=1：[FAIL] -ExpectDead：存在实例化/DI/反射/配置/生产引用证据'
            }
        }
    )
}
