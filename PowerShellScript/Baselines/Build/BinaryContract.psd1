@{
    # ===== BinaryContract 门禁基线（单源；守卫 = Projects\BuildFramework\Gates\Check-BinaryContract.ps1）=====
    # 事实行 = @{ Value; Origin; DueWhen }（GateBaselines U9/U11）；消费端一律读 .Value。
    Schema = 'gate-baseline-v1'
    Gate   = 'BinaryContract'

    # 面 = 探针目录**有序**集合（顺序 = 运行期探针顺序：宿主权威目录在前，扩展目录在后）。
    # 同名程序集重复 ⇒ 先到者胜（与运行期探针同构）；内容不一致者按 P3 单列（偏斜面）。
    # {conf} = -Configuration 代入值。
    Faces = @{
        Value   = @{
            # 全产品并集面（构建门禁用）：跨产品历史债务会在此可见（FrozenDrift 冻结）。
            dev = @(
                @{ Id = 'frame'; Dir = 'Frame\CsharpPrj\BuildOutput\{conf}'; Required = $true }
                @{ Id = 'agent'; Dir = 'Projects\Plug\Agent\BuildOutput\{conf}'; Required = $false }
                @{ Id = 'engine'; Dir = 'Projects\Plug\Engine\BuildOutput\{conf}'; Required = $false }
                @{ Id = 'produce'; Dir = 'Projects\Plug\Produce\BuildOutput\{conf}'; Required = $false }
                @{ Id = 'filedriven'; Dir = 'Projects\FileDriven\BuildOutput\{conf}'; Required = $false }
                @{ Id = 'prjbridge'; Dir = 'Projects\PrjBridge\bin\{conf}\net10.0-windows'; Required = $false }
            )
            # 单机装载面（启动前置用；FaceId = 启动契约 Product）：宿主目录在前，共享/扩展目录在后。
            # FileDriven 进程不装载 Engine/Produce ⇒ 不得用并集面判本机可启动性。
            filedriven = @(
                @{ Id = 'filedriven'; Dir = 'Projects\FileDriven\BuildOutput\{conf}'; Required = $true }
                @{ Id = 'frame'; Dir = 'Frame\CsharpPrj\BuildOutput\{conf}'; Required = $true }
                @{ Id = 'agent'; Dir = 'Projects\Plug\Agent\BuildOutput\{conf}'; Required = $false }
            )
        }
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 共享面程序集（P3 内容级单副本的判据面；名字级白名单 → 内容指纹）。
    SharedSurfaceGlobs = @{
        Value   = @('FrontEndDriven', 'Plate*', 'Share*', 'Strategy*', 'Modules*', 'Route', 'PluginHost', 'FileDriven*', 'AgentHostContract', 'PrjBridge', 'UiBackend*', 'TConfig', 'BasicMethod')
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 正对照下限（面内引用数）：低于下限 ⇒ 判据无标的（假绿）。
    MinReferences = @{ Value = 200; Origin = 'Derived'; DueWhen = '' }

    # 已冻结漂移（存量债务）：构建门禁只对「不在本表」的新漂移判红；本表命中项仅可见化。
    # 冻结身份 = Consumer 程序集名 + Kind + Ref + Target 程序集名；Source 记录来源（禁无源冻结）。
    # 清债要求：修复后从本表删除（未命中项由门禁 WARN 提示）。
    FrozenDrift = @{
        Value   = @(
            # ---- 类型级（13）：Produce Share.SurfaceModel(2026-11-08) vs Frame Share.Conversation / Plate.Surface ----
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedSurface'; Target = 'Share.Conversation'; Source = 'Produce Share.SurfaceModel 2026-11-08 旧产物 vs Frame 新 Share.Conversation（跨产品并集面历史债；单机面 OutOfScope）' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceContainerSpec'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceMappingSpec'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceLayerSpec'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceMaterialSpec'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProfileSpec'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceCarrierSpec'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'UiBackend.GlassTier'; Target = 'Plate.Surface'; Source = 'Produce Share.SurfaceModel 2026-11-08 旧产物 vs Frame 新 Plate.Surface（同族历史债）' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceIssue'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedContainer'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedMaterial'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Type'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceResolver'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }

            # ---- 成员级（2）：2026-11-30 半代产物（重建后应消失，届时由 FROZEN-STALE 提示删除） ----
            @{ Consumer = 'Agent.Modules.Framework'; Kind = 'Method'; Ref = 'Agent.Contract.NodeDomain.RoundNodeQueryResult::Bound(params=1,static=True)'; Target = 'Agent.Contract'; Source = '2026-11-30 21:44 半代：旧 Agent.Modules vs 新 Agent.Contract（重建后消失）' }
            @{ Consumer = 'Agent.Orchestration'; Kind = 'Method'; Ref = 'Agent.Contract.NodeDomain.RoundNodeSettlementInput::.ctor(params=10,static=False)'; Target = 'Agent.Contract'; Source = '2026-11-30 21:44 半代：旧 Agent.Orchestration vs 新 Agent.Contract（重建后消失）' }

            # ---- 成员级（27）：Produce Share.SurfaceModel(2026-11-08) vs Frame Share.Conversation / Plate.Surface ----
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::Parse(params=1,static=True)'; Target = 'Share.Conversation'; Source = 'Produce 旧产物 vs Frame 新 Share.Conversation（历史债）' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_IsDeclared(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_Fingerprint(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_Views(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_Containers(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_Mappings(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_Layers(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_Materials(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_Profiles(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_Carriers(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::get_ActiveProfile(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::EffectiveProfile(params=1,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceCarrierSpec::get_Caps(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Field'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceProgramDeclaration::Empty|F'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'UiBackend.SurfaceGlassSpec::Clamp(params=4,static=True)'; Target = 'Plate.Surface'; Source = 'Produce 旧产物 vs Frame 新 Plate.Surface（同族历史债）' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceMappingSpec::Carrier(params=1,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceMappingSpec::get_Id(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceResolver::Resolve(params=6,static=True)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedSurface::get_Issues(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceIssue::get_Code(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.SurfaceIssue::get_Detail(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedSurface::get_Containers(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedContainer::get_Issues(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedContainer::get_Id(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedContainer::get_Materials(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedMaterial::get_Issues(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
            @{ Consumer = 'Share.SurfaceModel'; Kind = 'Method'; Ref = 'Share.Conversation.Rendering.Surface.ResolvedMaterial::get_Slot(params=0,static=False)'; Target = 'Share.Conversation'; Source = '同上：Produce 旧产物 vs Frame 新 Share.Conversation' }
        )
        Origin  = 'Debt'
        DueWhen = '存量契约债清理后逐条删除；新增条目必须写 Source'
    }

    # 成员级正对照下限（面内 MemberRef 数）：BC-2 判据无标的 ⇒ 假绿。
    MinMemberReferences = @{ Value = 400; Origin = 'Derived'; DueWhen = '' }

    # 成员级判据域（目标程序集名 glob）：本仓产物族。
    # 第三方包（NuGet）版本偏斜不在契约判定域内（包管理器职责，且 MemberRef 惰性解析、未执行路径不崩）。
    MemberContractGlobs = @{
        Value   = @('Agent*', 'BasicMethod*', 'FileDriven*', 'FrontEndDriven*', 'BackEndDriven*', 'Plate*', 'PrjBridge*', 'PluginHost*', 'Route*', 'Modules*', 'UiBackend*', 'Vm*', 'TConfig*', 'Strategy*', 'Share*', 'Engine*', 'Produce*', 'Frame*', 'Launcher*')
        Origin  = 'Derived'
        DueWhen = ''
    }

    # P3 是否阻断（false = 仅可见化报告；true = 阻断）。启用前置 = 偏斜面处置完毕。
    EnforceSharedSurface = @{ Value = $false; Origin = 'Verdict'; DueWhen = 'BC-3：偏斜面（如 Engine 9/28 副本）处置后置 true' }

    # P2 依赖指纹是否阻断（旁车 <asm>.contract.json 由 BC-2 的 BinaryContractStamp.targets 生成）。
    # 归责分工（2026-11-30）：P2 回答「该不该重编」，该问题由 provenance 链（Sync-ConsumedProvenance →
    # Get-BuildScopeIdentityClosure → 批次末判定）独占；本门禁只回答「启动后会不会崩」（P1/P1m）。
    # 保留 P2 输出（可见化），但不再在契约门禁判红——否则同一事实两处裁决，且指纹随每次 Frame 重建必然滚动。
    EnforceDependencyFingerprint = @{ Value = $false; Origin = 'Verdict'; DueWhen = 'P2 归属 provenance 后可再评估；当前仅可见化，不阻断' }
}
