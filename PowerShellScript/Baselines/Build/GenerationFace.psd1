@{
    # ===== GenerationFace 门禁基线（单源；守卫 = Operation\DSL\Meta\Check-GenerationFace.ps1）=====
    # 语义：装载面（运行时）== 构建产物 == 宿主自述（attestation）三代合取。
    # 每条事实必带 Origin/DueWhen（四分事实见 Baselines\README.md）。
    Schema = 'gate-baseline-v1'
    Gate   = 'GenerationFace'

    # 装载面 id（对应 build-graph.psd1 的 faces 键）。
    FaceId = @{ Value = 'agent'; Origin = 'Derived'; DueWhen = '' }

    # 正对照下限：代表件数须 ≥ 此值（防判据无标的假绿）。
    MinReps = @{ Value = 6; Origin = 'Derived'; DueWhen = '' }

    # 代表件（Agent 面 + 共享核心件；与构建产物清单驱动互补）。
    Members = @{ Origin = 'Derived'; DueWhen = ''; Value = @(
        'Agent.Launcher.dll',
        'Agent.Modules.dll',
        'Share.HostAssembly.dll',
        'Share.Conversation.dll',
        'Plate.HtmlViewer.dll',
        'WorkFlowMethod.dll'
    ) }

    # 拆分程序集由产物清单驱动（新增 Agent.*.dll 自动纳入；手工清单必然漂移）。
    MemberGlobs = @{ Origin = 'Derived'; DueWhen = ''; Value = @('Agent.*.dll') }

    # G7（宿主自述）档位：宿主首次启动写出 attestation 后翻 true。
    # 关闭期间报告显式列出 'attestation: pending'（不是静默跳过，也不是假绿）。
    AttestationRequired = @{ Value = $false; Origin = 'Derived'; DueWhen = '宿主写出 Runtime\Plugins\Agent\loaded-face.json 后翻 true' }

    # 构建回执（buildId 对账用；缺失 ⇒ G7 判 Unavailable）。
    ReceiptRelative = @{ Value = 'BuildOutput\.build-gate\receipt.json'; Origin = 'Derived'; DueWhen = '' }

    # 代清单（D1）：构建收尾唯一写点 = Projects\BuildFramework\Identity\Write-GenerationIdentity.ps1。
    # G10/G11 的唯一读取面；缺失 ⇒ 代身份不可判（可见化，Enforce 档判红）。
    GenerationRelative = @{ Value = 'BuildOutput\.build-gate\generation.json'; Origin = 'Derived'; DueWhen = '' }

    # G10/G11 档位：false = shadow（只可见化）；翻 true 条件 = attestation-v2 与 generation.json 同时在位且 mismatches=0。
    GenerationIdentityRequired = @{ Value = $false; Origin = 'Derived'; DueWhen = 'attestation-v2 与 generation.json 同时在位且 mismatches=0 后翻 true' }

    # 不动点上限（K_MAX）：作用域判据「同一输入两次求值必须同结果」的迭代上限（plan run 消费）。
    # 禁在脚本内写隐式常量；改行为 = 改此行（声明面）。
    KMax = @{ Value = 3; Origin = 'Derived'; DueWhen = '' }

    # 闭包上限（max_projects）：独立基线，禁由被判定结果反推（派生值会让 [C4] 恒真 ⇒ 判据空转）。
    # 消费方 = New-LaunchBuildPlan.ps1（票据声明）+ Resolve-BuildPlanProjectClosure [C4]。
    MaxProjects = @{ Value = 512; Origin = 'Derived'; DueWhen = '' }
}
