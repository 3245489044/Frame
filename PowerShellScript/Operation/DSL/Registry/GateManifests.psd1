# 本文件由 Generate-GateSurface.ps1 从 Gate\Spec\*.gate.psd1 生成，禁止手改。
# 作者面：*.gate.psd1；本文件仅是调度投影（gate-manifest-v2 形状）。
# Mode 投影：Enforce -> Check；Report -> Report。翻档只改 spec.Mode。
@{
    ActionCatalogSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Family = 'Contract'
        Form = 'SingleSource'
        Note = '动作目录单源：运行期 CommandSystemCoordinator.RegisteredActions → 加载期 CommandLineValidator.SetRegisteredCommands 投影（FileDrivenPipelineRunner 恒注入）∧ wait-until 能力在位 ∧ 正/负对照'
        Tier = 'fast'
    }
    ActorBindingSingleWriter = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '执行体身份单写（K-2）：AgentStatus.TryAdd 仅允许 ActorBinding/SnapshotMergePolicy/JsonConverter 三处（身份/合并回填/反序列化）· 裸改写=0 · ActorIdentity.Resolve 定义恰 1 · ReadActorId 读点带 preferred；正/负对照'
        Tier = 'fast'
    }
    ActorInvocationSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '调用登记单源（P5′/P8′）：ActorInvocationLedger.Record 生产写点恰 1（AgentTaskPool 活入队单点）· ResultObservationLedger.Record 写点恰 1（SubAgentResultPublisher）· 行必含 InvocationId · 同 TaskKey 幂等（TryAdd）；正/负对照经真实扫描函数'
        Tier = 'fast'
    }
    ActorObservationEmptyReason = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'Boundary'
        Note = '执行体观测空态/结果可见（NoSilentOutlet）：EmptyText/NotAttachedText · 声明/任务/全局 scope/无调用归因键（单一常量源 ActorResultReasons）· 未登记调用结构码 · 基础提示词折叠区（PromptSurface/actor-base-prompt）· 能力目录已退役（无 actor-dir/ActorDirectory）· 结果通道（Node/Ktf/None+原因）唯一写点在位 · 结果账非法输入拒绝不抛（E9）'
        Tier = 'fast'
    }
    ActorObservationSurface = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'Consistency'
        Note = '执行体观测面（P5′-P7）：合同/调用投影/合并/Hub/视图投影/调用台账/结果账/事实源在位 · UI 视图层零直读 · 单一入口 · 全局 scope · 层级适用性（ActorApplicability.For）被消费 · 身份列只取 Id · 执行体面零控制 · 声明不产行顺序判据（S7b）· 提示词快照读取单点（S11）· 阶段词表 + Normalize 同义词映射对拍（S12）；正/负对照经真实分类函数'
        Tier = 'fast'
    }
    AgentBuildPoint = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '装配入口唯一 + 根引导唯一 + 绑定先于解析（INV-1 / INV-3 / INV-4）'
        Tier = 'full'
    }
    AgentDataSeparation = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'Consistency'
        Note = 'Agent 数据与代码分离聚合门禁（D1–D5）'
        Tier = 'full'
    }
    AgentDecisionCoreBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'Boundary'
        Note = '[F-66] Agent 侧不得引用确定性核心状态化承载（LoopStateStore / CoreStateView）'
        Tier = 'full'
    }
    AgentDefaultDispatch = @{
        Args = @{}
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '默认路由（P5-A/B）：结构化意图 → 标签 → 执行腿成对；file 标签/执行腿经声明键驱动（R-07 迁移至 Frame DSL\Agent，唯一实现）'
        Tier = 'fast'
    }
    AgentFrameworkSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '四个横切关注点框架单源 D1–D11：诊断载体（IDiagnosticsSink）/ 回退姿态（FlowPosture）/ 键寻址（KeyAddressing）/ 簿记流模板（BookkeepingFlowCatalog）/ 取参单源（WorkflowContextParams）/ 簿记流执行器构造点（BookkeepingFlowAssembly）/ 姿态收口台账（D9：RequireFlow 装配点，批次 C 后由 Baselines\Node\AgentFrameworkSingleSource.psd1 的 PostureRequireFlowRequired 翻转生效）/ 读组装组合点（D10）/ 运行期本地流 msgId 单源（D11：统一 DiagnosticsCodes + context）；基线单源 = Baselines\Node\AgentFrameworkSingleSource.psd1（SR-2a 已由遗留子根并入规范根）'
        Tier = 'full'
    }
    AgentHostAdapterSize = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'Agent.HostAdapter ≤ 1500 行 ∧ UI 类型 token = 0 ∧ 中文字符串字面量 = 0（薄适配器不得长成第二个 UI 层）'
        Tier = 'full'
    }
    AgentLayerBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Mode = 'Report'
        Note = 'Agent 运行层/UI 层边界（INV-L1..L6 + MP-1/4/7）：Report 档，只报数不阻断'
        Tier = 'full'
    }
    AgentModulesFrameworkLayout = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'Boundary'
        Note = 'Agent.Modules.Framework 归属唯一 / 契约不内联 / 依赖方向 / 零 Agent 件可见化；C5 正负对照（内存合成，零侧写）'
        Tier = 'fast'
    }
    AgentOrchestrationFlow = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = 'Agent 编排归流 E1–E13（声明真源/单步体/静默基线/入参三方对账/调用点与命名空间取值点基线/fn 常量双源对账）'
        Tier = 'full'
    }
    AgentProcessSurface = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'SingleSource'
        Note = '过程面单源守卫：键文法(ProcessKeys) / 事件类别(ProcessNodeKinds) / 进度接收器(SyncProgress)'
        Tier = 'full'
    }
    AgentRuntimeSlots = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Boundary'
        Note = '承载面 K10（S1/S2 静态可变槽）+ 取用面 S4–S8（键值唯一 / 键↔宿主 1:1 / 取用面类型化 / 声明↔形态集合相等〔B2-c〕 / 跨代句柄禁令〔B5-a〕）；-WriteManifest 为写操作，聚合器禁用'
        Tier = 'full'
    }
    AgentRuntimeUIConfig = @{
        Args = @{}
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '默认校验模式；-FailOnWarning 为严格模式（默认关闭）'
        Tier = 'full'
    }
    AgentRuntimeUIConfigFreshness = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = 'AgentRuntimeUI 配置新鲜度（A1-b）：源（Information 资源仓 JsonConfig）→ 产物（FileDriven 宿主 Configs）**结构包含**判据（事件键 + 绑定引用；容忍产物独有派生键 themeSpec/templatePacks）+ JSON 形态可解析 + 正/负对照；治「改了配置但产物滞后 ⇒ 运行不生效」静默'
        Tier = 'fast'
    }
    AgentSemanticsLeak = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = 'Agent 领域语义泄漏（Frame 不得持有 Agent 产品语义）：A1 AgentUi_ 函数名 / A2 Agent 交互命令词 / A3 终答语义旧类型名 / A4 using Agent. = 0；负对照 -NegativeControl'
        Tier = 'full'
    }
    AgentSpec = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = 'agent 识别声明守卫 A1–A8：每个 agent 目录齐备（recognizers.json + round-shape.ushar）/ default 非空且 ∈ kinds / match 仅结构谓词 / 禁过程语义键 / 映射闭合（conversation-canon）/ 正负对照（缺 default、含 step 键必红）'
        Tier = 'fast'
    }
    AgentStorageIsolation = @{
        Args = @{}
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'Boundary'
        Note = 'AgentStorage 零落盘/零 SQLite 门禁（worker 根无 *.db*；strict 模式需 -ProbeReport + sessionServiceCalls>0）'
        Tier = 'fast'
    }
    AgentUiFree = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'Agent 子树零 UI 类型/命名空间（UiBackend/FrontEndDriven/HtmlViewer/RenderOutput/ConversationPageRenderer 等）；白名单 Agent.HostAdapter；命中计数 ≤ 冻结基线（只降不升）'
        Tier = 'full'
    }
    AnalysisDocGrounding = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '分析文档根因对账（G5/R5）：opt-in（marker: grounding:tri-state）文档的「根因」章节内容行须三态标注（事实/建议/待核实）+ 反引号仓库相对路径 token 须在磁盘存在'
        Tier = 'fast'
    }
    AnswerIdentity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '终答事实可达性（治“有事实、无答案”假绿）：A1 answer-facts 声明闭合 / A2 单写者含 terminal=true 分支 / A3 true 写入恰 1 处 / A4 端点接线 / A5 MarkFact 单点；常量 false 负对照必红'
        Tier = 'fast'
    }
    AntiPatternFamily = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '反模式族守卫（P9）：clinerules\formula.md §8（族=通用规则单表）C1 族唯一/件数 ≥ 基线 · C2 covered ID 形态合法且全局唯一（每条恰属一族）· C3 crit∈{macro,micro} · C4 通用规则列非空 · C5 通用规则符号可解析（回指已注册定义点）· C6 ID 集合守恒（covered ⊇ 基线，只增不减）· C7 正/负对照；基线 = Baselines\Meta\AntiPatternFamily.psd1；-WriteBaseline 为写操作，聚合器禁用'
        Tier = 'fast'
    }
    AspectGainDelta = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '切面增益差门（G1–G5）：增益模型单源 · 片段区间构造点=2 · 达标率公式单源 · [Fragment] 声明≥3 · 可疑项有消费 · 负对照必红'
        Tier = 'fast'
    }
    AssemblyClosure = @{
        Args = @{
            Check = $true
        }
        Carrier = 'assembly-closure.json ∪ deps.json ∪ 文件系统（A1 根/清单、A2 资产闭包、A3 归属唯一、A4 正对照）'
        Domain = 'Meta'
        Expect = 0
        Family = 'Closure'
        Form = 'Closure'
        Note = '装载组三段闭包；缺件即红并列出资产/清单；实现单源 Share\AssemblyClosure\AssemblyClosure.psm1'
        Tier = 'fast'
    }
    AssemblyStepSpans = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'SingleSource'
        Note = '装配步骤可归因（S1–S4）：进入即落点 / 成功失败双向耗时 / 静默看门狗 / 词表合法；正负对照 8 例'
        Tier = 'fast'
    }
    AssemblyVerdictClosure = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '装配裁决闭门：AV1 位置对账未解析必红 / AV2 就绪覆盖显式声明 / AV3 指标口径与节点域一致 / AV4 调用面 Shadow 可追溯或可阻塞 / AV5 边准入声明为空不可默认可过 / AV6 声明孤儿默认姿态可判 / AV7 部署存在≠被引用 / AV8 聚拢健康与封存内容判据 / AV9 VM 占位不得据此判过；九组正负对照 + 存量逐条豁免'
        Tier = 'fast'
    }
    AxisDispatchExact = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Form = 'SingleSource'
        Note = '轴分派精确键（A4）：空键回退默认项计数=0 / KeyedAxisSet 定义点=1 ∧ 使用点≥1（正对照）/ 扫描面非空；负对照（-SelfTest）必红'
        Tier = 'fast'
    }
    AxisVocabularyParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = '轴词表一致（A1/A2/A3）：声明 ui-axis.ushar ≡ 生成常量 GeneratedUiAxis（双向差集=0）/ 每轴项数≥1 / order 唯一；负对照（-SelfTest）必红'
        Tier = 'fast'
    }
    BakeFramework = @{
        Args = @{}
        Domain = 'Build'
        Expect = 0
        Note = 'CsharpPrj 权威烘焙框架治理 1–6 + 共享边界程序集 7–10（权威副本在册 / 副本外溢=版本偏斜面 / 不源码重编译 / props⇄C# 清单对账）+ 烘焙新鲜度；-Configuration 切换配置，默认 Debug'
        Tier = 'full'
    }
    BakeRefsCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '烘焙引用覆盖面：具名清单条目棘轮 + 消费方输出携带的 Frame 程序集必须全部在具名清单内（未登记 ⇒ 迁移盲区）+ 扫描面正对照；类型级覆盖待 Roslyn 索引'
        Tier = 'fast'
    }
    BasePromptNotDirectEdit = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '基础提示词不是可写文本字段：声明面必须给 selection facet，且不得出现 prompts 域直写目标'
        Tier = 'fast'
    }
    BatchLineEndings = @{
        Args = @{}
        Domain = 'Process'
        Expect = 0
        Note = '默认检查模式；-Fix 为写操作，聚合器禁用'
        Tier = 'full'
    }
    BatchScope = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '批次授权单守卫 B0–B3（过程层 P1/P2/P6）：实际改动集（git status，含子模块）⊆ 活动批 allowSet ∪ derived ∪ preexisting；denySet 面禁改；正/负对照防假绿。授权单路径单源 = Baselines\Process\BatchScope.psd1（Docs\analysis\2026\10\10.5\2026-10-05-过程层缺陷结构治理.batches.json）；授权单缺件 ⇒ 灰度 warn'
        Tier = 'full'
    }
    BatchStoreSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '存储层批量单源守卫（R0/R5）：批量读/写/删唯一构建点 = StorageFramework\Batch\（IBatchStore）· 存储层批量零领域字面量 · 批写批删无裸连接 · 正/负对照'
        Tier = 'full'
    }
    BinaryContract = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '二进制契约漂移（BCD）判定：面（探针目录有序集合）+ P1 符号闭包（TypeRef/MemberRef 须在目标程序集元数据解析，含 TypeForwardedTo）+ P2 依赖指纹（旁车 <asm>.contract.json）+ P3 内容级单副本（同名不同内容=偏斜面）+ 正/负对照；基线 = Baselines\Build\BinaryContract.psd1'
        Tier = 'fast'
    }
    BootRouteAuthority = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Hosting'
        Form = 'Consistency'
        Note = '启动路由权威：boot 不得含自检页（相位 kind / 页面 pageKind 双向判据）· Content 作用域至多一处 · 内容页必须声明 pageKind=content · 相位 kind 受控词；缺声明即红（禁按文件名识别）'
        Tier = 'fast'
    }
    BuildAcceptanceSchema = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '结果账结构：schema=build-acceptance-v1 / state 受控词 / facts.convergence 字段完备（判定单源=PlanRun，本门不判真假）'
        Tier = 'fast'
    }
    BuildClosure = @{
        Args = @{
            Check = $true
        }
        Carrier = 'BuildTargetMap.props 的 BuildProfiles.launch ∪ assembly-closure.json ∪ 脚本文本结构'
        Domain = 'Meta'
        Expect = 0
        Family = 'Build'
        Form = 'Closure'
        Note = 'K1 launch ⊇ required 装配组 buildTarget / K2 禁内联产品清单 / K3 清单就绪 / K4 正对照'
        Tier = 'fast'
    }
    BuildFactKernel = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = 'F1 通用内核 K1–K6：schema/接口冻结 · 17 项合成契约 · 授权重建审计 · 消费方零改动 · 三类负对照'
        Tier = 'fast'
    }
    BuildFactParity = @{
        Args = @{
            Check = $true
            Runs = 20
            SelfTest = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '稳定输入下连续 20 次路径集一致；并发写入轮次记 unstable 且不计入 20 次。'
        Tier = 'full'
    }
    BuildFactSingle = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = 'F0 单实现棘轮：旧哈希 5/Get-FileHash 7/git 12/旧闭包 5/NoCache 4 只降不升；-Final 校验唯一规范接口'
        Tier = 'fast'
    }
    BuildFrameworkModules = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '模块归属/依赖方向/单一实现/体量守卫（C1–C8）：文件归属唯一 · .psm1 落点 · M5 禁反向依赖 Entry · M4 禁依赖 M5 · Entry 禁 dotnet publish · 同名函数恰一处 · 正/负对照'
        Tier = 'full'
    }
    BuildGraph = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '唯一手写构建图：schema 可解析 / 生成物逐字一致 / 消费边与画像可解 / launch 声明点=1 / 负对照必红'
        Tier = 'fast'
    }
    BuildImpactSingle = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '影响判定单源：Resolve-BuildImpact 定义点=1 / Resolve-BuildRunScope 只投影 / Unknown 有消费点 / 复制实现必红'
        Tier = 'fast'
    }
    BuildLayout = @{
        Args = @{
            Check = $true
        }
        Carrier = 'props 文本结构（<OutputPath> 含 $(Configuration) / 生成件 Import）+ 文件系统（扁平权威层=0）'
        Domain = 'Meta'
        Expect = 0
        Family = 'Build'
        Form = 'Closure'
        Note = 'L1 配置层必备 / L2 自包含 props 必须 Import 生成件 / L3 扁平层允许 0 / L4 正对照'
        Tier = 'fast'
    }
    BuildPhaseCoverage = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '时间可归因（未归因缺口 ≤5%）：gates.json totals 段字段齐备 ∧ Σ覆盖段/total_ms ≥ 0.95 ∧ execute 子账闭合 ∧ refs ⊆ evidence；no-op/旧账本可见跳过；负对照 = -SelfTest（全覆盖绿 / 覆盖不足红 / 子账不闭合红 / 缺段红）'
        Tier = 'fast'
    }
    BuildPlanBudget = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '计划预算棘轮（载体 = Data\Tests\build-plan\<plan>\gates.json 结构事实）：msbuild_invocations/phase ≤ 1 ∧ asserts/plan ≤ 1 ∧ elapsed_ms ≤ 180000；账本缺失 ⇒ 可见跳过（-RequireLedger 判红）；负对照 asserts=2 必红'
        Tier = 'fast'
    }
    BuildPlanClosure = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '计划工程闭包：上游 ProjectReference 递归 + 公开面直接消费者（深度 1）+ 拓扑序 + 非空/上限 + 上限判据自证（单一实现 = BuildPlanCompiler）'
        Tier = 'fast'
    }
    BuildPlanSchema = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '构建计划声明结构事实：必填键 / 枚举闭合 / 工程存在且为 .csproj / 禁 .sln / id 唯一 / 正负对照跑同一编译器'
        Tier = 'fast'
    }
    BuildPlanScope = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '冻结后作用域判据：实际改动集（主仓+子模块）⊆ 计划工程目录 ∪ 计划自身产物；kind=launch 显式跳过（构建票据不是改动声明）'
        Tier = 'fast'
    }
    BuildPlanSingleActive = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '活动计划（kind 分槽）：Build\ 顶层各 kind 至多 1 份（build.entry.ushar / launch.entry.ushar）；归档目录只允许 state=closed 的历史计划'
        Tier = 'fast'
    }
    BuildReasonVocabulary = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = 'reason 词表单源：Codes 非空且取值唯一 / reason 文本字面量写点=0（只允许 New-BuildReasonText 投影）'
        Tier = 'fast'
    }
    BuildReceiptBinding = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '两阶段账本绑定：receipt 绑定既有 intent（buildId 相同）/ origin=built 必须有凭据 / 回执域 ⊆ 声明面生产者域'
        Tier = 'fast'
    }
    BuildScopeClosed = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '引用闭合门控：Test-BuildReferenceClosed 定义点=1 / -NoProjectReferences 传参点=1 / 传参由闭合开关驱动 / 去包裹必红'
        Tier = 'fast'
    }
    BuildScopeProjects = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '构建作用域展开：launch profile 每个 target 可展开为非空且存在的 .csproj 集（单一实现 = Share\Build\BuildScopeProjects.psm1）；伪造 id 负对照必红'
        Tier = 'fast'
    }
    BuildTargetMap = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '共享映射自洽：Schema / psd1 规则 + props 构建图（目标/插件/profile/分发源存在与引用可解析）/ 工程覆盖 / 正负对照'
        Tier = 'full'
    }
    BulkThreshold = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '双原语（Patch / BulkReplace）：变比率计算与 BulkReplace 分支在位，阈值来自配置；判据载体 = Gate\Spec\BulkThreshold.gate.psd1（原基线误指 HtmlAssetRegistry.cs，JS 原语已迁 Assets\scripts\reconcile.js）'
        Tier = 'fast'
    }
    CallGovernance = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Family = 'CallGovernance'
        Form = 'Boundary'
        Note = '调用治理执行体（治“声明层无执行体”）：G1 策略声明闭合 / G2 原语零运行 / G3 入口接线(exit 3) / G4 归属查表只读 / G5 入参 fail-fast / G6 公理可回溯 / G14 裸 shell 入账链 / G15 批量定位单入口；缺码·含 dotnet·含写盘·手写递归枚举·编辑相位构建 负对照必红'
        Tier = 'fast'
    }
    CanonicalForm = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = 'CanonicalForm 结构守卫 C1–C5（P3-5）：映射单源 conversation-canon（unmapped 末路在位）/ 类型闭合（未映射 type 必拒、禁 Default 冒充）/ 边闭合（无悬空边）/ 属性闭合（受控键）/ 负对照（type=Foo 必红）'
        Tier = 'fast'
    }
    CanonReplay = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Meta'
        Form = 'Consistency'
        Note = '重放对拍守卫 R1–R3（P2-4 / A-3 / A-5）：同一输入两次重放 hits 键集逐项相同（幂等）/ 完整性账平 / 人为删帧后差集非空（防对拍恒绿）'
        Tier = 'fast'
    }
    CapsuleAdmission = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '胶囊准入五条（类别/引用/预算/血缘/丢弃）+ 阶段转移：拒绝码 capsule-rejected:* 可达'
        Tier = 'fast'
    }
    CapsuleRefsResolvable = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '引用完整：前缀词表单源（node/frame/round）且准入按前缀 + resolver 判定'
        Tier = 'fast'
    }
    CapsuleTimelineSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '上下文面单源：分区声明/注册键/模型 id 三处逐字/唯一解析/无定时器'
        Tier = 'fast'
    }
    CardBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'Card 中性契约边界：CB-1 契约零依赖 / CB-2 适配器单边引用（Agent→Contract，Engine→Contract+Scene，禁互引/禁 Frame）/ CB-3 契约公开面无委托与句柄 / CB-4 契约副本唯一（Shared\CsharpPrj）；自带 Good/Bad 自证 + -NegativeControl'
        Tier = 'full'
    }
    CarrierKeyTemplateParity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Family = 'Declaration'
        Form = 'Consistency'
        Note = '载体键模板对拍（R5/B1）：graph.endpoint 载体的 key= 形状必须恰命中一个 */Endpoint 面模板（唯一承载）；边名不得模板化；负对照（无候选/多族歧义/边名模板化）必红'
        Tier = 'fast'
    }
    CarrierNeutral = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = 'Composer/Projector 零载体字面量（载体词只允许在 surface-map 声明面）'
        Tier = 'fast'
    }
    'CF-T-01-LevelingStatic' = @{
        Args = @{
            Check = $true
        }
        Carrier = 'Projects\Plug\Agent\leveling.json（rules/external）× ConstraintWall.settings.psd1:KernelDirs × Agent 源码与 csproj 工程图'
        Domain = 'Constraint'
        Expect = 0
        Note = '分级静态接线：external 必须解析出 ≥1 条目录（KernelDirs 缺失/为空 ⇒ 分级静默不生效，必须判红）／声明自洽（dir 有实体、同目标不同级）／声明根全域无未定级 *.cs／csproj ProjectReference 与 Agent 树内 using 的越级依赖／GlobalUsings 按消费工程归级一致性；判据单源 Modules\Constraint\ConstraintLeveling.psm1；负对照'
        Tier = 'full'
    }
    'CF-T-02-PathKeyIntegrity' = @{
        Args = @{
            Check = $true
        }
        Carrier = 'Baselines\Constraint\CF-*.psd1（FileCounts）× 全仓 .cs 语义键索引 × _pathkey-ledger.json × shader-gate-baseline.json:retirementCandidates'
        Domain = 'Constraint'
        Expect = 0
        Note = '路径键完整性元门禁：任意基线键指向的实体消失且未显式销账 ⇒ exit 2（已接 PathKeys 的基线）；未迁移基线的死键逐条列出（B3–B8 清单，迁移当天自动升级为 exit 2）。覆盖非 CF-W 的路径基线与符号基线的待销账候选结构'
        Tier = 'full'
    }
    'CF-T-03-RegistryKeySweep' = @{
        Args = @{
            Check = $true
        }
        Carrier = 'ConstraintWall.settings.psd1(FieldForms) × Baselines/Constraint/*.psd1 × _pathkey-ledger.json × _catalog.psd1 × _generated-artifacts.psd1 × GateRegistry.psd1 × PublicApi.json × fallback-registry.json × catch-triage.json × shader-gate-baseline.json × contract-consts.residual.txt'
        Domain = 'Constraint'
        Expect = 0
        Note = '全登记面失效键清扫（一条命令出表）：基线 | 键 | 原指向 | 状态（存活/已移走/已删除/同名歧义/销账/符号键）。手写登记面的死键与同名歧义 ⇒ exit 2；新增未声明适配器的登记面 ⇒ exit 2（禁漏扫）；生成侧产物（PublicApi/catch-triage/residual）的死条目单列[需重生成]'
        Tier = 'full'
    }
    'CF-W-01-DeclarationNoImplRef' = @{
        Args = @{
            Check = $true
        }
        Carrier = 'D 声明面 *.cs 的 using/限定名（去注释）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-01 声明包不依赖实现：D 不得 using 实现命名空间；基线棘轮 Baselines\Constraint\CF-W-01-DeclarationNoImplRef.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-02-DeclarationSurfaceClosed' = @{
        Args = @{
            Check = $true
        }
        Carrier = 'D 声明面 *.cs 的显式禁型 token（去注释）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-02 声明面禁型闭合（显式子集：平台/实现/object/Delegate/dynamic）；基线棘轮 Baselines\Constraint\CF-W-02-DeclarationSurfaceClosed.psd1；完整闭合标 attest；正负对照'
        Tier = 'full'
    }
    'CF-W-03-ImplNoMutableConfigRef' = @{
        Args = @{
            Check = $true
        }
        Carrier = '核心目录 *.cs 的显式配置类型声明（去注释）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-03 核心目录零可变配置引用：字段/参数/局部/属性显式类型命中；基线棘轮 Baselines\Constraint\CF-W-03-ImplNoMutableConfigRef.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-04-NoConfigMutation' = @{
        Args = @{
            Check = $true
        }
        Carrier = '实现侧 *.cs 的 `<配置接收段>.<成员> <赋值类 op>`（去注释；配置段子集）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-04 实现侧零配置写（可静态确认的接收段子集）；binding.Set/Merge/反射回填仍 attest；基线棘轮 Baselines\Constraint\CF-W-04-NoConfigMutation.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-05-NoConfigConstruction' = @{
        Args = @{
            Check = $true
        }
        Carrier = '实现侧 *.cs 的 new/Deserialize<MutableConfigType>（去注释）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-05 实现侧零配置构造：显式 new/反序列化命中；基线棘轮 Baselines\Constraint\CF-W-05-NoConfigConstruction.psd1；目标态归零；正负对照'
        Tier = 'full'
    }
    'CF-W-07-PlatformTypeQuarantine' = @{
        Args = @{
            Check = $true
        }
        Carrier = '实现侧 *.cs 的路径白名单 × 平台类型 token'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-07 平台类型隔离：WinForms/HtmlHosting/Viewer 边界外禁平台类型；基线棘轮 Baselines\Constraint\CF-W-07-PlatformTypeQuarantine.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-08-NoAmbientLookup' = @{
        Args = @{
            Check = $true
        }
        Carrier = '实现侧 *.cs 的 AppServiceProvider.Resolve / NodePortContractRegistry 明确调用点'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-08 零环境查找（明确调用点面）：.Shared/.Instance 泛化面标 attest；基线棘轮 Baselines\Constraint\CF-W-08-NoAmbientLookup.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-09-NoStaticMutableState' = @{
        Args = @{
            Check = $true
        }
        Carrier = '实现侧 *.cs 的 static 字段/自动属性声明头（去注释）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-09 零静态可变状态：static 非 readonly/const 字段与可变静态属性；基线棘轮 Baselines\Constraint\CF-W-09-NoStaticMutableState.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-10-NoZombieConfigField' = @{
        Args = @{
            Check = $true
        }
        Carrier = '声明面配置字段 × 实现侧读索引（ConstraintFieldIndex，去注释；唯一名可判子集）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-10 配置字段无僵尸：可判子集（唯一名）零读取字段进 ZooBaseline；同名冲突/运行期消费仍 attest；基线棘轮 Baselines\Constraint\CF-W-10-NoZombieConfigField.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-11-ConfigDefaultSingleSource' = @{
        Args = @{
            Check = $true
        }
        Carrier = '实现侧 *.cs 的 `<配置接收段>.<字段> ?? <literal>`（去注释）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-11 配置缺省单源（可静态确认子集）：就地字面量兜底 = 第二真源；缺省模板静态表仍 attest；基线棘轮 Baselines\Constraint\CF-W-11-ConfigDefaultSingleSource.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-12-SemanticReadClassified' = @{
        Args = @{
            Check = $true
        }
        Carrier = '字段分级表 × 实现侧语义字段读取点（ConstraintFieldIndex，去注释）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-12 语义/呈现分级：分级表↔声明面互证；语义读取只允许 Adapter 白名单（本轮为空）；基线棘轮 Baselines\Constraint\CF-W-12-SemanticReadClassified.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-13-SnapshotOnly' = @{
        Args = @{
            Check = $true
        }
        Carrier = '实现侧 *.cs 对 MutableConfigTypes 的裸持有（字段/参数/泛型实参，去注释）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-13 配置只以 ConfigSnapshot<T> 持有（可静态确认的显式类型子集）；var/接口推断与深拷贝不可变仍 attest；基线棘轮 Baselines\Constraint\CF-W-13-SnapshotOnly.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-14-FieldUsageIndex' = @{
        Args = @{
            Check = $true
        }
        Carrier = 'ConstraintIndex 产物（BuildOutput\Debug\ConstraintIndex\FieldUsageIndex.json）的 schema/新鲜度/非空/引用集/未解析接收者'
        Domain = 'Constraint'
        Expect = 0
        Note = '语义字段使用索引自证：Trees/Fields/Accesses 非空；排除装配不得进入引用集；UnresolvedReceivers 棘轮；基线棘轮 Baselines\Constraint\CF-W-14-FieldUsageIndex.psd1；正负对照'
        Tier = 'full'
    }
    'CF-W-16-SingleRenderExit' = @{
        Args = @{
            Check = $true
        }
        Carrier = 'Projects\Plug\Agent\src 内 `UiMarkup.Trusted(` 调用点计数（去注释无关，结构计数）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-16 单渲染出口：页面面唯一受信边界 = ConversationPageRenderer.ExternalHtml（文件:行白名单 + 行内标记）；未登记出口 ⇒ 红；局限 attest：不判是否末端序列化；负对照'
        Tier = 'full'
    }
    'CF-W-17-NoStaticLedger' = @{
        Args = @{
            Check = $true
        }
        Carrier = 'Agent.Ui\Ui\Views 与 Frame Surface 内 `static (readonly) Dictionary<` / `List<` 字段'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-17 零静态可变账本（CW-09 销账项）：账本只经 IOverviewQuery 读快照；负对照'
        Tier = 'full'
    }
    'CF-W-18-ProduceConsumed' = @{
        Args = @{}
        Carrier = 'gather-views.generated.json 的 needs[].domain / produces[].name × Agent/Frame 源码的 ProvideFor 与名称引用'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-18 聚拢产物消费闭合（声明→消费方向）：need 须有 ProvideFor 实现；kind∈{declaration,report,snapshot,node-batch} 的 produce 须有消费点或下游 need；host 结构消费类 kind（dom-region/carrier-artifact/ui-surface）按载体管线判；与 GatherClosure C5（Emit→声明）方向互补。报告模式（Args 空 = 不阻断）；G6 销账死 produce 后改 Args=@{Check=$true}；正负对照'
        Tier = 'full'
    }
    'CF-W-19-NoLocalPlaceholder' = @{
        Args = @{
            Check = $true
        }
        Carrier = '实现目录内占位文案字面量 `"未知"` / `"N/A"` / `"不适用"`（.cs 侧白名单为空；token 定义处已上提为 JSON 声明）'
        Domain = 'Constraint'
        Expect = 0
        Note = 'CW-19 实现层零本地占位（原文档 CW-14 因编号被 FieldUsageIndex 占用而改号）：占位只允许 UnknownTokens（ContractFramework 框架缺省 + 产品覆盖声明）/声明面；负对照'
        Tier = 'full'
    }
    CircuitSemantics = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '电路语义守卫 CS1–CS10：唯一宿主接线 / 禁平行引用抽象定义（负对照=0）/ 引用符号在册 / 轮骨架唯一接线 / 装配域唯一接线（CS5：编排唯一=AssemblyPhaseRunner、配方唯一=框架 DSL、执行外壳唯一，含 RecipeAssembly 正对照）/ CS6 接入面编译入口唯一（负对照=0）/ CS7 接入面禁桩件体（负对照=0）/ CS8 缓存键内容指纹（正对照）/ CS9 编排动作分派配方化（负对照=0：禁 switch(operation.Op) 与漂移兜底；CS9-d 正对照：配方驱动在册）/ CS10 区域子计划编译入
口唯一（负对照=0：CircuitCompiler 之外禁重排配方域+电路域校验；CS10-d 正对照：区域子计划注册表在册）/ CS10-e 区域镜像单一来源（负对照=0：投影/符号定义处之外引用 LoopSymbol） / CS23 递归执行化在册（正对照：RegionNodeBase 执行面 + 能力表 Recursion/BaseCase + 投影 RecursionSymbol 接线） / CS-P1 编译入口唯一（负对照=0：DataCenter/接入面禁自建重排 配方校验→电路校验；正对照=接入面经 CircuitCompiler.TryCompile）/ CS-P2 接入面禁平行执行外壳（负对照=0：new CircuitEngine( / CircuitAssemblyRunner.RunAsync(）/ CS-P3 框架零领域类型（负对照=0：CircuitFramework 内禁 DataCenter./PortStandard/PortImplStandard/PortInstr/PortImplVocabulary；正对照=框架源码在册）'
        Tier = 'fast'
    }
    ClinerulesReferences = @{
        Args = @{}
        Domain = 'Declarations'
        Expect = 0
        Note = '默认即校验；-UpdateIndex 为写操作，聚合器禁用'
        Tier = 'full'
    }
    CommandOutcomeSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '命令出口分面：信封契约唯一 / connector.Project 调用点=1 / RunJson 断言只读 facts（禁 expectedContains 于视图）'
        Tier = 'fast'
    }
    CommandSpecCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Carrier = '源码结构事实：CommandSystemBase 注册动作集（base(entityManager,"x")）vs CommandSpecCatalog 声明集'
        Domain = 'Process'
        Expect = 0
        Note = '命令注册面与声明面一一对应；注册未声明/声明未注册均判红；含正/负对照（声明表掏空即判无标的）'
        Tier = 'fast'
    }
    CommitKernelSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '统一提交内核单源：唯一提交入口/三态裁决单点/观察者单扇出/删除完成判据=Revision（禁无条件 still-exists）/任务删除以 Committed 为准/必需级联纳入完成判据'
        Tier = 'fast'
    }
    ComputeCoreSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Family = 'Declaration'
        Form = 'Boundary'
        Note = '计算内核单源守卫 CC1–CC5：ComputeVm/ComputeProgram 定义点=1 / 内核零 Usharp·DslMethod 依赖 / 扫面非空 / 负对照（第二份 VM、语言依赖样本必红）'
        Tier = 'fast'
    }
    ConcurrencyLayering = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Closure'
        Note = 'B5 分层守卫：L1 通用并发内核零 Frame 引用 / L4 任务编排零 Agent 引用 / Agent 侧不得复活已迁移类型 / 负对照'
        Tier = 'fast'
    }
    ConcurrencyOptionsSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Carrier = '声明键集/生成属性集/schema 属性集/配置根键集 四面对拍 + 源码字面量计数 + 消费方符号存在性'
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = 'C1 spec ⇄ agent-config.ushar 键集；C2 spec ⇄ Generated\ConcurrencyOptions.g.cs ⇄ agent-config.schema；C3 权重/成员上限/静默钳制零回填；C4 UnitTokensPerNode 单声明且 Copy()=0；C5 声明键消费方可检索；负对照 C1/C3/C4/C5 必红'
        Tier = 'fast'
    }
    ConfigPaths = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '配置路径防回潮 P1–P4：C# 消费代码禁 @"Config\..." 与 Path.Combine("Config",...)；Agent 模块 PS 禁 Join-Path Config 硬编码；债务棘轮只降不升（Baselines\Meta\ConfigPaths.psd1）；正负对照'
        Tier = 'fast'
    }
    ConfigRootSingleSource = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = 'B2 配置根单源：静态根直读=1（ConfigRootProvider 默认提供者）/ 配置路径经 ConfigSourceResolver / 凭据常量与候选链单源 / Foundation 不引 Session+Skill / 负对照必红'
        Tier = 'fast'
    }
    ConsumedClosure = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '身份判据只记录不裁决：MSBuild 内 -Mode Assert=0 / SkipProvenanceAssert=0 / 反查实现=1 / 作用域两来源（closure:target-map + closure:identity）/ 写侧 digest 判空=0 / sidecar 正对照 ≥ 基线 / 批次末出口接线'
        Tier = 'fast'
    }
    ContainerScopeRead = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '容器读形态门：清理入口存在 · 无 AllRounds 的 placement 读 ≤ 基线（B3 目标 0）；基线 = Baselines\Data\ContainerScopeRead.psd1（B3 起 enforce）'
        Tier = 'fast'
    }
    ContainerSemantics = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '容器族语义：Operation 内 *History* 类型 0（Frame 全量账归 HistorySemantics H1，分工禁双写者）/ Frame using Agent 0 / History 命名空间 0 / 底座引用不下降（135/106）/ 载体表名与记录类型棘轮'
        Tier = 'fast'
    }
    ContextGeometryBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'Boundary'
        Note = '上下文几何内核边界（Share.ContextGeometry）：C1 领域零泄漏 / C2 零 ProjectReference / C3 禁时钟·网络·文件 IO / C4 段序纪律（禁按 Key 排序） / C5 三处登记齐备 / C6 正负对照'
        Tier = 'fast'
    }
    ContextGeometryConvergence = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '上下文几何聚拢点（K0.5/C1–C6）：白名单外零内层端口解析 / 裁剪单入口 / 命中口径单源 / Host 方法≤12 行≤400 / 正负对照'
        Tier = 'fast'
    }
    ContextGeometryPrefixPurity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Boundary'
        Note = '前缀纯度（R3）：前缀正文/规范字节/段禁含信封字段（MessageId/Timestamp/TraceId/CreatedAt）；正负对照防恒真'
        Tier = 'fast'
    }
    ContextPartitionSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '分区单写者：ContextId 恰一个 owner（重复登记抛 context-owner-duplicate），登记入口唯一'
        Tier = 'fast'
    }
    ContextSnapshotSingle = @{
        Args = @{
            Check = $true
            SelfTest = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '上下文快照单源（C2/C3）：快照与指针写点各 1 / digest 实现=1 / 原始删除点=0 / 负对照必红'
        Tier = 'fast'
    }
    ContractDrift = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '契约生成物漂移：engine-core.contract.ts / blocks.generated.ts / contract.manifest.json 与 C# 权威逐字节一致（--check-contract）；工具缺失可见跳过（-RequireTool 判红）；负对照篡改一行必返回 1'
        Tier = 'fast'
    }
    ContractRegistry = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '契约注册表对账（G0 元契约/G1 悬空/G2 漂移/G3 未声明/G4 可见化 + 正负对照）：声明索引单源 = Frame\CsharpPrj\contracts.index.json + 各 contracts.json（结构事实）；与 C# ContractCatalog 同读一份文件'
        Tier = 'fast'
    }
    ContractSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Closure'
        Note = 'C1 摘要直调=0（阻断）/ C2 嵌入资源直调=0（阻断）/ C3 TryGetProperty 直调≤37（棘轮只降不升）/ C4 单键域拼接=0（阻断）/ C5 诊断归因单表（无 ||）/ C6 负对照'
        Tier = 'fast'
    }
    ControlSingle = @{
        Args = @{
            Check = $true
            SelfTest = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '控制请求单写者（C4）：consumed_at 恰好一次 / halt 写点归内核 / 超期可观测 / 消费点=1 / 负对照必红'
        Tier = 'fast'
    }
    ConversationConversion = @{
        Args = @{}
        Domain = 'Data'
        Expect = 0
        Note = '默认检查模式；-ShowDetail 显示详情'
        Tier = 'full'
    }
    ConversationFrameCarrier = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '会话帧载体单源：消息/渲染项构造点仅 Frame 工厂；生产路径禁 Fields/Facts: null（事实字段袋显式 Empty）'
        Tier = 'fast'
    }
    ConversationFrameIdentity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '会话帧身份（N-12）：生产路径禁 facts/Fields["kind"] == Stage 与 Kind = Stage；负对照必红'
        Tier = 'fast'
    }
    ConversationReadSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '会话页读面单一真源守卫：读面零合成（禁兜底造 default 容器／禁合并映射残留 · 已销账 0）·「列历史」实现点 = 1 · 读面 SessionKeys.Default 载体只减不增 · 正/负对照'
        Tier = 'full'
    }
    ConversationSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '会话域单源（N-12）：C1 CacheBand 定义只允许 ContextGeometry + ContextBinding 兼容镜像 / C2 去重键构造只允许 ConversationFrameMerge / C3 文本布尔解析点 = 1（FrameFieldBag）；负对照必红'
        Tier = 'fast'
    }
    CostGateReuse = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Closure'
        Note = 'D1 pricing.json 解析仅 CostConfigLoader / D2 成本比较唯一 / D3 消费 IPriceTable / D4 声明策略单源 / D5 复用 ICostStore·ICostQuery / D6 负对照'
        Tier = 'fast'
    }
    CrossCarrierEvidence = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'CrossCarrier'
        Form = 'Evidence'
        Note = '跨平台文本框玻璃证据（r2 B2）：两载体 x 4 状态 x 5 profile x 20 矩阵项；自动化 V01/V02/V03/V05/V06/V07/V09/B06/V08/V10；缺证/缺行/环境不可比 = BLOCKED，绝不判绿'
        Tier = 'fast'
    }
    CrossCarrierParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'CrossCarrier'
        Form = 'Consistency'
        Note = '跨平台文本框玻璃契约（r2 B1）：5 profile/27 部件声明闭包 · 控制类型映射单源 · HTML 部件映射委托 · 解析器无控件类型/载体名分支 · 平台部件不被玻璃化 · 白名单与 20 项矩阵结构自洽 · 四块原因码入册(shared|whitelist) · 四块契约闭合(路径/维度/opt-in/HTML 部件态) · 标记层(data-surface/part/state)与 CSS 单源契约'
        Tier = 'fast'
    }
    CrossModuleGuardSelfTest = @{
        Args = @{
            Check = $true
        }
        Carrier = 'Frame/PowerShellScript/Guard/Assert-CrossModuleTypeReferences.ps1 × Guard/Tests/Test-AssertCrossModuleTypeReferences.ps1 × Guard/GuardRoster.psd1'
        Domain = 'Constraint'
        Expect = 0
        Note = '符号层守卫「是否还能判」的周期性证明（10.9s）：调用自测 6 用例（REFUSE=1 / 干净=0 / 参数非法=2 / 配置命中=2 / 不可读=2 / 子串排除=0），自测不过 ⇒ exit 2（判据不可信，不是通过）。退出码契约：0 通过 / 1 真实违规 / 2 不可判定；调用必须 -File（-Command "& <script>" 会把子进程 exit 2 压成 1）'
        Tier = 'fast'
    }
    DanglingRegistration = @{
        Args = @{
            Check = $true
        }
        Carrier = '7 个登记处的键→目标路径（modules.json / BinaryRefs.props / GateRegistry / Gate Spec / Baselines.Source / GateFileIndex / programs.json）+ csproj 名索引'
        Domain = 'Meta'
        Expect = 0
        Note = '登记处读不出来 ⇒ exit 2；读出但目标缺失 ⇒ exit 1 逐条点名。programs.json 消费方在仓外，只报不判；白名单只允许构建期生成类，强制 Reason + RegeneratedBy（脚本须存在）'
        Tier = 'fast'
    }
    DataCenterGenericity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = 'DataCenter 通用化不变式（G1 / G2、K9）：三级检查'
        Tier = 'full'
    }
    DataClassComplete = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '数据分类完备：声明 schema=data-classes-v1、默认 ToolRaw（deny-by-default）、装载点唯一'
        Tier = 'fast'
    }
    DataContracts = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '统一数据传递标准一致性：RoundKeys.<Name> 使用点须已在 DataContractRegistrar.RegisterAll 登记'
        Tier = 'full'
    }
    DataEffectSurface = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '效果面守卫（E1–E4）：每键效果载体单源 · 回执 Effects 字段 · 消费面存在 · bool 型删除实现只降不升；基线 = Baselines\Data\DataEffectSurface.psd1（B1 起 enforce）'
        Tier = 'fast'
    }
    DataFaceSpread = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '数据面分散计数（M1–M4）：实体可用判定实现点 / 任务状态写点 / 删除完成判据 / 声明面死词；棘轮只降不升，注册项落点缺失与正对照面坍缩均判红'
        Tier = 'fast'
    }
    DataKindCoverage = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '数据分类完备 T1–T7（02 §10）：kind 覆盖/level 映射/10 维完备/引用棘轮/bundle 覆盖/引用边声明/facet 形态；负对照必红'
        Tier = 'fast'
    }
    DataSliceLayering = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '数据切面层边界（L1–L5）：内核零数据库/领域词 · 适配层零同名类型 · OnOpened=1 ∧ Update 订阅=1 · 写 host 内 slice≤1 · 业务侧引用 slice_*=0 · 正/负对照'
        Tier = 'fast'
    }
    DataStoreDomainBoundary = @{
        Args = @{}
        Domain = 'Data'
        Expect = 0
        Note = 'DataStoreDriven 领域边界（控制反转）：P1 核心零域 import / P2 核心零域工程引用 / P3 禁反向引用 Domains / P4 核心零领域字面量 / P5 宿主零具体介质 using / P6 正对照 / P7 同层引用棘轮 ≤19 且 WorkFlowMethod↔DataStoreDriven=0、HierarchyMethod/LoopFoldMethod→Domains=0；默认报告、-Check 拒绝'
        Tier = 'fast'
    }
    DbPageGatherWiring = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '数据库页读侧统一守卫（R1/R5）：数据库页读路径零存储域（ur_* / SELECT * / CellMaxLength）· NodePanelModel 为唯一读侧 DTO · 入口函数已注册 · 正/负对照'
        Tier = 'full'
    }
    DbRenderPurity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '渲染纯化（B3/ERR-07+SCT-04）：数据库页渲染路径零写交互态（写入只在命令期）；正/负对照'
        Tier = 'fast'
    }
    DbToolbarDictAlloc = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Ratchet'
        Note = '数据库页工具条字典分配（B3/RED-13）：渲染路径零逐命令 `new Dictionary{type=db}`（改走 DbCmdAttrs.For 缓存基座）；正/负对照'
        Tier = 'fast'
    }
    DeadConfig = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = '死配置（D1–D3）：受控键均有消费点 / MaxRetries 有结构读取点（ITaskRetryableTaskPoolItem）/ 正负对照'
        Tier = 'fast'
    }
    DeadlineBudget = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = '预算 scope 树（C1–C5）：每个 budget.<scope> 有正数 ms 或可解析 parent；parent 成环/缺失判红；正对照 scope 数 ≥ 基线；**语义 = 继承缺省，不做「子 ≤ 父」倒挂判据**；-SelfTest 成环/断裂样本必红'
        Tier = 'fast'
    }
    DeclarationArtifactsDrift = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = '声明产物 golden 指纹（A1–A4）：10 种 Kind + workspace/gather/ui 产物 SHA256 = 基线（16 件）/ manifest.schema 哨兵 / 篡改必红；更新基线须人工改 psd1 并附 git diff + 复核人（ANTI-GOLDEN-STAMP）'
        Tier = 'fast'
    }
    DeclarationCapability = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '声明能力闭合（K5/K7）：nullable=/conditional= 端口必须 ⊆ outports；负对照：未知能力端口必须判违规'
        Tier = 'fast'
    }
    DeclarationClosure = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = '声明→绑定闭合（K-02）：DC1 声明 fn 必须已注册 / DC2 声明 outports ⊆ 实现产出键（集合闭合 = GateClosure；输出 coverage=）/ DC2s Strict 越档（Coverage<1.0 判红）/ DC3 冻结产物含指纹 / DC4 负对照（含空声明⊥）/ DC5 豁免册单源'
        Tier = 'fast'
    }
    DeclarationLayout = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '声明面布局守卫 D1–D7：role/dirs 存在 / bundle 角色已声明 / 磁盘 .ushar 全覆盖 / role-basename 逻辑名唯一 / 命名策略（model·prompt·policy·toolface=role-basename，agents=full-path）/ JSON ⇔ BuildDefault 三方等价 / 正负对照'
        Tier = 'fast'
    }
    DeclarationParity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Drift'
        Note = '声明面对账（D1–D6）：[Gather] 全覆盖 read-adapter / 适配器闭集 / stream-frame 键族耦合 / 视图内容域与读路径域 ⊆ [Gather] / 渲染层无 view== 分支'
        Tier = 'fast'
    }
    DeclarationParseCoverage = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'G1 声明解析覆盖（P1–P4/C3–C4）：单点编译（DeclaredBundle）退出码 0 · nodes/gather 与 Config/gather 独立编译 0 错 · 未解析行命中=0 · 正对照 .ushar 件数 ≥ 基线 · -SelfTest 坏续行必红'
        Tier = 'fast'
    }
    DeclarationRegistrationParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '声明/常量一致性门：round.ushar 位置 id ↔ RoundDomainKeys PlacementId 双向差集=0 · 声明位置数 ≥ 基线（防扫描面坍缩）；基线 = Baselines\Data\DeclarationRegistrationParity.psd1（B3 起 enforce）'
        Tier = 'fast'
    }
    DeclarationRoots = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = '声明根闭合（C1–C6）：根清单独源 = Frame/Declarations/declaration-roots.json；根可解析/布局角色全覆盖/正对照（根数与件数 ≥ 基线）/取数面禁硬编码配置路径/planned 未销账判红；-SelfTest 三负对照'
        Tier = 'fast'
    }
    DeclarativeSurface = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Usharp'
        Expect = 0
        Note = '呈现策略声明化：模板键/折叠词/面序/兜底模板/必需键/诊断码/标签只在声明面（Config\ui\*.json）；生产代码策略字面量 = 0；诊断码须在 diagnostics.json 在册；read-paths 事实与 FrameFacts 奇偶；基线 = Baselines\Usharp\DeclarativeSurface.psd1'
        Tier = 'fast'
    }
    DeclaredAssertionBinding = @{
        Args = @{
            Check = $true
        }
        Carrier = '声明结构事实：Scripts/**/*.json 的 assert container/event-bound 与 validate-mount 目标 vs JsonConfig 声明控件名集'
        Domain = 'Process'
        Expect = 0
        Note = '测试断言目标必须能在 UI 声明解析（A-7/G9）：声明迁移后断言仍指旧父即红；基线 Baselines\Process\DeclaredAssertionBinding.psd1（只降不升）'
        Tier = 'fast'
    }
    DeclaredBundle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '冻结声明产物守卫（G5）：门禁判据迁移到编译产物结构事实——manifest 三件在位 / schema 哨兵 / 非空正对照 / 组装器零词表字面量（J7）+ 正负对照'
        Tier = 'full'
    }
    DeclaredFlowConsumers = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'UPC D-F1 声明-消费：每个 [Flow] 入口方法（受控映射表）在生产源码有调用点 ≥1，或行内声明 Dead=<reason>；负对照零调用样本必红'
        Tier = 'fast'
    }
    DeclaredLimitConsumer = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = '声明限额消费（L1–L3）：limits.json 每条规则有 ResourceKeys 读取点 / agent.nodes·agent.hops 必被消费 / 正负对照'
        Tier = 'fast'
    }
    DelegateEntry = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = '委派入口（D1–D10）：声明轨/面→轨/模型暴露 / TrackFactories 恰 1 处 / ToolCatalogCore 可见 / ITaskAwaitPort 同步等待 / 协议语义接线 / 租约登记 / 结果可达性 / 正负对照'
        Tier = 'fast'
    }
    DetailReadWriteSamePort = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '详情读=写同端口（G3 行身份聚拢点）：LoadNodeDetailAsync 体内读经 AgentWriteSources.TryGetRecord（全域行端口），域单点查询 TryGetNodeAsync = 0；正/负对照'
        Tier = 'fast'
    }
    DimensionReduction = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Carrier = '源码静态计数（git 索引枚举）：形态转换点数/形态走私点/写原语数/账本写者数/取证文件数'
        Domain = 'Process'
        Expect = 0
        Note = '降维门禁（D1–D6）：C0 登记载体自审（Carrier/Note 不含语义豁免词）/ C1–C4 计数棘轮（只降不升）/ C5 取证下限（ADR-6 降维不得删信息）/ C6 声明面完备（rules 须声明集合级 default、条目禁步骤键）/ C7 正对照（符号清单被掏空即判「判据无标的」）/ C8 负对照 ADR-1..ADR-6 / C9 -Target 列真实目标差距；基线 = Baselines\Process\DimensionReduction.psd1；-WriteBaseline 为写操作，聚合器禁用'
        Tier = 'fast'
    }
    DiscardShadowing = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Consistency'
        Note = '标识符卫生（D8/R9）：同文件「形参名 _」∧「out _/ref _」= 0；扫描面 .cs ≥ 基线下限；负对照必红'
        Tier = 'fast'
    }
    DispatchTraceSchema = @{
        Args = @{
            Check = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Family = 'Observability'
        Form = 'Closure'
        Note = '分发目标闭合（DTC）：DispatchTraceSchema 六阶段封闭 ∧ 分发/休眠遥测 msgId 已登记（未登记即静默 ⇒ 红）'
        Tier = 'fast'
    }
    DistributionIncrement = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '分发单次性守卫：一次 dotnet msbuild / 无嵌套 build·publish / manifest 增量计数 / Unmapped fail-loud / 数据根保留 / 正负对照'
        Tier = 'full'
    }
    DomainManifestRequired = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Carrier = '清单结构事实：Projects/**/function-libraries.domain.json 的 libraries[] 每条必须含布尔 required 键'
        Domain = 'Process'
        Expect = 0
        Note = '域函数库装载灰态（A-1）的构建期判据：required 缺键即红；required 陷阱（可选域被工作流引用）由使用侧显式置 true'
        Tier = 'fast'
    }
    DomainResolveSingleEntry = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '域解析单入口（B3/DUP-04）：裸标签别名表定义 = 1（DomainRoute），旧入口在编排类归零；正/负对照'
        Tier = 'fast'
    }
    DomainRosterSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '域族分离（B4/SCT-09）：存储域集合单源 = DbStoreKeys.All + 节点域表显式声明域族分离；正/负对照'
        Tier = 'fast'
    }
    DomainWireSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '节点域接入聚拢点守卫 D1–D3（R4/R5）：派生面（instances\nodes.json 的 placements[] + placement.ushar 的 LocPlacement/LocToPlacement 行）≡ 声明真源 Config\nodes\*.json 的位置并集（漂移即红；生成分支已拆到 Frame 侧产品生成器 New-NodePlacementDeclaration.ps1，迁入件只做只读对账）；散弹点棘轮（per-domain 槽键常量 / 声明路径常量 / 载体工厂方法，报告模式起步，基线 Baselines\Node\DomainWireSingleSource.psd1）；正对照（声明面 ≥ 基线位置数）+ 负对照（合成 per-domain 形态必被捕获）'
        Tier = 'full'
    }
    DropVisible = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '丢弃可见：drops[].reason 非空受控，准入拒绝空原因，压缩降级必须留痕'
        Tier = 'fast'
    }
    DualCarrierExclusion = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '双载体互斥门（D3）：端口块禁「impl delegate ∧ script」并存（僵尸脚本）；D1 新增即红 · D2 只减不增（可销账可见化）· D3 正/负对照（防假绿）；基线 = Baselines\Data\DualCarrierExclusion.psd1'
        Tier = 'fast'
    }
    EchoConstants = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'SingleSource'
        Note = '回显投影单源：写面回显禁叙事常量（Task.FromResult("已…")）∧ 必须经 OutcomeEchoProjector 输出 decision/wrote ∧ 正对照保留会话渲染映射'
        Tier = 'fast'
    }
    EdgeAsVertex = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '边一等化：图投影器节点/边通道唯一装配点，边不得借 nodes 集合落地（判据载体 = Gate\Spec\EdgeAsVertex.gate.psd1）'
        Tier = 'full'
    }
    EdgeSingleWriter = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '边写单原语（C1）：HierarchyRef 归属边映射完备 / 每条业务边恰 1 写者 / 写者坐标可解析 / operation 与 edge 对账；负对照双写者必红'
        Tier = 'fast'
    }
    EdgeStamp = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '边盖章（C8）：回填报告 schema/计数齐备且 origin_flow 为空 = 0（报告缺失 ⇒ 判据不可判定，fail-closed）；负对照必红'
        Tier = 'fast'
    }
    EditSurfaceCodeFaceExclusive = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '源码面只渲染一个通用编辑面：EditSurfaceRenderer 唯一调用；旧打印器/旧片段不再进入 code 面'
        Tier = 'fast'
    }
    EffectiveModeSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '生效 mode 单源（G1 呈现裁决聚拢点）：declaredMode ?? snapshot.Mode 求值点 = 1（ConversationStageBodies.EffectiveMode）；呈现裁决单入口 = SessionPresentation（OperationModeCatalog.IsOperation 越点消费 = 0）；呈现侧内联回退 declaredMode = 0；正/负对照'
        Tier = 'fast'
    }
    EmptyReasonLiveness = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'UPC D-F3 空因活性：每个 PortContextEmptyCodes 受控码有生产点，且三出口存在 EmptyCode/EmptyReason 透传；负对照丢弃 code 必红'
        Tier = 'fast'
    }
    EndpointKeyConsistency = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '端点键一致性（node/task 加载失败）：G1 history 源 ∈ 历史根派生端点 / G2 cross_db_link task 源 ∈ 树可达成员 / G3 端点 Id 不动点 / G4 session 源不动点 / G6 node 端点 A 形态不动点（body=Node(location,body)，缺 Location 或未带 wf 前缀即违规）；基线棘轮只降不升 + 负对照'
        Tier = 'fast'
    }
    EngineAssemblyPlan = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '三入口装配计划（06 §1 G2）：P1 三档步骤名非空/唯一 / P2 三档「名称:致命性:种类」逐项等于外部基线+计划文件无表外步骤字面量 / P3 枚举值⇔EngineStartupLedger.Register 分支全覆盖且带 default / P4 枚举集对账 / P5 判据自证（未登记 Kind·重复名·Host 行数 12 三负样本必红）'
        Tier = 'fast'
    }
    EntityCarrierParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Consistency'
        Note = '事实内核载体声明/装配对齐（UFK G-EMK-1）：[FactEntity] 非空 · [Carrier] entity 闭合 · 每实体至少 1 required 载体 · E7 required 载体 producer= 覆盖且与 owner 同源 · E8 关系 exists= 侧供给闭包（producer ∪ 可用 repair）· AgentStorageBundle 经 FactsPlanProvider 取载体并注册 IEntityMaterializer；负对照 6 条'
        Tier = 'fast'
    }
    EntityExistenceSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = 'GP-2 实体存在性单源：直读探针 0 / 实现 2（未装配桩 + 注册表）/ 命令层重复前置检查 0 / 未映射码 1'
        Tier = 'fast'
    }
    EntityLifecycleContract = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Form = 'SingleSource'
        Note = '实体生命周期契约单源：EntityFaceState / EntityDomainRegistry / EntityLifecycleKernel / IEntityLifecyclePort 各 1 定义点；删除面文本状态判定只降不升（终态 0）'
        Tier = 'fast'
    }
    EntrySingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '单入口架构：G-1 公开入口=1（调度器 + Action 枚举=注册表）/ G-2 全量面=0（作用域参数 + FullScopeKinds + --full 守卫）/ G-6 参数契约由目标 param 派生（禁手写 Map）；正负对照防判据空转'
        Tier = 'fast'
    }
    EntrySingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '入口单源守卫（写库即实现 · Agent.Core.Entry）：E-1 AgentApiPort 定义恰 1 · E-1b AgentEntryCallableTrack 恰 1 · E-2 AgentIntentMapping 恰 1 · E-3 AgentDispatcher 恰 1 · E-4 通用轨经 AgentEntryPort 转发 · P-1 正对照（intent 常量 ≥ 基线）· P-2 负对照'
        Tier = 'full'
    }
    ExecutionLaneGate = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = '执行车道门（N1–N4）：workflow 与单步 llm 互斥 / 声明流拒绝运行期 plan / default 车道 deny run_commands / 负对照'
        Tier = 'fast'
    }
    ExecutionOwnership = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = '执行归属（K-03）：EO1 建成员不驱动 / EO2 驱动必须 TryAcquire / EO3 归属内核在位且要素齐备 / EO4 负对照'
        Tier = 'fast'
    }
    FaceWhitelist = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '面白名单：每个 [Face] 的 product/owner/channel 齐备 + product 已声明 + fields ⊆ out；负对照缺 channel/悬空 product 必红'
        Tier = 'fast'
    }
    FactFieldCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'UPC D-F4 事实字段位：face.fields 与 product.out 集合全等 + empty_reason/synthetic/window_digest 必有字段位 + read-paths 数值 == HistoryPortContextSpec 常量；负对照面字段缺位必红'
        Tier = 'fast'
    }
    FactManifest = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'V2 事实声明单表：producer 定义数=声明 / 判据域与日志桶受控 / Level≠None 时出口数=声明且 msgId 已注册；负对照重复 producer 与未注册出口必红'
        Tier = 'fast'
    }
    FactProducerCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Drift'
        Note = '帧字段生产者覆盖：canon 写侧显式落 kind（硬）；always 字段 from ∈ read-paths.facts（报告）'
        Tier = 'fast'
    }
    FactProducerSingle = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'UPC D-F2 事实生产者单一：登记事实的 producer 类型定义数=1（MemberWindowReader / TaskRuntimeReportProvider / PortContextAssembler）；负对照重复定义必红'
        Tier = 'fast'
    }
    FactStandard = @{
        Args = @{}
        Domain = 'Data'
        Expect = 0
        Note = '会话事实标准 C1–C4 + 声明面闸A；-Strict 为严格模式（C3 旧标识残留判失败），-ShowDetail 显示详情'
        Tier = 'full'
    }
    FallbackInventory = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '框架回退登记守卫 F1–F6：?? new 白名单（组合根 + Null* 工厂）/ catch 吞并 / legacy 棘轮 / 回退可见化 / [Obsolete] dep / 灰发开关登记；基线 = 同目录 fallback-baseline.json（只减不增）；-UpdateBaseline 为写操作，聚合器禁用'
        Tier = 'full'
    }
    FallbackInventoryRate = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Meta'
        Form = 'Ratchet'
        Note = '兜底清册（P3/C7）：C1 未登记兜底 = 0（template-empty/empty-catch/tryload-null）/ C2 登记表非空；负对照未登记必红'
        Tier = 'fast'
    }
    FeatureContract = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '顶层功能框架契约面：六步定义点各 1 / 并列不派生 / 旧内核删净 / 声明哨兵单源'
        Tier = 'fast'
    }
    FeatureDeclarationSentinel = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '编辑面声明哨兵单源：内核 schema 常量=1 且生成物登记表含同一哨兵（防拿旧产物当新声明）'
        Tier = 'fast'
    }
    FeatureFrameDomainLeak = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'Frame 编辑面内核零领域词：prompt/task/history/round/node 命中=0（领域语义只在 Projects 适配层）'
        Tier = 'fast'
    }
    FeatureSingleCompose = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '编辑面 Compose 定义点唯一：Frame EditSurface 内 Compose 定义=1；不得出现第二份文档合成器'
        Tier = 'fast'
    }
    FeatureSingleWriter = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '编辑面写者唯一：Writer.ApplyAsync 定义=1；Frame 内核不得直呼底层写单点'
        Tier = 'fast'
    }
    FeatureSourceWritable = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '写面只收可写：Compose 有可写守卫 / 解析拒绝非源句柄 / 校验跳过非源块 / 差分删除只对源块'
        Tier = 'fast'
    }
    FeatureStructureSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '结构编辑单源：内核零块类型分支 / 差分按 op 取前提 / Effect 只来自声明 / handler 三分支各 1'
        Tier = 'fast'
    }
    FieldLineageClosure = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '字段血缘端点闭合：闭合判定体在位且调用点覆盖声明边/观测边，产品 outFields 不得空承诺（判据载体 = Gate\Spec\FieldLineageClosure.gate.psd1）'
        Tier = 'full'
    }
    FlowConnectorSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '流间连接单源（P2b）：桥接端口数 ≤ 基线且名字集全等（新增/未销账均红）· [Call]/[Region] 连接数 ≥ 下限 · 连接目标必须已声明 [Flow] · 负对照必红'
        Tier = 'fast'
    }
    FlowViewParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '流↔聚拢视图对齐（F1–F7）：流扫描面≥46/视图≥22 / [Flow] view= 与 gather-views.generated.json 可解析 / 每个 inport ∈ view needs ∪ 上游 outports ∪ [Node] in=（caller|upstream|need）/ context_prompt 零豁免 / 未绑定流棘轮（新增未登记或登记项消失均红，基线 Baselines\Agent\FlowViewParity.psd1）/ -SelfTest 四样本必红'
        Tier = 'fast'
    }
    FlowViewWiring = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '流↔视图接线（P2a）：契约/实现各 1 · 开关键读取点=1 · SourceOrNull 调用=1 · RunnerFor 接线≥1 ∧ step.InputSources 消费≥1 · 默认 false · 负对照必红'
        Tier = 'fast'
    }
    FoldModeControl = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '折叠模式：none 需理由 / 视图折叠词必须已声明且已实现'
        Tier = 'full'
    }
    FoldSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '折叠单源：折叠模式判定只在 FoldPlanner 内'
        Tier = 'full'
    }
    FoldState = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '折叠协议（B2）：模板 open 字面量=0；details 全带 data-fold-key；模板出口产元素节点；先绑定后指纹；stream 序列化绑定节点；JS 捕获 fold key；正/负对照'
        Tier = 'fast'
    }
    FoundationLayering = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = 'B0 分层基线：秩声明完备 / 秩上升边只降不升 / 跨工程同名类型只降不升 / 零外部消费接口只降不升 / 负对照必红'
        Tier = 'fast'
    }
    FoundationSingleSource = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = 'B1 基础单源：日志机制入口=1（LogCore）/ 7 门面薄委托 / Axioms 不引 Observe / 哈希入口=1（F0 ContentHash）/ proposal_hash 只经内容哈希 / 其余 SHA256 与 Console 出口按基线只降不升 / 负对照必红'
        Tier = 'fast'
    }
    FragmentBoundary = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '渲染产物边界（节点树单一形态）：B1 UiNodeHtml.ToHtml 调用点 = 1（FragmentSerializer）/ B2 渲染链气泡段无「造串→解串」（Parse 仅两处登记边界）/ B3 会话模板无 |raw；负对照 -NegativeControl'
        Tier = 'fast'
    }
    FrameCarrierLeak = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Boundary'
        Form = 'Boundary'
        Note = '载体泄漏：模块零 System.Drawing/WinForms/UiBackend/Html；新执行路径仅 Gdi；存量目录按基线棘轮'
        Tier = 'fast'
    }
    FrameDisposition = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '帧级失败档（F1）：单卡失败两条通道同语义（Partial）+ Partial 原因单拼装点 + 中止档封闭枚举 + 失败归因 msgId 双侧存在；负对照必红'
        Tier = 'fast'
    }
    FrameDomainLeak = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '通用框架零领域词：Frame\PowerShellScript\Share\BuildGeneration 内 Agent/FileDriven/PrjBridge/CsharpPrj 字面量=0；领域事实只在声明面；基线 = Baselines\Meta\FrameDomainLeak.psd1'
        Tier = 'fast'
    }
    FrameFactCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '帧事实覆盖率（P4b 前置）：canon/productions/observability 三写入者的帧字段构造方法须含 terminal 事实键；message-stream/observability 写入站点集合须等于登记集合；负对照缺事实键必红'
        Tier = 'fast'
    }
    FrameFieldContract = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Consistency'
        Note = '帧字段契约：frame-kinds.fields 的 from / applicableWhen 单源'
        Tier = 'full'
    }
    FrameIdentity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = '身份模板口径单值：I1 多行 identity 形状唯一 / I2 声明↔ProcessKeys 双向绑定 / I3 ordinal 口径单值 / I4 占位符登记；段序错/双口径负对照必红'
        Tier = 'fast'
    }
    FrameInterpretationSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '帧解释单源（R1/R2）：产物在位且定版 · kind 集 ≡ 识别词表（27 行，缺一即红）· 生产代码 switch(kind)=0 · 负对照必红'
        Tier = 'fast'
    }
    FramePlanCompleteness = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '通用帧计划：INV-1 要么画要么给原因（唯一构造入口）/ INV-2 算子词表单源 / 模块零载体'
        Tier = 'fast'
    }
    FrameSchema = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = '帧语义表（C 阶段编译视图）：F1 kind 闭合≡RecognizedKinds / F2 shaping parity / F3 呈现词合法 / F4 anchor=always⇒bubble / F5 ordinal 单值 / F6 禁 answer 列（单源=answer-facts） / F7 subject 预留轴 / F8 受控词；重复·非法呈现·缺 subject 负对照必红'
        Tier = 'fast'
    }
    FrameworkActivation = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '框架激活守卫 FA1：`new ReferenceGraphEngine` 装配点数 ≥ 基线（防图引擎退回死代码/空转）；基线 = Baselines\Data\FrameworkActivation.psd1'
        Tier = 'fast'
    }
    FreshnessFamilySingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '产物新鲜度判据族单源（B6/SCT-08）：包含口径/指纹口径实现仅 Baselines\ArtifactFreshness.psm1 · 配置守卫经族函数委托；正/负对照'
        Tier = 'fast'
    }
    FrontEndDrivenRenderingBoundary = @{
        Args = @{
            Check = $true
        }
        Carrier = 'Frame/PowerShellScript/Guard/Assert-RenderingPlatformBoundary.ps1 × Guard/GuardRoster.psd1'
        Domain = 'Constraint'
        Expect = 0
        Note = 'Rendering 平台边界白名单闭包（守卫接线壳）：只允许 8 个已登记基座文件使用平台命名空间；新增即红、白名单条目失效也红；防假绿阈值 Rendering 下 .cs ≥ 38。守卫必须先有 GuardRoster 登记与反向验证证据，否则 exit 2（防「脚本在但没人跑」）'
        Tier = 'fast'
    }
    FsSinkEntry = @{
        Args = @{}
        Domain = 'Usharp'
        Expect = 0
        Note = '默认检查模式；-ShowDetail / -StrictDbResidue'
        Tier = 'full'
    }
    FullHistoryAuthorized = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '全量历史默认拒绝：默认值 false 单源，未持票据即 full-history-unauthorized'
        Tier = 'fast'
    }
    GateBaselines = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '门禁基线守卫 U1–U10：内联数值基线清册（未在册即拦新增）/ 外置基线类型（Origin ∈ Derived|Debt|Verdict；Debt/Verdict 必带 DueWhen）/ 正负对照（防判据空转）/ 接线一致性（U7：psd1 ↔ 同名消费脚本）/ 命名唯一性·禁第二基线根（U8）/ 事实行类型强制（U9）/ 声明面路径存在性（U10）；基线单源 = Frame\PowerShellScript\Baselines\'
        Tier = 'fast'
    }
    GateFileIndex = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '门禁源文件索引棘轮（R1）：递归 Get-ChildItem 只允许在册债务；源文件枚举统一走 Baselines\GateFileIndex.psm1；正/负对照'
        Tier = 'fast'
    }
    GateRegistry = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '门禁注册表对账（P4）：formula.md [Gate] 声明 ⊇ 已登记运行期实现；登记项 Impl 文件在位且含符号（G1 悬空/G2 漂移/G3 未声明登记 → 失败）；G4 已声明无实现（行为门）仅可见化'
        Tier = 'full'
    }
    GateSurfaceFresh = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '手改生成物、重复 Id、悬空 Runner/Baseline 均判红；生成器是 Generate-GateSurface.ps1。'
        Tier = 'fast'
    }
    GateTaxonomy = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '门禁分类守卫 T1–T5（清单 ⇄ 索引 ⇄ 脚本 三方对账）：Domain 合法/落点在位/DSL Check-*.ps1 归属可达（含伴随白名单）/index.generated.md 复算等价/正负对照；分类单源 = GateManifests.psd1 的 Domain 字段；索引 = index.generated.md（Build-GateIndex.ps1 生成）'
        Tier = 'fast'
    }
    GateViolationDelta = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Family = 'CallGovernance'
        Form = 'Boundary'
        Note = '门禁报告须回答「新增/既有」：D1 基线清单 schema / D2 机读结果 schema+gates 非空 / D3 差集可判 / D4 New=0 / D5 Stale=0（棘轮只降不升）；事后核对（需 -ResultJson 产物）；自检 = -NegativeControl'
        Tier = 'full'
    }
    GatherAdapterSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'B5 聚拢适配器单源（S1–S4）：side-car node-gather-adapters.json 必须不存在（存在即红）· 每段显式 read-adapter · stream-frame 必带/非 stream 禁带 read-key-family · 正对照段数 ≥ 基线 · -SelfTest 三负样本必红'
        Tier = 'fast'
    }
    GatherClosure = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Closure'
        Note = '聚拢闭合守卫 C1–C5：读/写直呼清单（file:line + 符号）不得超基线（Baselines\Process\GatherClosure.psd1，只降不升）/ 允许集 = producer 实现文件 + 契约定义面 / C5 出口闭合（Emit 字面量产物名 ∈ 声明面 produces，常量引用放行）/ 负对照（合成直呼、未声明产物名必被捕获）'
        Tier = 'fast'
    }
    GatherDecl = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Boundary'
        Note = '聚拢声明约束 G1–G4：Modules\Gather 公开类型 ⊆ 白名单（新增公开面须登记）/ IGatherModule 实现只允许 *GatherModule*.cs / new GatherHub 只允许 Modules\Gather 与 UiViewProjection.cs / 负对照（未登记公开类型、非法实现点必红）'
        Tier = 'fast'
    }
    GatherDiagnosticsSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'SingleSource'
        Note = '聚拢诊断单源（B2/RED-09）：NodeGatherService 内 Diagnostics 自拼 = 0 · 渲染侧由模型字段投影（BuildGatherNote）；正/负对照'
        Tier = 'fast'
    }
    GatherDuplicateKeys = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = '聚拢声明零重复（D1–D5）：同一 [Gather] 段内非 shaping 键/族名至多 1 次 · 同一 kind 只属一个 family · 正对照段/行数 ≥ 基线 · [GatherPreset] 禁 read-/key=/placement/writer；-SelfTest 三样本必红'
        Tier = 'fast'
    }
    GatherFieldMapping = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '聚拢字段映射单源（B2/SCT-03）：存储行字段键名收敛 StoreRowField，适配器零字面量；正/负对照'
        Tier = 'fast'
    }
    GatherPoints = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '聚拢点装配守卫 GP1–GP7：PointId 唯一/视图已声明/IGatherModule 全覆盖/单表外禁直接 new/Owner/门控已登记/负对照'
        Tier = 'fast'
    }
    GatherSingleReadPort = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = 'UI 单读端口（RP1–RP5）：关系快照读实现=1 / 死读法=0 / 树直读≤基线（棘轮）/ 正负对照'
        Tier = 'fast'
    }
    GatherSpec = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '聚拢声明守卫 S1–S7：Config\gather\*.json 合格性（schema / stages / needs 闭合 / deps 无环 / produces crit 与 macro recompute）/ 禁过程语义键（step/order/sequence/then/next）/ 正负对照（缺 need、成环、step 键三类样本必红）'
        Tier = 'fast'
    }
    GeneratedArtifactsDrift = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '生成物漂移守卫 D1–D3：产物存在 / 哨兵在位（手改即失守）/ 复算等价（跑生成器到 temp 逐字比对）；登记表 = Baselines\_generated-artifacts.psd1（含 ContractIndex 与本仓既有 2 个生成物）；新增生成物不登记 = 无人看守产物'
        Tier = 'fast'
    }
    GenerationFace = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Family = 'Build'
        Form = 'Drift'
        Note = '世代面断言（GenerationFace）：装载面指纹 == 构建产物指纹 ∧ 宿主自述（attestation-v1）对账；就地态记 NotApplicable 不计绿；基线 = Baselines\Build\GenerationFace.psd1；机械复算 = Frame\PowerShellScript\Operation\DSL\Meta\Check-GenerationFace.ps1 -Check'
        Tier = 'full'
    }
    GenerationLayout = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Meta'
        Form = 'Consistency'
        Note = 'VM-R1 代目录布局契约：gen-<n>（n ≥ 1）须含全 Agent.*.dll（计数 ≥ 就地产物面参照）+ Agent.Launcher.deps.json（ALC 解析基座=本目录）+ vm-program.json；代根 = Projects\Plug\Agent\BuildOutput\Generations；落点禁 BuildOutput\<Config>（被运行进程锁定）'
        Tier = 'full'
    }
    GenerationRebuildChain = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Meta'
        Form = 'Consistency'
        Note = 'VM-R5 换代链结构守卫：构建到新目录（代目录布局单源）→ 换 ALC（重装配桥 + 按代端口注册）→ 重装配（F 段重挂 + 装配契约）→ 触发（源码监视 + 命令触发）之结构锚点 C1–C7 在位'
        Tier = 'full'
    }
    GlassAcceptancePipeline = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '玻璃验收链路固化：采集→度量→三态归因（no-pixels / pixels-no-optics / optics-on）→重复一致→判红/判绿；缺证 fail-closed；应用窗口前置（独占 + MainLayout.boot Content 绑定）不满足即拒绝运行'
        Tier = 'fast'
    }
    GraphDeclarationDrift = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '声明面漂移：GD1 产品 depends_on 闭合 + 面字段 ⊆ 产品出字段 / GD2 面须有宿主视图层 + owner·channel 双维肯定式白名单 / GD3 视图内容域须有同名 [Gather] 段（缺口仅在基线棘轮在册，只降不升）/ GD5 derives= 血缘闭合（≥1 上游 + 每个字段对逐对闭合）/ GD4 负对照'
        Tier = 'fast'
    }
    GraphDeclarationParity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '图边声明完整性：必需边五字段齐备（identity/tombstone/unique/revive/cascade）+ 受控词 + 规则动作受控；负对照删字段/越界动作必红；基线 Baselines\Data\GraphDeclarationParity.psd1'
        Tier = 'fast'
    }
    GraphIndexDeclaration = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '图库索引声明（棘轮）：EnsureIndex 计数 ≤ 基线（只降不升）+ 边身份唯一索引在位；负对照新增索引必红；基线 Baselines\Data\GraphIndexDeclaration.psd1'
        Tier = 'fast'
    }
    GraphKeySingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '图边键单源：手拼 "::" = 0（唯一实现 = DeclaredGraphKeyGrammar）+ 文法实现点 = 1；负对照合成拼键必红；基线 Baselines\Data\GraphKeySingleSource.psd1'
        Tier = 'fast'
    }
    GraphPathSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '图库路径单源：路径解析/文件名常量 = 1 · 启动指纹发射点 = 1 · 两库同目录断言 ≥ 1'
        Tier = 'fast'
    }
    GraphPortSurface = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '对外端口单文件：PS1 端口命名空间文件外 public = 0（白名单对账）/ PS2 文件内无方法体·new·IO / PS3 Agent.* 不引用实现类 / PS4 变更分类 + 迁移说明 / PS5 类型名无域词 / PS6 子命名空间受限 / PS7 负对照'
        Tier = 'fast'
    }
    GraphSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '图写口单源：读端口零写成员、provenance 唯一追加写点、图侧不写状态（判据载体 = Gate\Spec\GraphSingleSource.gate.psd1）'
        Tier = 'full'
    }
    GraphTombstoneRead = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '图边墓碑读取点 ≥1（删除有约束力）：写前 Admit 调用点 ≥1 + EdgeTombstoneExists 读取点 ≥1 + 墓碑键构造/读取同源；负对照移除读取点必红'
        Tier = 'fast'
    }
    GraphWriteObservationSingle = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Form = 'SingleSource'
        Note = '图写观测单源：旧 Action 端口 WriteTap 归零 / 唯一 sink 字段 / 唯一 sink 调用点 / 观测面禁同步等待（GetAwaiter().GetResult()=0）'
        Tier = 'fast'
    }
    HandoffSingle = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = 'Cline 交接单端口（F3）：handoff_to_cline 定义=1 / HandoffAsync 调用=1 / 不直造执行器 / 声明面齐备 / 负对照必红'
        Tier = 'fast'
    }
    HermeticCleanup = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Consistency'
        Note = '清理/断言读源同源（HermeticCleanup）：清理面经 AgentUiLibraryData.TryGetNodeStore 回退到 nodesByTask 同源 · `rnd.<container>.` 前缀保护 · 删除走 TryGetNodeDelete 单入口 · 删后同源复读；负对照（round-only/缺断言载体）'
        Tier = 'fast'
    }
    HistoryAssemblySurface = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = 'History 装配面：空态预装配(H1) / 档案分档+声明面(H2) / mode 注入(H3) / 视口单一入口(H4) / 端口只读(H5) / 缓存最大化分段+差分(H6) / UI 轨零 Binding(H15) / 双出口同供数(H16) / 空态可见化(H17) / 任务池状态单源(H18)'
        Tier = 'full'
    }
    HistorySemantics = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = 'history 语义收拢（H6/RF8）：扫描面 = Frame\CsharpPrj；H1a Operation / H1b Share / H1c 其余层 *History* 类型声明 0（正则含 struct，防 record struct 逃逸）/ H2 History 命名空间 0 / H3 Frame using Agent 0 / H4 Frame Agent* 类型 0 / H5a-d 提及文件分区棘轮 / NC 正负对照（含 Share 扩面与排除规则）/ -List 逐条列命中'
        Tier = 'fast'
    }
    HostAccessNoRestate = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '宿主访问面零重抄（B5/RED-02）：实现类内具名端口成员 = 0（成员为接口默认实现）· Read(HostPort) 恰 1 · 接线单源 = UiHostAccessCircuit 电路配方 · HostPort 端口表 + IHostAccess；正/负对照'
        Tier = 'fast'
    }
    HtmlOwnership = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'HTML 字面量拼接只允许 Projects\Card\Card.Ui；Agent/Card.Visual 出现即判红（棘轮下移至 0）'
        Tier = 'full'
    }
    HtmlViewerVocabulary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Usharp'
        Expect = 0
        Note = 'HTML 模板键 / 类名 / region 锚零领域语义：框架只描述结构（壳/分栏/面板/列表/项/行/分组/折叠/分段/状态），语义只出现在配置键值 + Agent 数据模型 + 域样式注入；扫描面 = 框架资产 + 模板键消费点（HtmlStreamRenderer/ConversationPageRenderer）；正负对照 -NegativeControl；基线 = Baselines\Usharp\HtmlViewerVocabulary.psd1'
        Tier = 'full'
    }
    HtmlWritePayloadSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'HTML 字符串载荷构造点 ≤ 基线（棘轮只降不升）+ 扫描面 ≥ 下限'
        Tier = 'fast'
    }
    HtmlWriteReportSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '写回观测单出口：HtmlWriteReport 发射点=1 + 明细棘轮 + 诊断映射 msgId 全部已注册'
        Tier = 'fast'
    }
    IdentityTemplatePrefix = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '身份模板声明（DTC-6）：identityTemplate 引用可解析 ∧ 花括号配对 ∧ 前缀可判定（单占位或字面量起始）'
        Tier = 'fast'
    }
    InitGuards = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = '初始化护栏门禁（P1）G1–G4：`throw new ArgumentNullException` / `ArgumentNullException.ThrowIfNull` 只减不增 + `PortGuard.Required` 只增不减 + 正/负对照；基线 = Baselines\Declarations\InitGuards.psd1（单源，禁内联）'
        Tier = 'fast'
    }
    InlineEditGesture = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Closure'
        Mode = 'Report'
        Note = '内联编辑手势：UiEditGesture 单源 / 模板 data-edit-gesture / bridge 双击 / 编辑态生产点=1；-SelfTest 负对照'
        Tier = 'fast'
    }
    IntentContract = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = 'IEF+ 执行契约守卫 C1–C6：每行 ResultKind / 写入行 ReadBack / Writes⊆Reads / PreconditionKind 有实现 / parity CaseId 不悬空 / 正负对照；基线 = Baselines\Agent\IntentContract.psd1'
        Tier = 'fast'
    }
    IntentMappingNoLiteral = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Boundary'
        Note = 'intent 映射字面量（B4/DUP-10）：AgentIntentMapping 的 _fnToIntent 键零 wire 字面量（改引用 WorkflowFunctionNames.*）；正/负对照'
        Tier = 'fast'
    }
    IntentParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Consistency'
        Note = 'IEF 写读同源对账：history.link 写面 = graph:history_owns_task（读面绑定同一写面）∧ 后端调用注入写原语 ∧ 禁 no-op 成功 ∧ 探针单源(backend.Supports) ∧ 注册表键集=已实现 handler 集 ∧ 正/负对照'
        Tier = 'fast'
    }
    IntentSupportsProjected = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'SingleSource'
        Note = '能力位注册表投影（B3/DUP-11）：Supports 内逐 intent case = 0，能力位由探针表投影；正/负对照'
        Tier = 'fast'
    }
    InterpretationParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '帧解释产物对账（INV-3/6）：产物 = 声明复算（逐字节）· frame-kinds presentation 逐 kind 一致 · 复算工具缺失即不可判定（禁假绿）· 负对照必红'
        Tier = 'fast'
    }
    InvokeEntrypoints = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '入口框架守卫：① 禁数组 splatting 传开关 ② Args 须 hashtable ③ 入口 try/catch/exit ④ 禁硬编码绝对路径'
        Tier = 'full'
    }
    ItemLedgerSingle = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '工作项账本单写（F1/F2）：WorkItemLedger 定义=1 / Upsert 写点=1 / 三数恒等 / 拒绝带 code+key / 负对照必红'
        Tier = 'fast'
    }
    IterationMatrix = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Family = 'Iteration'
        Form = 'Consistency'
        Note = '§5 验收矩阵门禁：37 项齐备（C10/V9/P10/S8）· 可自动化项有落点 · delegated owner 在册 · A 级不得只靠人工 · 人工/前置项有显式理由；人工项只降、自动化项只增（棘轮）'
        Tier = 'full'
    }
    IterationReadiness = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Family = 'Iteration'
        Form = 'Aggregate'
        Note = '迭代就绪聚合门禁：L0 前置与尺子自证 / L1 契约存在性版本 / L2 结构单源聚合；判据三条件（正样本绿、负样本红、空匹配不可绿）自证；缺证一律 UNDETERMINED'
        Tier = 'full'
    }
    IterationSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Family = 'Iteration'
        Form = 'SingleSource'
        Note = '迭代单源断言（V2）：判据版本/日志退役/测试别名/门禁三方/阶段账/准入成本；同一事实只允许一个写者、一个算式、一个版本；计数型事实只降不增（棘轮）'
        Tier = 'full'
    }
    JsonSingleSource = @{
        Args = @{
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Mode = 'Report'
        Note = 'JSON 出口单源（N-12）：JsonDocument.Parse / new JsonSerializerOptions / JsonSerializer 直呼 = 0（豁免 ConversationJson.cs / Modules.Node）；默认 shadow 报告，-All 扩面；负对照必红'
        Tier = 'fast'
    }
    JudgmentParity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '判定口径对拍（K2/K4/K6）：RoundContractJudge 转发 JudgmentEngine.Judge 且无 Except 判定体 · PromptPreflight 接 AliasCoverageRule 且无本地 IsNullOrWhiteSpace · 对拍测试在位；负对照防恒真'
        Tier = 'fast'
    }
    JudgmentPoints = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '判定点单源（K1–K9）：Judgment/ 内核在位 · Rules 文件 >= 5 · MissingPorts 定义点 = 1（薄转发）· RoundFailureException 抛点 = 2（执行失败 + Apply）；负对照防恒真'
        Tier = 'fast'
    }
    KeyAxisCompleteness = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KB6 轴完备：规范模板有轴，面模板占位符 ⊆ 规范轴；负对照必红'
        Tier = 'fast'
    }
    KeyCorpusGolden = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KB1 golden 键语料（阻断）：结构/source 枚举/族×面覆盖/边界样本齐备；负对照缺族必红'
        Tier = 'fast'
    }
    KeyDeclNoLogic = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KP6 声明无逻辑（阻断）：DomainKeyFamilies 仅 id 常量与只读转发，禁模板/面/形态构造'
        Tier = 'fast'
    }
    KeyDeclSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KB2 键形字面量单源（棘轮）：域前缀/模板只允许目录+模板常量+声明装载器；基线只降不升'
        Tier = 'fast'
    }
    KeyDomainStrict = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = '键域严格化（K-01）：KD1 构造收口（KeyRef/KeyDomainId 只允许在 KeySpace 内 new） / KD2 域词隔离 / KD3 域注册表有产品侧消费方 / KD4 负对照'
        Tier = 'fast'
    }
    KeyGrammar = @{
        Args = @{}
        Domain = 'Parsing'
        Expect = 0
        Note = '键文法单源守卫 K1–K6：键族字面量单源（白名单）/ 零手写键切片 / 零就地键序 / 零自建比较器 + 正对照（文法定义点数 ≥ 基线、声明绑定用例在位）；基线单源 = Baselines\Parsing\KeyGrammar.psd1（脚本零数值基线）；-Check 为校验模式，-ShowDetail 显示逐条实测'
        Tier = 'full'
    }
    KeyIdentity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = '键身份语义层（J2/J3/J4/J9）：[Entity]/[KeyLexicon]/[AnswerShape]/[WindowShape]/[KeyPolicy]/[KeyBridge] 结构闭包 + 权威面唯一 + 执行端零泄漏；负对照必红'
        Tier = 'fast'
    }
    KeyOpsClosedSet = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KB2 固有函数闭集（棘轮）：键上下文拼接/插值/前缀判据/切片只经 KeyOps；基线只降不升'
        Tier = 'fast'
    }
    KeyOwnerUnique = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KB6 归属唯一：族 id 唯一 + 规范模板形状不重复；负对照必红'
        Tier = 'fast'
    }
    KeyParseAmbiguity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KPK1 歧义阻断在册（阻断）：特异性/歧义/轴词表/必填轴/作用域用例齐备；行为由 KeySpace.Tests 承担'
        Tier = 'fast'
    }
    KeyParseSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KPK1 解析单源（阻断）：域键类内禁 StartsWith/IndexOf/Substring/Split/数值解析，解析只经 KeyOps.TryParse*'
        Tier = 'fast'
    }
    KeyPolicy = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = '键写侧策略（J5/J7 声明面）：终结实体 cardinality=one-per-turn ∧ 单写者 ∧ window_single_parent 不变量在册 ∧ 形状 default 非空；负对照必红'
        Tier = 'full'
    }
    KeyRoundTrip = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KB1 往返（阻断）：每族可往返条目在册 + KeyRoundTripTests 存在且调用 Render/TryParse；负对照空语料必红'
        Tier = 'fast'
    }
    KeySpaceCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = '键空间框架（Modules.KeySpace）：KS1 族命中 / KS1b 端口契约全集覆盖 / KS2 三态禁坍缩 / KS4 词法唯一 / KS5 域词隔离 / KS6 诊断码登记 / KS7 族注册唯一 / KS8 负对照 / KS9-KS13 键契约闭合（C# keycontract-verify；无面快照 ⇒ ⊥）'
        Tier = 'fast'
    }
    KeyspaceMirror = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Drift'
        Note = '键空间镜像（E26）：仓库 agent.keyspace.json vs Data 运行时声明的 family 模板 + port 集合等价；Data 缺失 = 干净 checkout，跳过并提示'
        Tier = 'fast'
    }
    KeySurfaceDistinguishable = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'KB6 面可区分：同族各面模板形状两两不同；负对照必红'
        Tier = 'fast'
    }
    KeySurfaceSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = 'GP-1 键面单源（棘轮）：候选行键表 0 / 行键解析实现 1（键面投影 + 声明 readOnly）/ 前缀拼串 0'
        Tier = 'fast'
    }
    LandingVerdictSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '落地裁决单点：UiLandingVerdictRule.From 定义点=1 + 编排层枚举自判=0 + 写实现层「Partial 当成功」=0'
        Tier = 'fast'
    }
    LaneCatalog = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '车道目录（L1–L6）：声明非空 / executor 必填 / fallback 可达 / workflow 存在且拒绝运行期 plan / 降级车道须 allow_tools 且不被意图命中 / PS 域 workflow+plan=false / 正负对照'
        Tier = 'fast'
    }
    LaunchContract = @{
        Args = @{
            Check = $true
        }
        Carrier = 'Launchers\*.launch.psd1 表项 + 契约 EntryRoot 下 *.bat（登记的必须存在 / 存在的必须登记）'
        Domain = 'Meta'
        Expect = 0
        Family = 'Launch'
        Form = 'SingleSource'
        Note = 'K7 入口覆盖：每产品恰一份契约、字段完备、Entries ⇔ 入口根（递归）双向映射、禁装载面路径字面'
        Tier = 'fast'
    }
    LaunchEntrypoint = @{
        Args = @{
            Check = $true
        }
        Carrier = 'EnableMent\*.bat 文本结构（去注释有效行数 + 禁用 token 集）'
        Domain = 'Meta'
        Expect = 0
        Family = 'Launch'
        Form = 'SingleSource'
        Note = 'K1 入口零逻辑：有效行 ≤ 基线、禁 if/set/pause/chcp/call/for、须引用唯一入口并显式声明 -Product'
        Tier = 'fast'
    }
    LaunchExitCodes = @{
        Args = @{
            Check = $true
        }
        Carrier = '契约 ExitCodes 表 × 执行体常量退出点（源码静态计数）'
        Domain = 'Meta'
        Expect = 0
        Family = 'Launch'
        Form = 'Consistency'
        Note = 'K3 退出码可证：禁常量 exit 0；常量码 ⊆ 契约码；契约非零码 ⊆ 常量码；须有 WaitForExit + 进程退出码返回'
        Tier = 'fast'
    }
    LaunchSmoke = @{
        Args = @{
            Check = $true
        }
        Carrier = '进程生命周期（超时/退出）+ %TEMP% 诊断文件集合（StartupFailure / FunctionLibFallback）'
        Domain = 'Meta'
        Expect = 0
        Family = 'Launch'
        Form = 'Closure'
        Note = 'macro 判据「能启动」：只判 bootstrap 层，不判引擎业务失败；缺失启动器 ⇒ fail-fast'
        Tier = 'fast'
    }
    LaunchTrace = @{
        Args = @{
            Check = $true
        }
        Carrier = '契约 Trace 表 + 实跑 --diagnose 新增日志内容标记'
        Domain = 'Meta'
        Expect = 0
        Family = 'Launch'
        Form = 'Consistency'
        Note = 'K4 失败可复算：Trace.Dir/Tee/KeepDays 在册，诊断实跑必落日志且含契约哈希/阶段/判定证据'
        Tier = 'fast'
    }
    LayoutTextFit = @{
        Args = @{
            Check = $true
        }
        Domain = 'Constraint'
        Expect = 0
        Note = '布局「比例 + 最小像素」双约束：commandModule 各槽位文本适配（静态配置判据 + 像素实测）'
        Tier = 'full'
    }
    LegacySymbolsRetired = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '旧路退役（R7）：事后重查判据 verify:still-exists=0 · 钩子主账（probeOnly 分支存在）· 删除完成判据=版本前进'
        Tier = 'fast'
    }
    LevelRegistry = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '层注册表守卫 L1–L6（身份单 C0-3）：层集三处相等 / facet 完备 / 层图合法 / 层字面量棘轮 / kind 可映射 / 扫描面正对照；负对照必红'
        Tier = 'fast'
    }
    LlmControlContract = @{
        Args = @{
            Check = $true
            SelfTest = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = 'LLM 控制契约冻结（C0）：4 词表双向全等 + 键族字面量单源 + 负对照必红'
        Tier = 'fast'
    }
    LlmControlSingle = @{
        Args = @{
            Check = $true
            SelfTest = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '命令面单实现（C1）：写点=1 / 零 kind 分支 / 幂等短路 / 工具面单入口 / 路由声明≡执行体 / 负对照必红'
        Tier = 'fast'
    }
    LlmRoutingSurface = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Boundary'
        Note = 'LLM 路由生效面：L1 禁静默降级(catch→local) / L2 缺省声明面(禁硬编码 local 兜底) / L3 生产兜底非 local / L4 自举不覆写配置真实 provider / L5 来源可审计(RouteOrigin origin)'
        Tier = 'full'
    }
    LocInversion = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Mode = 'Report'
        Note = 'loc 控制反转（G2-a/b）：位置字面量≤基线 / IContextLocResolver 定义=1·实现=1 / Operation 内零构造；-SelfTest'
        Tier = 'fast'
    }
    LogBudget = @{
        Args = @{
            Check = $true
            Latest = $true
        }
        Domain = 'Meta'
        Expect = 0
        Family = 'Observability'
        Form = 'Ratchet'
        Note = '日志体积棘轮（L0+L5）：总字节/单键字节 ≤ 基线 / 失败全文副本 ≤1 / 同 key+identity+version 的 Info ≤1 / 新增键须声明预算；输入=已捕获日志（-Latest ⇒ Data\Logs\runs\<runId>\console.log；未关闭/缺失 ⇒ exit 2 不可判定）'
        Tier = 'fast'
    }
    LogChannelSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Family = 'Observability'
        Form = 'SingleSource'
        Note = '日志出口唯一化（G3）：白名单外 Console.Write ≤ 基线（棘轮）/ 独立设备日志开关=0 / 自有日志文件路径=0 / LogRunCapture 实现=1 ∧ ConsoleCapture=0 / 正对照 LogRepository.Write≥1'
        Tier = 'fast'
    }
    LogEmitNoKeyBranch = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Family = 'Observability'
        Form = 'SingleSource'
        Note = 'P1：发射链（PlaceholderFramework + BasicMethod.Logging）不得按 msgId 写降噪分支（msgId== / switch(msgId)）=0；正对照 msgId≥1'
        Tier = 'fast'
    }
    LogicalRefDrift = @{
        Args = @{
            Check = $true
            SelfTest = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '引用对账守卫 RD1–RD5（快照 ⇄ 物理清单 ⇄ 身份合法性）：档位 shadow/enforce 由 Baselines\Agent\LogicalRefDrift.psd1 声明；码表单源 = ReconcileDriven\Semantics\reference_drift_codes.json；正对照扫描面 ≥ 基线；-SelfTest 五类合成样本必红'
        Tier = 'fast'
    }
    LogMessages = @{
        Args = @{
            FailOnDynamic = $true
            StrictChanged = $true
            StrictFields = $true
            StrictOrphans = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = '基线棘轮（检查 3/4/5 计数只减不增）+ 增量红线（-StrictChanged：仅对 git 改动文件的未注册引用与字段漂移判红）+ 字段双向契约（-StrictFields，2026-11-12 E13 升档）；测试面（Environment\CentralTest）显式移出发射点扫描面；-Strict/-StrictOrphans 仍为全量严格模式；-NegativeControl 为判据自证（注入未登记 msgId 必须 exit=1）；-UpdateBaseline 为写操作，聚合器禁用'
        Tier = 'full'
    }
    LogTemplateBinding = @{
        Args = @{
            Check = $true
            EnforceFailureLevel = $true
        }
        Carrier = '源码结构事实：*_log_messages.json 的 msgId/占位符 vs .Log("id", new { ... }) 键集'
        Domain = 'Process'
        Expect = 0
        Note = '日志模板与调用点绑定门禁：未登记 msgId / 漏绑定占位符（字面量 {x} 输出）；基线 Baselines\Process\LogTemplateBinding.psd1（只降不升）'
        Tier = 'fast'
    }
    MaterializeSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '物化单点（UFK G-EMK-2）：MaterializeCoreAsync 实现=1 · 全部物化消费点（入队/结算/产出）消费 AllRequiredPresent · 消费点≥1 · 直写 mirror ≤1；负对照（双实现/不判回执/消费面坍缩）'
        Tier = 'fast'
    }
    McpSemantics = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = 'MCP 语义加固（MS1–MS5）：上下文单源 / 截止单源（无 60s 常量）/ 正对照调用点计数 / 结果可达性单点 / 身份禁模型填写 + 负对照'
        Tier = 'fast'
    }
    MembershipReadSymmetry = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '成员读口对称/保真（P3a-1c）：反向结果 carrier 含空因+序可判性 · 成员读口返回 MemberKeySetResult · 空因唯一出口 ToMemberKeys · 无序读面显式 throw · 负对照（缺序可判性/裸列表/静默读面）必红'
        Tier = 'fast'
    }
    MembershipSemanticsDeclared = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '容器↔成员基数三方一致（P3a/M-1）：relation-ops.arity ⇔ reference.max ⇔ IContainerMemberPort 契约基数词；负对照（改 arity/max/契约）必红'
        Tier = 'fast'
    }
    MountCallSites = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = 'UMF 调用点棘轮 + 批量语义（循环内 MountTarget/ApplyAsync 禁）+ 仲裁窗口（MountScope.CorrelationId 必填）；基线 Baselines\Node\MountCallSites.psd1'
        Tier = 'full'
    }
    MountDeclaration = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = 'UMF 声明对账：每个绑定引用真实 [Relation] / 每个 ensure operation 至少一个绑定 / Stage·Family·Posture 闭集词表；负对照必红'
        Tier = 'full'
    }
    MountFailurePosture = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = 'UMF 失败姿态：门面判空走旧写的三元回退只减不增 / 生产禁用 MountBindingCatalog.Default；基线 Baselines\Node\MountFailurePosture.psd1'
        Tier = 'full'
    }
    MountRead = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = 'UMF 唯一读入口：UI/Session 直连图查询点数 ≤ 基线（只减不增）/ 负对照必红；基线 Baselines\Node\MountRead.psd1'
        Tier = 'full'
    }
    MountSingleWriter = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = 'UMF 唯一写入口：history_owns_node 写路径=0 / ScopeFramework 不再产出 node_to_node 归属 / Agent 侧裸写 task→node 归属=0；负对照必红'
        Tier = 'full'
    }
    NativeGlassFace = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = 'RequireGlassFace 族不得回落到 muted_surface/row_surface；control_face 必须 glass_fill 且无 flat 回退'
        Tier = 'full'
    }
    NoClearWrite = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '无清空写（VSC-3）：C1 SetView 下线 / C2 _pendingStreamClear 下线 / C3-C4 无 Trim(0)/空串清空目标；负对照清空写点必红'
        Tier = 'fast'
    }
    NodeChain = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Mode = 'Report'
        Note = '链完整性（NC1–NC5）：链计划单实现 / 同序冲突可见（ConflictReason→ChainReason） / 原因码受控 / 槽文法单源 / 负对照必红'
        Tier = 'fast'
    }
    NodeCollectPort = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '节点收集式输入端口守卫 C1–C5（inports=nodes.*）：保留 token 白名单 / 单次性 / 出参唯一 / 正对照（收集端口声明数≥基线且 fn∈投影类白名单）/ 负对照（合成 `inports=node.*` 必须报 C1）；运行时 counterpart = WorkflowFunctionRefValidator 的 C1–C3'
        Tier = 'full'
    }
    NodeDeclSingleSource = @{
        Args = @{}
        Domain = 'Node'
        Expect = 0
        Note = '节点域声明单一来源桥接线守卫 C1–C5（X1/W5 建面）：FrameBinaryRefs.props 登记 Usharp.Adapters.Node（否则语言桥不可见）/ UsharpNodeSpecSource 实现 ISpecSource / 域定义面 JSON 存量缺口报告口径（U1 目标清零）/ 正对照（注册行数 ≥ 基线）+ 负对照（合成缺失注册必须被同一判据命中）；报告模式起步（Args 空 = 不设强制；-Check 转强制）'
        Tier = 'full'
    }
    NodeEdgeIntegrity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '归属边跟随落库事实（I2）：C1 node_refs 声明 / C2 旧产出枚举生产调用点=0 / C3 实例键禁截断 / C4 实例键→裸键兼容读 / C5 PersistResult 单源 / C6 边写节点存在断言 / N1-N2 负对照 / D1 可选 DB 幻影边审计'
        Tier = 'fast'
    }
    NodeFlowDomainMatch = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '工作流↔节点域对应守卫（U4）：[Node] uses=/produces= 域 token ∈ Config\nodes\*.ushar 的 [Domain] 集（双向对账）；正/负对照防假绿；基线 Baselines\Node\NodeFlowDomainMatch.psd1'
        Tier = 'full'
    }
    NodeFramework = @{
        Args = @{}
        Domain = 'Node'
        Expect = 0
        Note = '节点框架纯净性 A–H 段 + S 段（S-1：Form=Stream ⇒ 身份模板单键）：语言类型不漏进位置层 / 无进程静态可变配置 / 无硬编码位置反解 / 位置层不引上层契约 / 运行态面不得声明为载体（FW-5 Error）/ 声明运行态面须有 run 身份承接点（告警）/ 实例分区零领域词与零实现依赖 / Stream 声明面单键身份（与 NodeSpecValidator spec.stream-identity-multi-row 对偶）；-ShowDetail 显示详情'
        Tier = 'full'
    }
    NodeGather = @{
        Args = @{}
        Domain = 'Node'
        Expect = 0
        Note = '节点聚拢通用框架 G1–G3：声明闭合（node-gather-*.json 的 kind-shaping.family ⊆ families + 有 families 须留 "*" 默认塑形）/ 零领域（Gather 层零上层 using Operation·Share·Agent·Usharp 与零域键字面量 process·task-node·conversation·segment·message）/ 接线唯一（INodeGatherService 注册点恰 1 = NodeGatherHosting.TryAttachAll；框架层不消费 INodeDomainPort）'
        Tier = 'full'
    }
    NodeHierarchyRefs = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '节点层级引用声明守卫 E1–E5（W1：归属边事实只在声明面）：闸A 0 错 / 边类型集合双向对账（声明 ⇄ 唯一字面量源 ReferenceTypes 实测用到集；CrossDbReferenceTypes 已退化为别名门面）/ 退役常量写用法债务只减不增（HistoryOwnsNode）/ [Ref] 字段白名单（禁未注册字段：静默忽略 ⇒ 假声明）/ 正对照 + 负对照（`loc=` 必须被字段判据命中，且闸A 对其 0 错）'
        Tier = 'full'
    }
    NodeIo = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '节点文档内核（Share.NodeIo）：语言/实现隔离（零 Usharp/INodeStore/Sqlite/上层 using）/ 零领域 switch / 位置反解单源（仅 NodeScopeResolver）/ 载体原语收口（仅 NodeDocumentPort* 与 NodeStreamSession）/ 负对照必红'
        Tier = 'fast'
    }
    NodeKeyAddress = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '节点键地址守卫 A1–A7（批次 1）：位置键字段 ⊆ 身份坐标 ∪ 位置 local / local 自洽 / 身份坐标声明齐备 / 同域键模板可区分 / 单写者多落点提示 / 实例位置 id 一致 / 正对照（位置数 ≥ 8 基线）'
        Tier = 'full'
    }
    NodeLocConsistency = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '节点 loc 单源一致性守卫 C1–C4（HV-1 / U12 L-7 / L-6）：loc 字面量只允许出现在定义清单（新增即违规）/ 回退债务清单只减不增（列示现存 4 件）/ ReadScope 构造点须带 Loc（读侧位置来源 = 反解，禁绕过）/ 正对照（单源定义 + 声明面 [Space] Loc + ReadScope 构造点数 ≥ 基线）'
        Tier = 'full'
    }
    NodeLocPlacement = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '节点位置反解声明守卫 C1–C5（U12：位置 = loc 反解，不手写声明）：闸A 编译 0 错 / 反解域完备（位置 id ∪ Loc 词表，双向无游离）/ 反解唯一（每位置恰一行）/ 正对照（位置数 ≥ 基线）/ 负对照（U12 §13.2 原样形态必须报 US1003 ∧ US1009）'
        Tier = 'full'
    }
    NodePortPurity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '节点端口纯净性守卫 C1–C5（CT-U3 / P20 / §2.2）：位置层可执行引用零 Usharp（csproj 引用行 + 源码去注释后）/ 位置层不引 HierarchyMethod·UniversalReference（K6）/ 引 Modules.Node 的 Usharp 工程恰为白名单 {Usharp.Adapters.Node} / 正对照（桥接工程存在 ∧ 引用 Modules.Node ∧ 实现 ISpecSource）/ C5 读面三态收口（F-4：三态词面 OkButEmpty·Unavailable·IsUnavailable 在位 ∧ 读面适配器消费 IsUnavailable；附负对照）'
        Tier = 'full'
    }
    NodePromptBinding = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '节点提示词绑定：模板槽 ⊆ PromptSlot 词表 / node:// domain 已声明 / 禁 SQL 旁路 / 禁新增 ContextNodeKind 用法；正负对照'
        Tier = 'full'
    }
    NodeReadSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '节点读面单源：task-node 读轴声明闭合（read-scope/source/edge/normalize/order）/ 端点归一生产调用点 ≤ 基线（唯一实现 NodeKeySetResolver）/ 框架读面零自写剥离 / Modules.Node 零上层依赖 / ReadScope.Keys 与 KeyPrefix 互斥；负对照=删 read-source 必须判红'
        Tier = 'fast'
    }
    NodeWriteBypass = @{
        Args = @{}
        Domain = 'Node'
        Expect = 0
        Note = 'P6-A 委托接线架构不变式：键格式声明化 / 端口准入单源 / 节点写路径单源 / 运行态面结算单源 / I 段 Stream 结算恰 1 次写（B/C/I 段为 Error；I 段防退回逐帧写）；-ShowDetail 显示详情'
        Tier = 'full'
    }
    NoFullBake = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '构建入口禁全量出口：Build-Product 的 -All 不得映射 profile 且必须 fail-fast；Build-Effective 禁隐式 launch、必须委托 plan-run、必须拒绝 .sln；正则正负对照自证'
        Tier = 'fast'
    }
    NoFullRepoScan = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = 'F0 全仓扫描棘轮：50 处存量只降不升；未登记命中文件/总量不守恒即红；受控 rebuild 白名单；负对照必红'
        Tier = 'fast'
    }
    NoJsonPayloadNewDomain = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '新域（Round）载荷禁 JSON 解析（ND1–ND4）：扫描面≥3 / FromJson 命中=0 / 写入器走 MaterializeRecordAsync / 负对照必红'
        Tier = 'fast'
    }
    NoNoneToken = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = '取消令牌贯通（N1–N3）：接缝文件在位 / CancellationToken.None 字面量=0（豁免须 unbound-cancel-ok）/ 正负对照'
        Tier = 'fast'
    }
    NoProbeArtifacts = @{
        Args = @{
            Check = $true
        }
        Carrier = 'git ls-files 索引清单（被跟踪文件名）+ 模式负对照'
        Domain = 'Meta'
        Expect = 0
        Note = '被跟踪文件不得匹配探针命名 __gate_neg_probe__* / *_neg_probe*（夹具混入产品仓 ⇒ exit 2；探针统一由 Gate\New-GateNegativeProbe.ps1 生成）'
        Tier = 'fast'
    }
    NoRelationJoin = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '集合查询实现点（C3）：唯一实现点存在且第二自 join 实现点 = 0（基线 Allow 棘轮）；负对照必红'
        Tier = 'fast'
    }
    NoRelationLiteral = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '关系边名字面量（C2）：C# 边名字面量 = 0（适配器白名单在基线 Allow）；边名集合来自 [Ref] edge= 单源；负对照必红'
        Tier = 'fast'
    }
    NoRoleAttribution = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '归属判据：C# 中 Role ==/!= ConversationRole.* 归属判定 = 0（面选择走通道白名单）；负对照必红'
        Tier = 'fast'
    }
    NoTransientInPrompt = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '提示词禁入临时上下文：ToolRaw/Audit 类块必须被拒（prompt-class-violation / not-eligible 双判据）'
        Tier = 'fast'
    }
    ObservabilityFrameIdentity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'SingleSource'
        Note = 'M2b 身份：三态可分（Resolved/Missing/NotApplicable）+ 身份键 (runId,seq) 单源 + 帧键带 runId'
        Tier = 'fast'
    }
    ObservabilityPayloadSanity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'Consistency'
        Note = '观测载荷卫生：ur_nodes Doc 载荷禁乱码与类型名泄漏'
        Tier = 'full'
    }
    ObservabilitySurface = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '可见化观测面守卫 C1–C8（F-P0-1c/1d/1i / C-5）：名册在册且已登记 EmbeddedResource / 事件数 ≥ 基线(46) / AgentLog 面关键三键在册（正对照）/ 乱造键不在册（负对照）/ 名册 ∩ 语义台账 = ∅（第二作者）/ 双门面发射面成对（AgentTrace.Visibility + AgentLog 镜像 + ModuleLog 镜像）/ ModuleLog 面（Agent.Modules 10 调用点）关键键在册 / 运行期读面（C8 零落盘修订：连实时出口 agent-observe-<pid> 采样，断言"可连 ∧ 关键键可检索"；Agent 未运行 ⇒ ⊥ 报告态不违规，-VerifyDeploy 转违规，-PipeName/-WindowSec/-Backlog 控窗口）'
        Tier = 'full'
    }
    OperationContract = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Carrier = '源码结构事实（git 索引面 Frame\CsharpPrj + Projects，排除 BuildOutput/obj/bin/_deprecated）+ 影子账 Data\Tests\operations\*.jsonl'
        Domain = 'Process'
        Expect = 0
        Note = '长操作契约（G-OP-0..8）：影子闭合/一时钟（CancelAfter 棘轮）/一账本（ ExecutionLedger 定义=1 + Seal 后写必抛）/受理≠完成（Detach 体内禁 await）/能力三级（Executable·DeclaredOnly 互斥）/心跳停滞（Watchdog+Stalled+profile 静默阈值）/身份单源（GetTaskKey 兜底棘轮）/三数恒等（Declared=Executed+Skipped+Unexecuted）/池单路径（构造点·Configure 调用点·发送工厂实现=1）；基线 = Baselines\Process\OperationContract.psd1；-SelfTest 对每项给合成负对照'
        Tier = 'fast'
    }
    OperationLayering = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'SingleSource'
        Note = 'Agent 三层分层（OL-1..OL-17）：Store 禁词=0 / Context 只读 / LlmRequest 构造=1 / 厂商名=0 / 记录实现=1 / 依赖拓扑 / 选择集写点=1 / 落库=1 / 旧命名空间=0 / 装配器不引 Store 端口 / wiring 槽位=登记点 / 多装配器全量登记 / Snapshot 含统一记录 / 描述符三字段各有读取点；OL-19..21 shadow 只报告；负对照必红'
        Tier = 'fast'
    }
    OperationLayerIsolation = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'N-1 Operation 同层引用隔离（方案 §2.3 G-1）：棘轮基线 18 条只减不增 + 目标对 WorkFlowMethod<->DataStoreDriven 恒 0；层号真源 modules.json roots.layer；D3/D4 正负对照'
        Tier = 'full'
    }
    OperationRowCarriesActor = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'Consistency'
        Note = '操作行承载执行体（G5 操作流承载模型 + F3 分发目标集）：RenderOperations 行模型含 subagent/targets 键 ∧ 框架 actionPanel 模板含 {subagent}/{?targets}{targets} ∧ 零 Role 兜底（承载单源 ToOperationRow）；正/负对照'
        Tier = 'fast'
    }
    OrchestrationKernel = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '编排内核单一性（Block 单内核 / Pipeline 适配 / Circuit 描述）：C1 Block 零引用 / C2 BasicMethod 禁反向依赖 / C3 执行循环与重试唯一 / C4 结果类型唯一 / C5 Pipeline 委托内核 / C6 Circuit 走 BlockPipeline / C7 正负对照'
        Tier = 'fast'
    }
    PipelineFrameSingle = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = 'pipeline 帧源单源（PF1–PF5）：帧源=1 / plan+publish 定义各=1 / 计划调用=1 / 正负对照'
        Tier = 'fast'
    }
    PixelWriterSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '像素写者唯一（09 R2）：四处写入口都有 owner 守卫 + 会话按 owner 早退 + 叶子两处复核 + 合成落笔回退计数有声明力（-NegativeControl 为离线负对照）'
        Tier = 'fast'
    }
    PortContextShapeEquality = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'UPC D-F5 三出口同形：IPortContextConsumer 实现=3 且均调用 PortContextProjection.Project(context)，Consumer 类体无字段裁剪；负对照单侧裁剪必红'
        Tier = 'fast'
    }
    PowerShellHostSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = 'PowerShell 宿主单源（B10）：Plate\PowerShellHost 唯一实现（物化解析/探测/一次性脚本/长驻会话/通用配置）∧ 0 字节 alias 必须物化为真实目标 ∧ Agent/FileDriven 只调用（RunFileAsync/Locate）∧ 非单源面无 PS ProcessStartInfo ∧ "-File" 字面量仅限 Runner/Session/Probe ∧ reparse/WindowsApps 语义仅限解析器 ∧ 能力失败保留稳定码 ∧ PsRuntime-Host 必须经 plain payload 且 ConvertTo-Json 深度 ≤8（A6–A12）'
        Tier = 'fast'
    }
    PreflightCost = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '前置开销守卫 P0–P4（因4）：事实索引单源（*.specs 独立扫描 ≤ 1 ∧ 消费 Get-TestInventory）/ 对齐指纹增量（Get-ContentFingerprint -CachePath 接线）/ bake 新鲜度短路（Test-CsharpBakeFresh）/ 锁分层（Test-BuildGateBusy 探针 + Invoke-Verify 构建相位后释放门）'
        Tier = 'full'
    }
    PresentationContract = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '呈现契约（B1）：模板无 role 条件/role=tool；呈现类模板键在位；过程面不引用 bubbleRow；锚点裁决经 PresentationResolver；正/负对照'
        Tier = 'fast'
    }
    PresentationVocabulary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '呈现词表：role 引用点单源，禁死词回流'
        Tier = 'full'
    }
    PrjBridgeDecoupling = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'PrjBridge 解耦守卫（INV-PB-1）：桥产物 AssemblyRef 零 Agent.*/GameEditor.*（结构事实=元数据引用表）⇒ Agent/Engine 任意变更不迫使桥重编'
        Tier = 'full'
    }
    ProductIdempotency = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '幂等键必填且不含易变分量：schema 负向前瞻 + C17 判据注册 + 易变分量正则单源（判据载体 = Gate\Spec\ProductIdempotency.gate.psd1）'
        Tier = 'full'
    }
    ProjectionKernelBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'Boundary'
        Note = '投影内核边界：内核零领域依赖'
        Tier = 'full'
    }
    ProjectionResultParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '投影结果对拍：五态受控词齐全且宿主不伪造成功'
        Tier = 'full'
    }
    ProjectionSingleHost = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '投影宿主单点：宿主唯一，承载面只做门面'
        Tier = 'full'
    }
    ProjectionStepLiveness = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '投影步骤活性：声明序 = 执行序，禁空计划与旁路'
        Tier = 'full'
    }
    ProjectReferences = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '项目引用形态守卫 P1–P3：扫描面 = Frame + Projects 全部 csproj（与映射源 modules.json 解耦）/ 跨子树指向 CsharpPrj 必须 $(Proj_<项目名>) 且悬空 = 0 / 正对照（扫描数 ≥ 基线，防解析面失效）；唯一实现 = Share\Solution\Test-ProjectReferences.ps1'
        Tier = 'fast'
    }
    PromptBudget = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '提示词预算硬顶：超总预算拒绝、超块预算裁剪且可见、上限声明单源'
        Tier = 'fast'
    }
    PromptCacheStability = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = '提示词单源与缓存稳定（B6）：C1 段声明面在册且无第二张别名表 / C2 required_prompt_ports ⊆ cline_execute.inports（结构事实） / C3 UI 无节点端口反读（快照单源） / C4 指纹基线（report 级） / C5 负对照'
        Tier = 'fast'
    }
    PromptManifestSingleSource = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '冻结 prompt 声明单源（B4）：Context 零领域词 · 四加载器 CompileSources=0 · Axioms 零引 Context · reader 定义/注册=1 · manifest 嵌入点=1 · 负对照必红'
        Tier = 'fast'
    }
    PromptPlanDeterministic = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '提示词计划确定性：块序表单源、计划入口唯一、哈希实现唯一'
        Tier = 'fast'
    }
    PromptSegments = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = '提示词段装配（P1–P4）：会话链不以短常量作 L0 / 种子 System 与 L0 段集同源 / 执行体步 system 可达 / 负对照'
        Tier = 'fast'
    }
    PromptSelectionOnly = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '基础提示词只读预览 + 选择：事实源产 selection facet、渲染期消费 provider、禁止逐段可写 text'
        Tier = 'fast'
    }
    ProvenanceBinding = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '角色绑定只由声明面给出：上游可解析 / 禁自比 / OnUnrecorded∈{Fail,VisibleSkip} / Consumer 必声明 ConsumersFrom'
        Tier = 'fast'
    }
    ProvenanceScopeCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
            SelfTest = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '来源域覆盖（派生）：TargetPath 非空 ∧ mapped==total ∧ 域唯一 ∧ 角色/上游与引用边一致 ∧ 声明面无 provenance 块 ∧ 派生表==事实复算 ∧ 负对照必红'
        Tier = 'fast'
    }
    ProvenanceScopeProjection = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '上游域投影（派生表）：Producer 有 OutputRoot/Record / Consumer.Upstream ⊆ Producer / 不自比 / 事实可用时域集==复算（无事实显式 Unavailable）'
        Tier = 'fast'
    }
    ProvenanceSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '来源代际判据单源：摘要实现点=1 / 本地摘要副本=0 / generation-v2 与 consumed-v3 写点各 1 / 声明面 ConsumersFrom 非空 / 内核零领域词'
        Tier = 'fast'
    }
    PsCapabilityFileOnly = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '能力库文件化守卫：BasicMethod\Capability 下 .psm1/.ps1 必须同名 .contracts.json / 能力体禁内联执行（Invoke-Expression/scriptblock::Create/iex）/ 契约 function 必须出现在实现文件 / action 须 verb.object / 正负对照'
        Tier = 'fast'
    }
    PsSkillToolMap = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = 'SKILL↔ActionToTool 对账（R-05）：contracts action 集 == ActionToTool.Keys，ActionToTool.Values == SKILL.md 契约轨工具名集；正/负对照'
        Tier = 'fast'
    }
    PublicApiAdditive = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'SingleSource'
        Note = '公共 API 只允许加法：签名基线 Baselines\PublicApi.json 的条目不得删除/改签名（P2）；写开关 -UpdateBaseline 不在聚合器使用；负对照基线多余签名必红'
        Tier = 'fast'
    }
    ReadFactCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Drift'
        Note = '读路径事实覆盖（R1–R5）：read-paths.json 每条路径 facts 非空 / 域 ⊆ [Gather] / anchorCapable=false 须给理由 / session-message 必声明 terminal+archived'
        Tier = 'fast'
    }
    ReadIdentitySingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '行身份单源：存储键→表映射 = 1 · 旧标签表 = 1 · 域注册面 ≤ 基线 · 节点域单点读 ≤ 基线'
        Tier = 'fast'
    }
    ReadinessSingleEntry = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '就绪/诊断单点（F4）：ReadinessFace.Of 定义 = 1 ∧ 旧 RenderReadinessHtml = 0 ∧ 恒假常量 IncludeGatherDiagnostics = 0（声明驱动 GatherDiagnosticsSwitch）；正/负对照'
        Tier = 'fast'
    }
    ReadModelSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Carrier = '生成目录 JSON 结构（op.model ↔ readModels[].model）+ 源码静态计数（IReadModelProjector 实现数 / 视图缓存形态）'
        Domain = 'Process'
        Expect = 0
        Note = '读模型单源 R1–R5：op.model 声明闭合（悬空/死声明判红）/ 视图侧缓存形态棘轮（只降不升）/ 投影实现数=声明数 / 负对照三样本必红 / 版本源词表 + versionProbe 非空；基线 = Baselines\Process\ReadModelSingleSource.psd1；判据口径 = op 级 model=（channel=ReadModel 为命令通道枚举，不参与）'
        Tier = 'fast'
    }
    ReasonCodeClosure = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Closure'
        Note = '原因码闭集：UiReasonCodes ⊆ 产物 kind=reason 的 key 集 / reason.value ∈ 已声明 loc / alias.value ∈ reason key 集 / 正对照 reason>=26 ∧ alias>=5；SurfaceReasonCodes 以基线白名单显式列出（待文案授权）；-SelfTest 四类合成样本必红'
        Tier = 'fast'
    }
    RecognizerVocabulary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Parsing'
        Expect = 0
        Note = '识别词表守卫 R1–R11：声明面（Config\recognizers.json）JSON 合法且结构齐备 / kind 唯一且含兜底类 / 规则 kind ∈ 词表 / match 仅结构谓词 / TS 侧零词表副本（W-2）/ 负对照（防假绿）/ 正对照基线 / R8 C# 镜像对账（到期：缺失即违规）/ R9 live∩snapshot 成节点类别 = ∅ / R10 聚拢声明品类闭合 / R11 双向对拍（镜像字面量集 ≡ 声明面；编译视图须经 RecognizedKinds.All）'
        Tier = 'full'
    }
    RecordDraftSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '记录草稿单源（F5）：旧同值字段 DetailSnapshot 引用 = 0 ∧ 基线字段 DetailBaselineJson 在位（装载写一次/保存后更新/恢复读基线）；正/负对照'
        Tier = 'fast'
    }
    RecordSingleTextForm = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '记录单一文本形态（B3/RED-06）：DetailPayloadJson 引用 = 0（载荷视图由记录态派生）· DetailRecordJson 在位；正/负对照'
        Tier = 'fast'
    }
    ReferenceExclusion = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '引用框架禁引守卫 B5（C1–C3）：UR 只引「词表 DSL + 图算法只读服务 + 资源模型」—— WorkflowExecutor / IWorkflowExecutor / IUniversalReferenceManager（Agent 面）/ Reference.Relationship / BranchManagement 在两扫描面 0 命中；正对照（适配器面须命中 IUniversalReferenceManager）+ 负对照（合成禁引必报）'
        Tier = 'full'
    }
    ReferenceVocabulary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '引用关系词汇守卫 A1（C1–C4）：边类型/端点类型字面量只住唯一源 ReferenceTypes.cs（其余常量类只做别名转发）/ 零依赖层豁免（ScopeFramework·DeclarativeDataflow，只减不增）/ 正对照（单源命中 ≥ 基线）/ 负对照（合成字面量必须被同一判据命中）'
        Tier = 'full'
    }
    RefreshFetch = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'UI 刷新取数（R1 消息边界只投递 / R2 按需投影 member_keys / R3 树版本快照 / R4 批量取数 / R5 禁同步等待 / N1 负对照）'
        Tier = 'fast'
    }
    RefreshFrameworkBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'Boundary'
        Note = 'UI 刷新通用框架红线（Strategy.Refresh）：框架内零领域串（agent/conversation/db/task/session/history）/ 零上层依赖（Agent./Plate./UiBackend./FrontEndDriven.）；正负对照 -NegativeControl'
        Tier = 'full'
    }
    RegionEmptyOutlet = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Note = '区域空态出口（S3/TH-23）：每条 region reasonLoc 可达 · data-empty 产出点=1 · 空因透传不压平 · 正对照用例存在 · 负对照必红'
        Tier = 'fast'
    }
    RegionLayoutCoverage = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Note = '区域布局单源：格位完备/唯一/不越界 · 零自动放置（属性产出点=1 ∧ CSS 按名格位=0）· 缺席即不参与 · 空态仅 present · 弹性下限（构建期判红 + 产物 floors 零下限=0 ∧ 计数=columnsCount）· 单点注入（主题零 grid-template-* 字面量 ∧ 基础样式只认 --ui-grid-* ∧ 注入点=1）· 注释可对账（R13 四处注释 vs 行为）· 正对照 · 负对照必红'
        Tier = 'fast'
    }
    RegionProducerParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '2D producer 集 = 3D 已实现集 + 3D 显式不实现集（禁静默分叉）'
        Tier = 'fast'
    }
    RegionSingleLayer = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Note = '区域单层化（S1/S2）：五件套=0 ∧ Evaluate 定义=1 · RegionLayoutStyleModule=0 · 尺寸三值 · 绑定闭合 · 无字符串拼 HTML · 面词表单源 · 正对照 · 装配单源（mainInner=0 ∧ 一次解析=1 ∧ 形状决策=1）· 负对照必红'
        Tier = 'fast'
    }
    RegionTreeP6 = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '区域树 P6：host 的 textContent 不得含标签字面量，裸 RawText 根不得静默丢弃'
        Tier = 'full'
    }
    RelationGather = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '关系聚拢点：G1 聚拢点实现=1 且调用点直连写=0 / G2 层向（UR 不得 using Operation./Modules.Node/LiteDB/Plate.DslMethod；Modules.GraphProcessing|Pipeline 豁免）/ G3 派生单源（ContainerReferenceGrounding 必须委托 [Derive] HistoryNodes）/ G4 负对照'
        Tier = 'fast'
    }
    RelationGraphParity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '关系图三方对账：ensure 关系的 edge 已声明 + 每条 ensure 有 [Mount] 绑定 + Mount 反向不悬空 + stage/family/posture/order 受控 + Derive via 边已声明；负对照删 [Mount]/换未声明边必红；基线 Baselines\Data\RelationGraphParity.psd1'
        Tier = 'fast'
    }
    RelationPlan = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '关系声明面单源：E1 [Relation] 存在 / E2 edge ⊆ [Edge] / E3 归属边恰一 ensure / E4 hierarchy contains 对账 / E5 负对照 / E6 intent+exists 显式 / E7 C# 归属边字面量 ≤ 基线（负对照）'
        Tier = 'fast'
    }
    RelationTransactionAtomic = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '关系写事务原子（K4）：事务端口实现=1 · 聚拢点原子分支=1 · 装配透传=1 · 回滚可见=1（禁顺序调用+补偿冒充原子）'
        Tier = 'fast'
    }
    RenderCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '字段覆盖率三表联立：frame-kinds:fields × fields.generated × surface-map.generated（缺一即红）'
        Tier = 'fast'
    }
    RenderLayerStoreFree = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '渲染层只接收模型：Agent.Ui\Ui\Views\** 内存储端口引用 = 0'
        Tier = 'fast'
    }
    RenderLiteralLabel = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Mode = 'Report'
        Note = '渲染面文案单源（B4/C3）：builder+renderer 汉字字面量=0 · UiLocCatalog.Text 正对照≥1 · 扫描面文件≥2 · 负对照必红'
        Tier = 'fast'
    }
    RenderNoDomainBranch = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '详情呈现零域分支（G4 呈现投影聚拢点）：RenderNodeDetail 消费 state.DetailNote、零硬编码节注、编辑器受可编辑门约束（禁假可用）；正/负对照'
        Tier = 'fast'
    }
    RenderNoStringConcat = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '渲染桥零字符串拼接（N1 HTML 标签字面量 / N2 StringBuilder / N3 拼接式字符串 / N4 string.Concat / N5 领域中文）：渲染只产节点，序列化唯一出口 = FragmentSerializer；负对照 -NegativeControl'
        Tier = 'fast'
    }
    RenderPurity = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '渲染纯度（D5/R4）：Ui/Views/Rendering 端口写 = 0 · Preview.Bind 写点 = 1（WorkspaceRenderScope）· 装配面调用 ≥ 1 · 负对照必红'
        Tier = 'fast'
    }
    ReorgSingle = @{
        Args = @{
            Check = $true
            SelfTest = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '节点/轮次重构为任务（A0）：流三向闭合 / 零业务分支 / task 写点=1 / verdict 写点=1 / 空因可见 / 负对照必红'
        Tier = 'fast'
    }
    ReplaySingle = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '回放单入口（F4）：WorkReplay 定义=1 / 回放实现不触网不引 Cline / raw_ref+proposal_hash 齐备 / 负对照必红'
        Tier = 'fast'
    }
    RoundFailureEnvelope = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'Consistency'
        Note = '失败信封与单轮 trace（R1/R3/R7）：R1 契约 / R2 载荷+序列化 / R3 Failure 单写点 / R4 Round_trace 单发点+登记 / R5 Faulted 写入白名单 / P1 正对照 + N1 负对照'
        Tier = 'fast'
    }
    RoundNodeShape = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '轮节点形状（RS1–RS4）：投影字段齐备（container/round/status/parts/cost/termination/verdict/answer）/ Seal 强制 Terminal / SealPartial 强制原因 / 负对照必红'
        Tier = 'fast'
    }
    RoundNodeSingle = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '轮节点单写（RN1–RN5）：写入口=1（RoundNodeWriter）/ 键由身份模板求值 / 未封轮拒写 / 负对照必红 / 扫描面≥5'
        Tier = 'fast'
    }
    RoundResultSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '唯一结果面/运行输入契约：round-result-v1 与 round-context-v1 各单一定义点，结算处各消费一次，载荷自述版本'
        Tier = 'fast'
    }
    RoundRunIdentity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '轮写运行实例身份（R5）：写身份含 runInstance（phase@instance）· 实例来源=会话运行上下文 · 禁确定性轮键冒充'
        Tier = 'fast'
    }
    RoundShape = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '轮次形状守卫 S1–S4（A-2 / P2-4）：样本轮次经同一 TS 执行器重放后须满足 required / terminal=exactly(n) / pairings；负例（missing-*）必红；完整性账 emitted+countedOnly+unrecognized=total'
        Tier = 'fast'
    }
    RoundStatusWriteSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '轮状态写点唯一：CommitRoundStatusAsync 定义=1；调用点仅 provider 1 处'
        Tier = 'fast'
    }
    RowIdentityBareKey = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Ratchet'
        Note = '行身份裸键回退单处（B3/SCT-10）：RowSelection.Decode 仅允许出现在 DomainRoute（唯一分派点）；正/负对照'
        Tier = 'fast'
    }
    RunConvergence = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '运行收敛守卫 C0–C3（过程层 P6）：-Class 精确类名须收敛为恰 1 单元 / 未命中 fail-fast（禁静默全工程扫描白跑）/ 同工程多目标归并为 1 单元；正负对照防假绿'
        Tier = 'full'
    }
    RuntimeMirror = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = '运行期镜像一致性（F-09）：源 *_log_messages.json（FileDriven/Frame.CsharpPrj/Plug.Agent）与 DrivenConfig 树 → Runtime/Config 副本 SHA256 相等；未构建 Runtime ⇒ 不适用 PASS；哈希判据正/负对照'
        Tier = 'fast'
    }
    SaveDispatchNoDomainSwitch = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Boundary'
        Note = '记录保存薄分派（B3/SCT-06）：SaveRecordAsync 体内域分支 = 0，域知识下沉 IRowSaveHandler 表；正/负对照'
        Tier = 'fast'
    }
    ScriptNoFixedSleep = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Family = 'Meta'
        Form = 'Ratchet'
        Note = '脚本禁固定等待：action=sleep 且 target ≥ 1000ms = 0（失败须落在强判据，禁「未跑完」）∧ wait-until 有界轮询能力在位（WaitUntilSystem 注册）∧ 正/负对照'
        Tier = 'fast'
    }
    SectionWrite = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '写入单位 = 节（L1 写入口只接受 SectionPlan[]，无「按 region 逐目标产出写目标」的第二路径）；判据载体 = Gate\Spec\SectionWrite.gate.psd1（原基线已删，判据并入 spec）'
        Tier = 'fast'
    }
    SelectionContract = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '选择态契约（作用域×槽）：C1 切换器声明 view 槽 / C2 锚回退链唯一实现 / C3 领域消费点=2（会话页+DB页，证明通用）/ C4 导航禁归一化占位键 / C5 负对照'
        Tier = 'fast'
    }
    SelectionSourceSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '选择来源注册表单源：契约接口=1、目录类=1、注册方法=1（重复注册在实现内抛）'
        Tier = 'fast'
    }
    SemanticCentralization = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '语义集中守卫 SC1–SC2：收口类定义点 ≥ 基线 / 域内边类型字面量直接赋值（非豁免）≤ 基线（只减不增）；基线 = Baselines\Meta\SemanticCentralization.psd1'
        Tier = 'fast'
    }
    SendDeclarationCoverage = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '发送面声明覆盖（F2）：发送入口零裸 null,null（经 SessionSendDeclaration 显式派生）∧ Agent.Ui 内 "dispatch" 字面量 = 0；正/负对照'
        Tier = 'fast'
    }
    SessionDuplication = @{
        Args = @{}
        Domain = 'Data'
        Expect = 0
        Note = '会话逻辑重复消除（台账 D1–D17）：默认基线模式（拦新增重复点，未达标项可见化为[待消除]）；-Final 为终态模式（按 Target 判，批完成后启用）；-ShowDetail 显示逐条实测'
        Tier = 'full'
    }
    ShareMessagingBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Boundary'
        Form = 'Boundary'
        Note = '通用信息传递内核边界（Share.Messaging）：C1 领域零泄漏 / C2 零 ProjectReference / C3 禁时钟与网络 / C4 唯一状态枚举 / C5 直连禁令（Share 树禁 ITransferKeyStore·ISessionSend·SignalIntake）/ C6 三处登记齐备 / C7 正负对照 / C8 适配器面'
        Tier = 'fast'
    }
    SignalDeclaration = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '信号声明面（S1–S6）：状态词表↔枚举 / 生命周期可达终态且终态无出边 / 三张判定表总函数形态 / 六段流闭合 / Obs required+enum / fn 常量登记'
        Tier = 'fast'
    }
    SignalTraceSchema = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'Closure'
        Note = '信号 Trace（T1–T4）：六相位闭集 / Signal 运行期日志键全登记 / 关键可见化键在册 / 六段 fn 描述符正对照'
        Tier = 'fast'
    }
    SingleAnchor = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'SingleSource'
        Mode = 'Report'
        Note = '数据锚单源（G3-a..c）：ApplyAnchor 入口=1 / 焦点写锚=0 / SetCurrent* 只在 ConversationViewService；-SelfTest'
        Tier = 'fast'
    }
    SingleWriter = @{
        Args = @{}
        Domain = 'Data'
        Expect = 0
        Note = '默认检查模式；H 段 Stream 位置键单键（单行不变量：form=stream ⇒ key 模板无逐事件坐标）；-ShowDetail 显示详情'
        Tier = 'full'
    }
    SliceActionEvidence = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '破坏性动作证据门（S11）：删除行必须带 cause/effect/completion · applied ⇒ affected>0 · v1 行只报不可判定；判据单源=Share.DataSlice.SliceEffectQuery；基线 = Baselines\Data\SliceActionEvidence.psd1（B5 起 enforce）'
        Tier = 'fast'
    }
    SliceBusinessDrift = @{
        Args = @{}
        Domain = 'Data'
        Expect = 0
        Mode = 'Report'
        Note = '账实漂移门（S10）：slice_head 存在性 ⇔ 业务行存在（经 slice_rowkey 定位）· 三态 Match/Mismatch/Undecidable · 判据单源=Share.DataSlice.SliceReconcile；基线 = Baselines\Data\SliceBusinessDrift.psd1（shadow）'
        Tier = 'fast'
    }
    SliceIntegrity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '切片账本完整性（S1–S9/S11）：连续性/链连续/缺口可见/锚点摘要/去重与 blob 齐备/提交区间/因果覆盖/源全覆盖/归档守恒 · 引用终裁齐全且无重复 · 判据单源=Share.DataSlice.SliceIntegrity · 负对照必红'
        Tier = 'fast'
    }
    SliceLedgerConsistency = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '主账档位一致性（E6/E8/D6）：enforce ⇒ tables.ushar 有 capture≠off 的表 ∧ Scope.Mode≠off；rowLedgerByTap 只能由 ledger.Enforce 派生；内置负对照必红'
        Tier = 'fast'
    }
    SliceLedgerSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '切面主账单源（R1）：enforce 档行级主账 = CommitFactSliceTap · 钩子 append 仅 DDL · probe 档不写行/rowkey · appender 工厂单点 · enforce 缺提交面 fail-fast · 声明面单源'
        Tier = 'fast'
    }
    SnapshotOverlaySingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Mode = 'Report'
        Note = '快照覆写单写（SO1–SO6）：合并实现=1 / 覆写写点=1 / 基底零写入 / 键派生注入 / schema 校验 / 负对照必红'
        Tier = 'fast'
    }
    SolutionUmbrella = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '伞工程解决方案守卫 S1–S6：伞集合由 modules.json roots 推导（根目录直属 csproj ∧ 该根无独立 sln）/ 叶子不得直挂 MainProj.sln / 禁 Solution Folder 与 NestedProjects / 悬挂与重复登记 / 配置行双向一致；含正负对照（叶子直挂与文件夹必被捕获）'
        Tier = 'fast'
    }
    SpecBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Spec'
        Expect = 0
        Note = 'spec 生成/手写边界（R0 基线冻结）：源码树零生成物 / 清单非空 / 正负对照；基线 Baselines\Spec\SpecBoundary.psd1'
        Tier = 'full'
    }
    SpecExempt = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = 'spec-exempt 登记与到期闭合（D-06）：每条豁免须 owner=<归属> + expires=<yyyy-MM-dd>；到期未收敛 FAIL；内置正/负对照防判据空转'
        Tier = 'full'
    }
    SpecGeneratedBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Spec'
        Expect = 0
        Note = 'spec 生成/手写分离边界（R4 SEP）：源码树零生成物 / obj 零第二生成物（K2）/ 生成码头注释 / 源⇄产物双向 / manifest 一致性（条件判据）；基线 Baselines\Spec\SpecGeneratedBoundary.psd1；-Warn 为回退开关'
        Tier = 'full'
    }
    SpecOnly = @{
        Args = @{
            Baseline = 'Tools\Gate\baselines\SpecOnlyGate.baseline.json'
            Root = @('AgentTest', 'UsharpTests')
        }
        Domain = 'Spec'
        Expect = 0
        Note = '测试载体单一化（AT2001 工具期对拍）：已启用范围（UsharpTests 根级 / Agent.Core.Tests 工程级）内未豁免的 [TestMethod] 即 FAIL；棘轮基线只减不增（新增手写测试 / 向已豁免文件追加）'
        Tier = 'full'
    }
    SpecPortLedger = @{
        Args = @{
            Check = $true
        }
        Domain = 'Spec'
        Expect = 0
        Note = 'spec 端口台账漂移守卫（R3）：用例 given ports 引用键 ⊆ 端口台账（Standards\ports\*.specs 的 port <键>）∧ 内联 chain 端口 impl.productFields ⊇ out.fields ∧ 正/负对照；治簇 A「绑定未登记端口仅运行期可见」'
        Tier = 'full'
    }
    SpecToolingContract = @{
        Args = @{
            Check = $true
        }
        Domain = 'Spec'
        Expect = 0
        Note = '规格工具链契约（R2）：SYNOPSIS / 确定性 exit（Debt 棘轮）/ 无深度计数；基线 Baselines\Spec\SpecToolingContract.psd1'
        Tier = 'full'
    }
    SqliteTablePolicySingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = 'Sqlite 白名单/封顶单源（B1/DUP-01）：`DefaultLimit=200`/`MaxLimit=1000` 字面量各恰 1 · `IsUserTable` 定义恰 1（SqliteTablePolicy）；正/负对照'
        Tier = 'fast'
    }
    StateMachineDeclaration = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Declaration'
        Note = '状态机声明面（D1–D7）：[Machine] 类型级声明 · 迁移唯一/终态封闭/可达 · 实例字段=0 · 词元闭集 · manifest.machines 对账 · 零 step 登记 FlipBy · 正/负对照'
        Tier = 'fast'
    }
    StateMachineDefinition = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Declaration'
        Note = '状态机定义（D1–D4）：定义必须 Build（启动期校验）· ValidateAndThrow 定义点恰 1 · Agent 根定义复用 Instance · 负对照必红'
        Tier = 'fast'
    }
    StateMachineSingleWriter = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '状态机单写（W1–W5）：_path 只在运行时 · 状态机不直写宿主字段 · AgentStatus 只在投影器 · turn.Stage 写点=0 · 策略只在施加器'
        Tier = 'fast'
    }
    StateMachineTerminalOrder = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Consistency'
        Note = '终态顺序（T1–T4）：终态只从 Projecting 进入 · RunCompleted→CallsSettled→Committed→Projected · 终态取快照派生 · 负对照必红'
        Tier = 'fast'
    }
    StateSnapshotContract = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Consistency'
        Note = '快照契约（S1–S4）：快照字段齐备 · 未知不折 0（CallCountsOrUnknown）· 调用面事实注入供数口 · 负对照必红'
        Tier = 'fast'
    }
    StateVocabularySingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '状态词表单源（V1–V4）：登记表↔定义点齐备 · 投影点在位 · 未登记生命周期词表=0 · IStateMachine 定义点≤3'
        Tier = 'fast'
    }
    StorageWriteEntries = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '双库写入入口收敛：图库 owner 创建点 = 1 · 连接工厂/直构节点库/载荷写 ≤ 基线（结构事实：调用点计数）'
        Tier = 'fast'
    }
    StoreReadPayloadRecordForm = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '读端口记录体形态（B2/ERR-06）：载荷 = 记录体 JSON（IDocumentCodec 解码投影），禁列字典序列化；正/负对照'
        Tier = 'fast'
    }
    StoreReadPortSingleTable = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '存储读端口单表（B1/RED-10）：IStoreTableReadPort 无 ListTables · ReadRows(int limit) 为唯一读方法 · ListTables 调用点 = 0 · StoreTableRow.Collection 在位；正/负对照'
        Tier = 'fast'
    }
    SubprocessEncoding = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '子进程/控制台编码（P0）：E1 RedirectStandard* 必须同处显式 Standard*Encoding（UTF-8）/ E2 PS 入口设 [Console]::OutputEncoding 必须同设 $OutputEncoding / E3 生产层禁 Encoding.ASCII|Default|GetEncoding(0) / E4 ENC-MARK 往返不变量（UTF-8 保真、CP936 必现 ?）；负对照 缺编码重定向与半设入口必红'
        Tier = 'fast'
    }
    SurfaceAssets = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '表面资源守卫：资源声明闭合与零绝对路径'
        Tier = 'fast'
    }
    SurfaceCacheLedger = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '贴图会话无缓存账（B4-2）：SurfacePaintSession 无 _cache/new Bitmap/引擎直调，且有 DrawImageUnscaled；负对照必红'
        Tier = 'fast'
    }
    SurfaceCardFaceSingle = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '卡片面单构造（B7-5）：new SurfaceCardFace( 仅 Composer + SurfaceCardFace.Inherit；负对照必红'
        Tier = 'fast'
    }
    SurfaceCarrierNeutral = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Note = '载体中立扩面（Paint 上提绊线）：Share\Frameworks\SurfacePaint 与 Strategy\SurfaceHosting 代码内 Control/Form/Timer/IMessageFilter/WM_/System.Windows.Forms = 0'
        Tier = 'fast'
    }
    SurfaceChainSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = 'UI 表面链数=1：写板/端口/求值/Bind 单点，第二 α 出口=0，声明快照唯一，页底降级路只降不升（棘轮+正负对照）'
        Tier = 'fast'
    }
    SurfaceContractSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '表面契约单源：Clamp=1 / LegacyTestLook=0 / Negotiate=0 / Enabled 外部写=0 / 档位字面量=0（解析器除外）'
        Tier = 'full'
    }
    SurfaceCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '视图/容器/区域闭合：owner=view / role·slot·write 齐全 / 映射存在 / 容器列入所属视图 / region∈ui-regions kind / 每 kind 有容器引用；负对照脏映射必红'
        Tier = 'fast'
    }
    SurfaceDeclarationParity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '声明→产物对拍：appearance.ushar 的层 primitive/z/depth/thickness、材质 overlap、令牌 value/tiers 与 surface.generated.json 逐字相等；声明未写 ⇒ 产物不得有该键（禁缺省压平）、产物不得有声明外条目；负对照改档值/删体积键/改声明 z 必红'
        Tier = 'fast'
    }
    SurfaceFieldSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '表面场单链：内核实现=0（未接线禁假件）/ 帧发布点=1 / 帧读取点=1（Hub）/ 投影端口消费≥1 / Card 侧零载体泄漏（-SelfTest 为离线负对照）'
        Tier = 'fast'
    }
    SurfaceFrameBudget = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '窗口帧预算：每窗口恰一个刷新 slot / 一个帧生产者'
        Tier = 'full'
    }
    SurfaceFrameLedger = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '表面帧账：账本单写者 + 三段恒等式 + 交付恒等式（Composed=Delivered+Partial+Superseded+Aborted+Pending）+ 帧 id 唯一'
        Tier = 'full'
    }
    SurfaceFrameSingleProducer = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '窗口帧单生产者：S1 声明单源（Strategy/SurfaceHosting 内 new GatherViewSpec=0）/ S2 surface-frame-input producer=1 / S3 快照构造仅 Composer / S4 TryFrame 仅 Composer+EngineBackend+端口门面'
        Tier = 'fast'
    }
    SurfaceLightSingleSample = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '光采样单源（B5-1）：SurfaceLightPort.Sample 调用点恰 1（SurfaceLightPointer.Apply）；负对照必红'
        Tier = 'fast'
    }
    SurfaceLogTemplates = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = 'surface.* 日志模板守卫'
        Tier = 'full'
    }
    SurfaceMappingCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '映射/载体/槽位闭合：每映射 html.tag·winforms.control·text 键齐全 / 每容器载体有结构 / 每 slot 至少一个 bind≠none 且 prop 非空；负对照删 tag 必红'
        Tier = 'fast'
    }
    SurfaceMaterialGeneric = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '材质通用化：通用层存在 / 声明键齐全 / 核 σ 单源 / 无材质名分支'
        Tier = 'full'
    }
    SurfaceMaterialPublish = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '材质目录单写入口：Set* 外部调用为 0、每装配根 1 次 Publish、SkinDecorator.Enabled 只由 HasPublishedSurfaces 决定'
        Tier = 'full'
    }
    SurfaceNodeMatrix = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '表面节点矩阵（09 R1/R3）：槽词表每项都有行 + 族槽 ⊆ 行 + 角色策略/角色→槽 switch = 0（-NegativeControl 为离线负对照）'
        Tier = 'fast'
    }
    SurfaceNoPerControlTimer = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '无每控件 Timer：计时走帧级统一入口'
        Tier = 'full'
    }
    SurfaceParity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '载体能力闭合：每图元每载体 caps 三态齐全 / 每被层引用图元至少一载体 supported / profile 材质层可落地 / unsupported 载体仍有结构；负对照全 unsupported 必红'
        Tier = 'fast'
    }
    SurfacePointerSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '指针来源单源（B5）：生产实现恰 1（WinFormsPointerSource）；负对照必红'
        Tier = 'fast'
    }
    SurfacePresentSingle = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '表面呈现单源：呈现模型文本三元式=0 / 兑现等级词表=5 且内联字面量=0 / 失败拍落 none 调用=1 / 引擎原因码字面量=0 / 交付写点=1 / 失败载体随健康快照；含正负对照'
        Tier = 'fast'
    }
    SurfaceProgram = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '表面程序结构闭合（surface-v1）：容器 view=owner / write 受控 / 映射存在 / 视图→容器闭合 / 无孤儿映射 / 外观闭合（层→图元、材质→层+fallback、Profile→材质、caps 三态、每图元有落地载体）；负对照删映射必红'
        Tier = 'fast'
    }
    SurfaceRenderBoundary = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '渲染层边界冻结（棘轮）：Rendering 内 `using Share.<非Rendering>` / `SurfacePaint.*` 逐条登记于 Baselines\Process\SurfaceRenderBoundary.psd1；基线外新增边判红，基线内失效边只报可销账；负对照未登记样本必红'
        Tier = 'fast'
    }
    SurfaceRenderHostSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '载体渲染宿主单源：解析路径=1 / 声明读取分相位（Compose 无 Resolved）/ 上下文单出口（unbound+duplicate 各 1）/ 家族产物 FamilyRenderArtifact=1 且空态=0 / 零读者成员=0；自检请显式 -SelfTest'
        Tier = 'fast'
    }
    SurfaceRoleCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '角色化声明覆盖（B6）：每容器有 role / 嵌套容器 parent+appearance 成对 / role_{host,card,nested,leaf}_slot 各 1；负对照必红'
        Tier = 'fast'
    }
    SurfaceSceneSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '第二像素生产者退役守卫：ISurfaceCompositor 实现=0 ∧ 场景工厂=0（-SelfTest 为离线负对照）'
        Tier = 'fast'
    }
    SurfaceSecondImplementation = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Note = 'Paint 第二实现计数（棘轮）：手写 DPI 比例 / 手写 px 取整 / 有界封送编排；另立两条定位判据——呈现顺序单执行点（重复数 = N-1）与分层窗口 z 序（合法载体实现，非消除项）'
        Tier = 'fast'
    }
    SurfaceShadowSoft = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '柔和阴影落笔（S0）：SurfaceRaster.Blur + ShadowBoxSoft/ShadowPadding + Exclude；负对照必红'
        Tier = 'fast'
    }
    SurfaceSinglePlacement = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '单源类型只允许出现在 ConstraintWall.SingleSourceTypes 登记目录（Compat 仅允许自证转发的别名）'
        Tier = 'full'
    }
    SurfaceSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '外观单源类型唯一（surface-single-source-v1 可执行声明面；声明面与 ConstraintWall 白名单不得分叉）'
        Tier = 'full'
    }
    SurfaceSlotDeclaration = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '槽结构事实唯一来源（04 D1）：契约无硬表 + Card 槽行 6 列 + Frame @surfaceSlot 覆盖全槽 + 受控词对 + 生成物计数正对照'
        Tier = 'fast'
    }
    SurfaceSourceSingle = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '表面源码零具体值：Surface/Skin/Paint/Capability 面不得出现 hex 色值与 \d+px 字面量（声明面与生成物豁免）；负对照合成 #ffffff 必红'
        Tier = 'fast'
    }
    SyntheticVisible = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'UPC D-F7 合成壳可见：合成分支调用 AsSynthetic + SyntheticOnly，且不得 rowsEmptyReason=null；卡片模型含 ContextSynthetic；负对照清空因必红'
        Tier = 'fast'
    }
    TableConvergenceSingleEntry = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '表结构收敛单入口（B1/DUP-08）：MigrateToPure/ResetToPureIfNeeded 降级 internal · 外部调用点 = 0（经 EnsureConverged）；正/负对照'
        Tier = 'fast'
    }
    TableWriteDeclaration = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '表写声明完备性（行写通用化 S5/S7）：每个 [Table] 须含 write: 段（fail-closed）；不可写须附 reason=；行端口注册表单源（TryGetRecord + 四存储键）；正/负对照'
        Tier = 'full'
    }
    TaskConcurrencySemantics = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Closure'
        Note = 'C1 组 API 定义唯一 / C2 无跨组聚合 / C3 嵌套组校验 / C4 容量门先于 Running / C5 L0 三端口唯一 / C6 领域零内联并发 / C7 负对照'
        Tier = 'fast'
    }
    TaskHistorySingleEntry = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '归拢写边单入口（DUP-01/ERR-01..03 防回退）：Attach/DetachTaskCommand 构造点唯一于 TaskHistoryCommandPort.cs；归拢写面禁 UserRequested（统一 SystemExplicit）；正/负对照'
        Tier = 'fast'
    }
    TaskRevisionAxis = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '真实版本轴（K3）：ur_tasks __rev 写入 + ProbeAsync 覆写 + revision-unsupported 可见出口；禁 mtime 冒充版本'
        Tier = 'fast'
    }
    TaskSpecIngress = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '唯一 Ingress：spec 版本/mode/执行器先于写入校验；坏行读失败可见化；生产禁止裸 SQL 直写 tasks'
        Tier = 'fast'
    }
    TaskStateIntentSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '任务状态迁移提交（R6）：Pause/Resume/Cancel 唯一提交点 · 控制面直调原语=0 · 回执含真实版本探针 · 版本未前进不得报完成 · Cancel 必落库'
        Tier = 'fast'
    }
    TaskStatusParity = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Consistency'
        Note = '任务状态词表对账（P1–P6）：枚举终态 · 展示矩阵全词表 · HSM 终态→池终态显式映射 · 删除回执不混执行状态 · 语义单源 · 第二实现=0；负对照必红'
        Tier = 'fast'
    }
    TaskStatusSingleWriter = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Process'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '任务状态单写（S1–S4）：直写标记=0 · 状态提交调用点=基线 · 行 patch 直调池=基线 · 扫描面正对照；负对照必红'
        Tier = 'fast'
    }
    TemplateAccessSingleEntry = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '模板访问单入口（F6）：除 ConversationTemplates 自身外直取 HtmlUiHost.Templates = 0 ∧ ConversationTemplates.Resolve 在位；正/负对照'
        Tier = 'fast'
    }
    TemplateContract = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = '模板参数契约：JsonConfig 实例 template 可解析 / required 参数满足 / functionName 与 events.click 恰一 / ${param} 已声明；负对照缺事件绑定必红；基线 Baselines\Declarations\TemplateContract.psd1'
        Tier = 'fast'
    }
    TestBuildFramework = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '测试构建通用框架守卫 T1–T4：输出拓扑单源（测试工程禁本地 OutputPath）/ 产品面单源（禁 Reference 直连权威目录与 CopyProductClosure）/ 兼容入口薄转发 / 保留策略（published ≤1、无 dmp）；负对照合成 OutputPath 必红'
        Tier = 'fast'
    }
    TestDoubleParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '测试替身一致性守卫 D0–D3（因6）：测试侧 `new <Type>{ Member=… }` 引用的成员须 ∈ 产品类型成员面（含 record 主构造）；含继承子句的类型跳过（禁猜测，防假红）；标的 < 基线下限即红'
        Tier = 'full'
    }
    TestFileOwned = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'FA2 测试侧可达性：载体文件（测试特性/命名）必须投影到 ≥1 源码文件（L1 词干 / L2 声明类型 / L3 covers）；新增即红，存量棘轮（_TestLayoutReachability.psd1）；Exempt 车道不参与；不要求 1:1'
        Tier = 'fast'
    }
    TestIncremental = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'R1–R3 增量执行账（T1–T5）：同批 (unitId,inputFp) 执行 ≤1 ∧ 批次号一致 · inputFp 未变却执行（E3 force 除外）· inputFp 变了却复用 / 账本非绿 / 无条目 · 无账本却声称未变 · 跳过 reason 为空 ⇒ 红；载体 = BuildOutput\<cfg>\.test-index.json + .test-results.json；正负对照常跑；无运行索引 ⇒ SKIPPED_NO_TARGET（跳过 ≠ 通过）'
        Tier = 'fast'
    }
    TestIncrementGuard = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'TA6 增量守卫：只看 .csproj 增/改名（D 不判）；测试工程须 ProjectMap 命中 ∨ Exempt 车道 ∨ Obligation 豁免，源码工程须有测试投影 ∨ 豁免；git 增量取不到 ⇒ 不可判定即红（fail-closed）'
        Tier = 'fast'
    }
    TestLayoutDebt = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'TD1 债务到期巡检：扫描 reachability/structure 基线事实行 + 账本 Overrides/NamingVariants 的 DueWhen；到期未清即红，无日期 ⇒ attest（不可判定，不伪装为通过）'
        Tier = 'fast'
    }
    TestLayoutOverride = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'FA4 例外有效性：Kind ∈ {Edge,Waiver}（Edge: From(tst)/To(src) 存在且 Applied=true；Waiver: Scope ∈ 能力集且 Target 存在）；Origin ∈ 能力集，Debt 必带 Owner+DueWhen；Granularity 无判据消费 ⇒ 仅 attest 形状'
        Tier = 'fast'
    }
    TestNamingVariant = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'FA5 命名变体预算：Strict/SpecOnly 测试工程目录叶/工程名须 `.Tests`/`.SpecTests` 结尾 ∨ 命中已登记变体；变体命中数 ≤ Budget（预算缺失即红），未登记形态即红'
        Tier = 'fast'
    }
    TestPathMirror = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'FA1 路径镜像：Strict/SpecOnly 测试工程须可被 L0 规则定位 ∨ 命名变体 ∨ 辅助工程；集合棘轮（_TestLayoutStructure.psd1 的 PathMirrorUnmapped.Allowed），集合外新增即红、只减不增'
        Tier = 'fast'
    }
    TestProductFreshness = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'FA7 跑前新鲜度（治 §9 假阴性陷阱）：产品工程最新源 mtime ≤ 权威 dll mtime（F1）、staged 副本与权威 (mtime,length) 相等（F2）、权威 dll 必须有同名源工程（F3）、ShaderDecl 工具不旧于其源（F4）、测试构建框架 props/targets 必须 XML 合法（F5，治「注释里 -- 让整树无法求值」）；GameEditor.GlassSpike 显式排除（孤儿工程，不计入验收）；产物 = Data\Tests\gate\TestProductFreshness\latest.json'
        Tier = 'fast'
    }
    TestRunFaceAligned = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = '装载面对齐：BuildOutput\Debug 平铺面 ↔ net10.0-windows 同名 dll SHA256 全等 ∧ 缺件=0；正对照 run dll >= 基线 MinRunDlls（面坍缩 ⇒ 红）；-SelfTest 合成差异/缺件必红（内容指纹，非 mtime）'
        Tier = 'fast'
    }
    TestSourceArtifactConsistency = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'FA8 源码→产物→引用面一致性预检：C1 依赖索引引用的 dll 必须在盘 · C2 仓库自有程序集必须有同名源工程（已并入/删除的旧 dll = 孤儿产物，点名删除/隔离）· C3 同名程序集唯一路径 · C4 孤儿程序集与真源的同名类型（CS0433 预演）· C5 dll 不得旧于其源 · C6 测试依赖索引不得旧于测试源码（治「改了源码/测试但产物是旧的」假绿）；引用面 = BuildOutput\.test-deps\*.json；负对照四类合成样本常跑；产物 = Data\Tests\gate\TestSourceArtifactConsistency\latest.json'
        Tier = 'fast'
    }
    TestSourceReachable = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'FA3 源码侧可达性：可测源码文件应被 ≥1 测试投影（生成/纯接口/纯枚举自动豁免）；新增即红，存量棘轮；不承诺「每个 .cs 都有 XxxTests.cs」（禁诱导空测试）'
        Tier = 'fast'
    }
    TestSpecsSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'TestLayout'
        Expect = 0
        Note = 'FA6 spec 源有效性：`.specs` 的 `migrate source` 必须指向存在的文件/目录；悬空集合棘轮（_TestLayoutStructure.psd1 的 SpecsMigrateSourceDangling.Allowed），集合外新增即红、只减不增；正负对照常跑'
        Tier = 'fast'
    }
    TextClipSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '文本截断单源（B1/DUP-02）：Modules/Node 截断字面量恰 1（TextClipPolicy）· DeclaredShaper 经 TextClipPolicy 取值 · StorageFramework 截断 ≤1；正/负对照'
        Tier = 'fast'
    }
    TextKernelPurity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '通用文本代数纯度：零领域常量 · 裸判空仅语义承担位 · TextState/Apply/Compose/From 四单源；负对照防恒真'
        Tier = 'fast'
    }
    ThreadingLanePolicy = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'TOF 车道策略结构事实：固定六车道、每车道并发/容量/丢弃策略显式声明、禁无界队列（INV-2）'
        Tier = 'fast'
    }
    ThreadingLogKeys = @{
        Args = @{
            Check = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = 'TOF 观测键登记闭合（L1 清单形状 / L2 预留键泄漏 / L3 未登记即红（存量棘轮）/ L4 已登记一致性）；不写 fde 词表，只校验登记清单与源码字面量'
        Tier = 'full'
    }
    ThreadingUiBlocking = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'TOF 迁移门禁：UI/帧/刷新路径零同步等待（GetAwaiter().GetResult）与零 Control.Invoke，Task.Run 只减不增'
        Tier = 'full'
    }
    ThreadingUsage = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'TOF 迁移棘轮：Threading 之外的 Task.Run 计数只减不增（T5 清理面），防新链绕开车道直接起线程池'
        Tier = 'full'
    }
    ToolCallConvergence = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'SingleSource'
        Note = '工具调用聚拢（A1–A7）：Launcher 不再装配 / 注册单点 / 客户端单实例 / 声明面单一 / 无回环回退支 / 内核纯净 / 无依赖倒置'
        Tier = 'fast'
    }
    ToolFaceClosed = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '工具面封闭（F4）：face 白名单 ≥3 / apply 禁入 / Validate 调用 ≥1 / 声明面含 tool_face / 负对照必红'
        Tier = 'fast'
    }
    ToolFaceDeclaration = @{
        Args = @{
            Check = $true
        }
        Domain = 'Usharp'
        Expect = 0
        Note = '工具面/MCP 装配声明守卫 D1–D5（P0/P2 建面）：Config\tool-face.json 三段齐备 / 执行端与内部面（cline/answer）不外泄 / face.tracks 非空 / 正对照（faces 数 ≥ 基线）+ 负对照（合成 cline.expose=true 必须被同一判据命中）；U6 转强制（Args Check = 校验模式，违规 → 退出码 1）'
        Tier = 'full'
    }
    TopologyLineage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '拓扑血缘（C6）：derives= 字段对形态/端点闭合/边键唯一 + 生产调用点（DeclarativeTopologyLineage ∧ PlanFromField）≥1；负对照必红'
        Tier = 'fast'
    }
    TransferKey = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Closure'
        Note = '键址传递框架 KTF：键文法/方向-kind-status 词表/6 个 transfer_key_* 单步/agent.transfer 族/ps_runtime+transfer_key 轨/powershell tool_face=full/仓库+数据根双写'
        Tier = 'fast'
    }
    TransferLineage = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '传递血缘：parentCapsuleId 链无环，环检测单实现且被准入消费'
        Tier = 'fast'
    }
    TypeCatalog = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '类型目录守卫 TC1–TC5：声明↔生成物三方差集=0 / 三件套（carrier/validator/values）齐备 / 哨兵 agent-types-v1 / 负对照（缺 validator 样本必红）'
        Tier = 'fast'
    }
    UiAcceptance = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'Closure'
        Note = 'UiAcceptance：04 §1 V1–V10 视觉验收 + §2 日志断言的唯一裁决入口（表驱动、缺证即红）'
        Tier = 'full'
    }
    UiAnchorWrites = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '选择态单写者（E04）：C1 SetCurrentHistory/SetCurrentTask 只允许在 ConversationViewService.cs / C2 BuildViewOutputAsync 具备 rememberTask 申报面；负对照 handler 直写必红'
        Tier = 'fast'
    }
    UiBudget = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'UI 流原语闭合（B1 契约 / B2 协调器分支 / B3 DomOps 原语 / B4 JS 落地 / B5 负对照）；帧预算阈值随后续批扩项；基线 = Baselines\Meta\UiBudget.psd1'
        Tier = 'fast'
    }
    UiBundleSingle = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = 'UI 声明单源（14 号方案 M0/M1 + 声明指纹框架化 DF1-DF4）：唯一入口 @bundle=1（ui.entry.ushar）+ include 非 optional 缺件=0 + includes≥8 正对照 + 产物 ui.generated.json/ui.baseline.json/SurfaceSlots.g.cs 逐字节=复算 + 纯度守卫 I1（运行根文件/未登记角色⇒红）+ ui.generated.json 读点≤1；禁指纹副本（UB4 已删）'
        Tier = 'fast'
    }
    UiCarrierParity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '三载体声明一致性：carriers 单源 = 单元 carriers = surface-map 角色载体集；负对照缺载体必红'
        Tier = 'fast'
    }
    UiCommandSingle = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = 'UI 命令账（UC1–UC5）：Append=1 / 调用点=1 / 写点=1 / 声明存在 / 负对照'
        Tier = 'fast'
    }
    UiConfigFreshness = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '配置新鲜度单源：唯一判据 = Invoke-UiConfigGeneration -Check（生成器复算覆盖 5 份产物：surface/dist×2/Card ui.generated/ui-surface）+ 壁纸令牌存在性与下拉清单一致；禁平行摘要判据'
        Tier = 'fast'
    }
    UiControlSurface = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Closure'
        Note = 'UI 控制面（U-A/U-C/U-D/U-I + 正对照 regions=5/locs>=339/containers=21）：surface_view_ 记录=0 / UiView 无 regions 列 / 产物区域逐项具值 / 运行时零 region.Kind 判定 / 非活动区域不建容器；数值单源 Baselines\Ui\UiControlSurface.psd1；-SelfTest 四类合成样本必红'
        Tier = 'fast'
    }
    UiDecisionSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = 'UI 决策单源（06 P0.3）：宿主侧政策符号（GlassOf/ChannelOf/TryGetOpaqueFill/TransparencyPolicy/PageBackground）与 switch(control) 只降不升；计划产出/消费点计数可见'
        Tier = 'fast'
    }
    UiEscapeSingleSource = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '编码单源（框架级）：E1 生产层禁直调 HtmlEncode/HtmlText.Encode（唯一编码点 = UiMarkup.FromText）/ E2 壳装配禁 MarkupTag.Text（槽位类型化）/ E3 二次转义指纹 &amp;# 为零；负对照必红'
        Tier = 'fast'
    }
    UiFileSize = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = 'Agent.Ui 单文件行数上限（LINES_THRESHOLD=1000；按行数取 PerFileMax，扫描面下限防坍缩）'
        Tier = 'fast'
    }
    UiFoldFrameSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '单拍帧 + 折叠单点 + 单一公开渲染入口 + 渲染器零可变日志静态'
        Tier = 'fast'
    }
    UiGlassContrast = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Ratchet'
        Note = '玻璃观感对比度：四指标像素实测 + 逐块材质判定 + 棘轮基线'
        Tier = 'full'
    }
    UiIncremental = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'UI 增量契约（I1 日志 sink 具备 UiWritePlan.Append( + RenderBlock( / I2 禁回退 SetHtmlAsync( / I3 整页 Render 调用面收口 / I4 负对照）；基线 = Baselines\Meta\UiIncremental.psd1'
        Tier = 'fast'
    }
    UiLocDeclaration = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = 'UI 位置反解（loc 反转）：C1 闸A 编译 0 错 / C2 spec 键集 ≡ 声明坐标集（G1/G3，无生成物）/ C3 C# 引用 loc 闭合 / C4 Views 中文字面量棘轮只降不升；负对照=未声明 loc 与缺行声明必红'
        Tier = 'fast'
    }
    UiMaterialPropertyWriter = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '材质属性写点唯一（扫描面=FrontEndDriven 全子树）：材质写点=WinFormsPropertyProjector.cs 恰 1；声明属性写点仅 WinFormsControlAdapter.cs 与 WinFormsSurfaceBackend 的 descriptor 字段；负对照未白名单写点必红'
        Tier = 'fast'
    }
    UiNoViewBranch = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '渲染层零视图分支（P2/B2）：C1 switch(viewType)/if(viewType==) = 0 / C2 视图差异在目录 Regions / C3 渲染器按 model.Regions 单点拼接；负对照视图分支必红、区域分派不误报'
        Tier = 'fast'
    }
    UiOwnership = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'UI 声明/loc/模板/主题只允许落在 Projects\Card\config\ui；Agent 出现声明文件即判红（棘轮下移至 0）'
        Tier = 'full'
    }
    UiPipelineParity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '单语义对拍：dist ui.generated.pipeline ≡ Card ui-surface.pipeline（键名 camel/snake 归一 + 布尔 1/0 归一后逐值相等；负对照合成分叉必红）'
        Tier = 'fast'
    }
    UiProgramCoverage = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = 'UI 个性化单一声明程序（ui-v1）：槽位→token 闭合、每载体元素齐全、皮肤链无环、单元无零样式；负对照未知 token 必红'
        Tier = 'fast'
    }
    UiProjectionCapability = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '投影能力矩阵：caps 键文法(channel_primitive) / property 通道须声明 property_fill / property_fill 必须 supported（可承载 alpha）；负对照 property_fill=supported-opaque 必红'
        Tier = 'fast'
    }
    UiReadOutcome = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '读取代数单源（D03/D05）：C1 框架 UiReadState 四态 + UiReadSpec 在位 / C2 领域消费 UiReadGateway / C3 旧 TaskConversation* 三态不残留；负对照旧枚举必红'
        Tier = 'fast'
    }
    UiReasonTableSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '原因码词表单实例：一张表 / 一个 Lazy / 一个未知码出口'
        Tier = 'fast'
    }
    UiRegionCarrier = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Closure'
        Mode = 'Report'
        Note = '区域承载（产出必须有承载区）：R1 非流区域按声明 producer id 注册各=1（禁枚举匹配）/ R2 NodesHtml 单一消费 / R3 面布尔清零 / R4 循环零区域分派 / R5 声明四处闭合 / R6 计划行在位；-SelfTest 第二 producer 等负对照必红'
        Tier = 'fast'
    }
    UiRegionOwnership = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '区域归属（P1）：C1 nodes 不再前置 runtime / C2 nodes 不承载 feed·board·prompt / C3 五区域各恰一个生产者 case；负对照 nodes 越界必红'
        Tier = 'fast'
    }
    UiRenderEntry = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '渲染入口单源（D10）：C1 RenderOutput 构造点收敛（契约外=0）/ C2 CVS 经 RenderOutputCoordinator.BuildAsync / C3 领域禁自建 RefreshTraceId.New；负对照领域直构必红'
        Tier = 'fast'
    }
    UiRevisionCacheStyle = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = 'UI 版本键缓存（UR1–UR6）：键构造=1 / 键含 version / 使用点=1 / 物化同形 / 声明 / 负对照'
        Tier = 'fast'
    }
    UiSectionContract = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Closure'
        Mode = 'Report'
        Note = '分区渲染契约：调用点=1（enforce）/ data-text-id 单源 / parts.Add=0 / 框架零领域词；-SelfTest 负对照'
        Tier = 'fast'
    }
    UiSelectionExternalization = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '选择态外置守卫（框架级态外置）：C1 刷新协议禁 DOM 反查（PollAttrs 第三/四参 null）/ C2 采集端（capture 产出 uiState.select + [data-select-slot]）/ C3 消费端（HtmlBridgePayload.SelectionKeys + UiSelectionState）/ C4 历史归属解析禁伪造 default / C5 选中态受控于 UiSelectionStore；负对照 -NegativeControl'
        Tier = 'full'
    }
    UiSingleEntry = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Carrier = '源码静态计数（Core/Functions + Ui/Views 静态槽直取点）+ 生成目录 handler 解析'
        Domain = 'Process'
        Expect = 0
        Note = 'UI 单入口：C0 登记 / C1-C3 静态槽直取计数棘轮（只降不升）/ C4 目录 handler=LegacyRoute=0 / C5 handler 词表闭合 / C6 负对照 / C7 正对照；基线 = Baselines\Process\UiSingleEntry.psd1'
        Tier = 'fast'
    }
    UiSingleWrite = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'UI 写落地单写者（U1 白名单外 SetHtmlAsync( 调用 = 0 / U2 白名单正对照 / U3 负对照）；基线 = Baselines\Meta\UiSingleWrite.psd1'
        Tier = 'fast'
    }
    UiStatePersisted = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'SingleSource'
        Note = 'UI 状态持久化（US1–US5）：写穿=1 / 回填=1 / 声明存在 / 空因可见 / 负对照'
        Tier = 'fast'
    }
    UiTelemetryFields = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '节/拍遥测字段齐备（节行 nodes/bytes/jsMs/outcome，拍行 batchNodes/lane/queueMs/droppedSections，msgId 已注册）；判据载体 = Gate\Spec\UiTelemetryFields.gate.psd1（原基线已删，判据并入 spec）'
        Tier = 'fast'
    }
    UiTemplateSet = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Closure'
        Note = '模板集完整性（F-3/I-2）：T1 必需键齐备 / T2 覆盖键闭合 / T3 装配期合并结构 / T4 解析入口防御合并 / T5 负对照'
        Tier = 'fast'
    }
    UiTextSafe = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Boundary'
        Note = '文本安全（P4/C4）：C1 HtmlText 单源在位（非标量 ⇒ ⊘）/ C2 HtmlSectionItem 经 HtmlText / C3 Views 内禁对象字段直拼；负对照 details.Add(row.Payload) 必红'
        Tier = 'fast'
    }
    UiThreadAffinity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = 'WebView2 线程亲和（U1 续体逃逸 ConfigureAwait(false) = 0 / U2 IWebViewCore 端口守卫 ≥ 基线且带成员名 / U3 sink 先置退避后记诊断且诊断唯一入口 LogSelfDiagnostic / U4 UiThreadMarshaler 定义恰 1 / U5 正负对照 / U6 首帧退避按失败次数 + 固定 1s 字面量 = 0 / U7 失败消息带 threadId / L1-L2 活性自检）；基线 = Baselines\Meta\UiThreadAffinity.psd1'
        Tier = 'fast'
    }
    UiViewCatalog = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '视图词汇单源（D01）：C1 目录声在位 / C2 四个消费方均查表 / C3 领域禁本地 MainDialogViewType => "type" 映射；负对照旧映射必红'
        Tier = 'fast'
    }
    UiVisualAcceptance = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = 'UI 视觉验收：06/07/08 的可证伪像素判据 C1–C5'
        Tier = 'full'
    }
    UiVocabularySingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Mode = 'Report'
        Note = '表面词表单源：每组语义 enum 定义点=1 / 旧枚举名定义=0 / 互转 switch=0 / SurfaceHostFacts 无键写重载=0 / V7 退场枚举互转残余（档位 = Baselines\Ui\UiVocabularySingle.psd1）'
        Tier = 'fast'
    }
    UiWriteFidelity = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '写面保真（F-1/F-8）：G1 片段根 Bulk 透传子节点 / G2 解析实体解码 / G3 页面属性同步 / G4 往返用例 / G5 负对照'
        Tier = 'fast'
    }
    UnchangedBuildForbidden = @{
        Args = @{
            Check = $true
        }
        Domain = 'Build'
        Expect = 0
        Note = '无改动不可编译：三消费点统一调 Test-BuildScopeAdmissible（计数=3）/ 构建入口禁内联 git status / AssertCsharpBakeFresh 必带 -Assemblies 且空集不判 / 三负样本（无改动工程·他人不相关程序集·计划上下文整解 bake）判红'
        Tier = 'fast'
    }
    UnknownFailsClosed = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Consistency'
        Note = '未知项 fail-closed（I8）：未知选择桶/未知 facet 必须显式失败并带原因码；log+drop 与 FallbackText 必红；负对照必红'
        Tier = 'fast'
    }
    UnknownSingleSource = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '未知单源：呈现生产层不得自造未知占位（Frame 字形须委托 UnknownTokens.Unknown；框架缺省声明须有 tokens.unknown）'
        Tier = 'full'
    }
    UnknownVisible = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Observability'
        Form = 'Boundary'
        Note = '未知可见化守卫（禁静默出口 U）：两层词表在册（框架缺省 unknown_tokens.default.json + 产品覆盖 unknown_tokens.json + EmbeddedResource + UnknownTokens 门面 + 组合根 BindProduct 登记）∧ G2 身份维度判空隐藏（M1 后已归零）∧ G3 正/负对照；权威 = Docs\analysis\2026\11\13\2026-11-13-Agent框架上提判定\02-契约与判据层.md'
        Tier = 'fast'
    }
    UnregisteredWriteProbe = @{
        Args = @{
            Check = $true
        }
        Domain = 'Data'
        Expect = 0
        Note = '未登记写探针（R2）：表声明注册集非空 · 判定点=1 · capture=off 显式排除 · 缺口可见且不写主账（禁把未捕获当没有变更）'
        Tier = 'fast'
    }
    UsharpBaseNode = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '轮/程序基础节点载荷形态（UB1–UB5）：载体结构化载荷优先（禁 Payload=FromJson 回潮）/ MaterializeRecordAsync 存在 / Request.Payload 存在 / NodeMaterializer 跳过文本编码并透传 / 负对照必红'
        Tier = 'fast'
    }
    UsharpDocForm = @{
        Args = @{
            Check = $true
        }
        Domain = 'Usharp'
        Expect = 0
        Note = 'USharp 记录实例形态（V1/V2/V3-form + V9 依赖方向）：纯三列模板与表声明 / 零兼容残留（IndexJson·KvJsonTable·KvDocumentTable·ExtractScalar）/ 规范形单源 / 存储层零 Usharp.* 依赖；基线 = Baselines\Usharp\UsharpDocForm.psd1'
        Tier = 'full'
    }
    UsharpFirst = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '声明优先（C17）：字符串规则表 switch / 规则表字典 / 判定魔数 / 同名常量异值 均在基线棘轮内（只降不升）；负对照必红'
        Tier = 'fast'
    }
    UsharpGetParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Usharp'
        Expect = 0
        Note = 'usharp_get 集中式转换层（V4/V5/V6-form）：注册单点（UsharpDataPorts.EnsureSqlFunctions）/ 下推表达式同源（UsharpRecordPaths）/ 表达式索引落点 / 单语句 CAS；基线 = Baselines\Usharp\UsharpGetParity.psd1'
        Tier = 'full'
    }
    UsharpJoint = @{
        Args = @{
            Check = $true
        }
        Domain = 'Usharp'
        Expect = 0
        Note = 'USharp ↔ C# 交汇面聚拢：消费侧经唯一门面 UsharpDataPorts / 唯一 JSON 出口 UsharpValueJson（全限定散点=0）/ 零值模型内联构造（new Usharp* 棘轮只减不增）/ 门面四语义覆盖；扫描面 = 生产面 Projects\**\src\**（E-4 排除测试面）；基线 = Baselines\Usharp\UsharpJoint.psd1'
        Tier = 'full'
    }
    VerifyProportionality = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '验证成比例守卫 H0–H5（过程层 P4）：产品单工程改动成比例（验证/改动比 ≤ 1.5）∧ 映射落点 ∧ 不静默丢面 ∧ 未分类改动 fail-loud；基线 = Baselines\Process\VerifyProportionality.psd1'
        Tier = 'full'
    }
    VerifySingleShot = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = '验证单入口守卫（G8）：① Frame\Invoke\*.ps1 禁原生 dotnet test/build（薄转发）② 唯一验证命令接线（axioms.md 声明 VERIFY_SINGLE_ENTRY ∧ 指向已存在入口 ∧ project.md §1.10 登记）③ 正/负对照（防判据空转）④ 默认禁全量接线（Baselines\_verify-scope.psd1 FullRunRequired ∧ VerifyScope.psm1 Resolve-FullRunGrant ∧ 两执行体 [VERIFY-SCOPE-GATE] 裁决 + 负对照）；P2 唯一命令纪律；运行面由 §1.10 相位白名单 + [批次声明] 自审承担'
        Tier = 'fast'
    }
    ViewContainerOwnership = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '视图容器所有权（VSC-1）：C1 容器非空 / C2 ownerView == viewKey / C3 视图内容器键唯一 / C4 流容器≤1 / C5 框架源码零 UiRegionKind；负对照跨视图 owner 必红'
        Tier = 'fast'
    }
    ViewContract = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '视图读面契约（P1 起）：C1 ViewCompiler 定义点=1 / C2 ViewSnapshot 定义点=1 / C3 契约件齐备 / C4 View 平台层零 Agent 依赖 / C5 装配器零数据源字面量 / C6（-Stage p2）UI 不直取端口 / C8 黄金样本四态覆盖+唯一 id；双定义·using Agent.·smsg 字面量负对照必红'
        Tier = 'fast'
    }
    ViewFingerprint = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '三视图指纹两两不相交（七元组 + badge/accent）；history 禁 l0-only 截断'
        Tier = 'fast'
    }
    ViewGolden = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'Drift'
        Note = '视图黄金样本（G1–G4）：三视图各 ≥2 场景，每场景 input/expected.snapshot/expected.dom 齐备且 snapshot.view 与目录一致'
        Tier = 'fast'
    }
    ViewProgramConsistency = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Presentation'
        Form = 'Consistency'
        Note = '视图程序一致性（VSC-A1）：C1 产物在位且结构合法 / C2 产物 ≡ 声明重生成（逐键）/ C3 读取面 = 嵌入产物单源；负对照容器键篡改必红'
        Tier = 'fast'
    }
    VisualFrameSingle = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Ui'
        Expect = 0
        Family = 'Presentation'
        Form = 'SingleSource'
        Note = '3D 视觉帧单源：帧源=2 / 两投影各 1 / 发布按产物族各 1（路由 + 会话快照）/ 装配注册点=1 / 切源 Revision 走版本账（旧计数器直用=0）/ 状态串四键可见；含正负对照'
        Tier = 'fast'
    }
    VmKernelReferenceBoundary = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Family = 'Boundary'
        Form = 'Boundary'
        Note = 'VM 内核引用面（VM-P6-d）：内核热路径（队列/循环/实例/路由/换代/装载/通用换代服务）零编译依赖——禁 Roslyn（Microsoft.CodeAnalysis）/ CSharpCompilation / VmCompiler；按面分层机器判据'
        Tier = 'full'
    }
    WaitProbeEcho = @{
        Args = @{
            Check = $true
        }
        Domain = 'Process'
        Expect = 0
        Note = 'wait-until 恒真判据：期望词命中探针输入回显（从散文变成机器判据）'
        Tier = 'full'
    }
    WireFabric = @{
        Args = @{
            Check = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = '端口接盒框架（WireFabric）：C0 登记在位 / C1 依赖面仅 KeySpace+Parsing.Keys / C2 框架文件齐 / C3 测试别名在册 / C4 引用数非空正对照 / C5 第三个引用必红的负对照'
        Tier = 'fast'
    }
    Wiring = @{
        Args = @{}
        Domain = 'Node'
        Expect = 0
        Note = '接线生命周期守卫（Wiring）：声明状态 ⇔ 实现事实（D/F 存在性 + C 读面探针），declared→primary→retired（本项目口径废除 dual-read 运行期双读）；注册表单源 Baselines\Node\Wiring.psd1；正/负对照防假绿；报告模式起步（Args 空 = 不设强制；-Check 转强制）'
        Tier = 'full'
    }
    WorkDispatchSingle = @{
        Args = @{
            Check = $true
            SelfTest = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '分发单入口（C5）：work_dispatch=1 / 写 work item=1 / 绕行=0 / 幂等键=命令幂等键 / 负对照必红'
        Tier = 'fast'
    }
    WorkFlowMethodKeySemantics = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'KeySpace'
        Expect = 0
        Note = '层 4 键语义：键目录零自建 Regex/Split、Output 零 Values.First 兜底、管线零同步等待；负对照'
        Tier = 'fast'
    }
    WorkflowProjectionContract = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Declarations'
        Expect = 0
        Note = '可投影性：success=decision 无生产者；负对照样本必红（同步骤重复 outport 由 DC3 单源判定，消费早于生产由加载期 WorkflowPortContracts 单源判定）'
        Tier = 'fast'
    }
    WorkflowRegistration = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Note = '工作流登记（W1–W6）：WorkflowSpecFiles ≡ DeclaredFlowIds.Map ≡ WorkflowRegistrationCatalog.All / 流号一致 / 声明文件与 [Flow] 在位 / 未登记声明面须显式豁免 / 正负对照'
        Tier = 'fast'
    }
    WorkflowStepSingle = @{
        Args = @{
            Check = $true
            ShowDetail = $true
        }
        Domain = 'Agent'
        Expect = 0
        Note = '通用工作步骤单入口（F0）：llm_invoke 定义=1 / ChatOnce 调用=1 / 声明与生成物含 llm_invoke / 旁路 LLM=0 / 负对照必红'
        Tier = 'fast'
    }
    WorkRouteParity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Contract'
        Form = 'Consistency'
        Note = '工作路由声明/执行体对账（F8）：work.route.ushar 与 WorkRouteTable.cs 的 kind/status/verdict/flow/priority 双向一致；未命中 ⇒ block'
        Tier = 'fast'
    }
    WorkspaceCreateNodeSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '新增节点唯一入口：旧命令/动作/处理器/文案全 0；结构 handler 的 round.create 为唯一新增路径'
        Tier = 'fast'
    }
    WorkspaceEditPanelSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '编辑面是独占面板（region-edit/panel）：预览栏不再按 Face 分支承载编辑内容'
        Tier = 'fast'
    }
    WorkspaceEntityBoundary = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Workspace'
        Form = 'SingleSource'
        Note = '实体框架三模块边界（E1-E9）：Contract 类型单源 / Context 内核单源 / Ui 零内核 / 端口实现=1 / 注入点=1 / [Entity] join 引用可解析 / 卡片构造点=2（两处行来源；详情面另立判据） / 上限单源（select.cap）；-SelfTest 负对照'
        Tier = 'fast'
    }
    WorkspaceEntitySingleSource = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Workspace'
        Form = 'SingleSource'
        Note = '工作台实体声明单源（S1-S9）：slot 行白名单 / reasonLoc 受控词 / kind 与 texts 对位 / coverage 可复算 / 上限 fail-closed 且声明派生 / List+Read 自愈 / Missing 有出口 / 身份拼接=0 且 TryFormat≥1 / 层级映射单表；-SelfTest 负对照'
        Tier = 'fast'
    }
    WorkspaceFeatureWiring = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '源码面接线：文档内核单源（事实构建 → 合成 → 解析/写回），UnitReader 与 Feature 整篇合成退场'
        Tier = 'fast'
    }
    WorkspaceOccupantSingle = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '占用判定单点：Occupy(focus,face) 定义=1；渲染面不再有 SurfaceVisible 调用与焦点布尔'
        Tier = 'fast'
    }
    WorkspacePartition = @{
        Args = @{
            Check = $true
            SelfTest = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Declaration'
        Form = 'Closure'
        Mode = 'Report'
        Note = '工作台两部分声明（G1-a..d）：字段齐备 / kind 不变量 / source 唯一 / region+placement 值域；-SelfTest 负对照'
        Tier = 'fast'
    }
    WorkspaceRegionRole = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '承载形态词表补 panel：声明/枚举/基线/解析四处同源（Edit 区域 = 独占面板）'
        Tier = 'fast'
    }
    WorkspaceRenderPurity = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '渲染纯度：渲染目录不写页状态（page.* 赋值=0）；编辑态只读草稿槽（正对照）'
        Tier = 'fast'
    }
    WriteBudgetNodes = @{
        Args = @{
            Check = $true
        }
        Domain = 'Meta'
        Expect = 0
        Note = '预算主维度 = 节点数（选项 / 策略 / 写入口三处闭合）；判据载体 = Gate\Spec\WriteBudgetNodes.gate.psd1（原基线已删，判据并入 spec）'
        Tier = 'fast'
    }
    WriteCapabilitySinglePredicate = @{
        Args = @{
            Check = $true
        }
        Domain = 'Agent'
        Expect = 0
        Family = 'Runtime'
        Form = 'SingleSource'
        Note = '域写能力单谓词（B3/SCT-01）：AgentWriteSources.Capability 定义 = 1，旧三处判定引用 = 0；正/负对照'
        Tier = 'fast'
    }
    WriteSurface = @{
        Args = @{
            Check = $true
            NegativeControl = $true
        }
        Domain = 'Node'
        Expect = 0
        Note = '关系写面清单（RF6 判红态）：C1 清单↔声明 / C2 状态谎报（migrated 仍直写；数据流残留须与 C4 白名单双向一致）/ C3 pending 棘轮（当前=0）/ C4 写入口唯一 / C5 负对照'
        Tier = 'fast'
    }
}
