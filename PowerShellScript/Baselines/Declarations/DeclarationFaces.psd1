@{
    # ===== 声明面注册表（Schema: declaration-faces-v1）=====
    # 职责：把「哪些字段参与指纹 / 值放哪里 / 算法叫什么 / 谁实现」变成数据（DF1/DF3/DF6）。
    # 消费方：Frame/PowerShellScript/Share/Ui/UiBundleCompiler.psm1（唯一 PS 实现）、
    #         Share.IdentityFramework.DeclarationFacePurity（C# 契约，角色由调用方注入）。
    # 纪律：新增 face / 新增 algorithmId 只改本文件一处；实现与声明同名（不一致 ⇒ 门禁红）。
    Schema = 'declaration-faces-v1'

    # ── 算法注册（DF6）：id → 编码口径 + 实现点 + 向量覆盖 ────────────────────
    Algorithms = @{
        'decl-face.path-sha256.v1' = @{
            Carrier         = 'SHA256(join("\n", sortOrdinal(entry|digest, (path|digest)*)))'
            Implementations = @(
                'Frame/PowerShellScript/Share/Ui/UiBundleCompiler.psm1::Get-UiFingerprintFromPairs'
                'Frame/CsharpPrj/Share/Foundations/IdentityFramework/DeclarationFaceRules.cs::DeclarationFaceCompose.PathSha256'
            )
            VectorCoverage  = 'covered'
        }
        'decl-face.path-text.v1'   = @{
            Carrier         = 'SHA256(concat(sortOrdinal((path|text + "\n")*)))'
            Implementations = @(
                'Frame/Usharp/src/Usharp.Semantics/Compilation/DeclarationArtifactFingerprint.cs::Of'
                'Frame/CsharpPrj/Share/Foundations/IdentityFramework/DeclarationFaceRules.cs::DeclarationFaceCompose.PathText'
            )
            VectorCoverage  = 'covered'
        }
        'decl-face.surface-provenance.v1' = @{
            Carrier         = 'SHA256(provenance.sources(path|sha256))（Card 生成器单点）'
            Implementations = @(
                'Projects/Card/Card.Declaration（surface 目标 provenance）'
            )
            VectorCoverage  = 'deferred'
        }
        'decl-face.selection.v1' = @{
            Carrier         = 'SHA256("surface-v1|profile|declarationFingerprint")[..16]（选择快照，非声明）'
            Implementations = @(
                'Projects/FileDriven/FileDriven.Execution/Settings/UiLayoutStateStore.cs::ComputeSurfaceSelectionFingerprint'
            )
            VectorCoverage  = 'deferred'
        }
    }

    # ── 角色受控词（DF2）：声明角色参与指纹；运行角色永不参与 ──────────────────
    Roles = @{
        Declaration = @(
            'materials', 'profiles', 'carriers', 'carrier', 'tokens', 'settings'
            'views', 'containers', 'regions', 'text', 'layout', 'templates'
            'stateRules', 'emptyReasons', 'diagnostics', 'slots', 'skin', 'part'
        )
        Runtime     = @('userState', 'telemetry', 'session')
        # 可见化债务：'carrier' 是 ui.entry.ushar 的历史单数写法，与 'carriers' 同义；
        # 归一为 'carriers' 后删除本键（禁静默并存：本条目存在即为待销账项）。
        LegacyAliases = @{ 'carrier' = 'carriers' }
    }

    # ── 声明面实例（DF1/DF3）：每个 face 一个算法 id + 落点 ────────────────────
    Faces = @{
        'ui.bundle' = @{
            AlgorithmId      = 'decl-face.path-sha256.v1'
            Entry            = 'Config/ui/ui.entry.ushar'
            Implementation   = 'Frame/PowerShellScript/Share/Ui/UiBundleCompiler.psm1::Get-UiBundleFingerprint'
            Product          = 'Config/ui/dist/ui.generated.json'
            ExpectedConfig   = 'Data/UI/ui.bundle.fingerprint.json'
            PurityPolicy     = 'runtime-roles-excluded + data-root-forbidden'
        }
        'agent.declared' = @{
            AlgorithmId      = 'decl-face.path-text.v1'
            Entry            = 'Projects/Plug/Agent/Config/keyspaces'
            Implementation   = 'Frame/Usharp/src/Usharp.Semantics/Compilation/DeclarationArtifactFingerprint.cs::Of'
            Product          = 'declared-manifest.json'
            ExpectedConfig   = ''
            PurityPolicy     = 'source-set-review'
        }
        'card.surface' = @{
            AlgorithmId      = 'decl-face.surface-provenance.v1'
            Entry            = 'Config/ui/appearance.ushar'
            Implementation   = 'Projects/Card/Card.Declaration（surface 目标 provenance）'
            Product          = 'Config/ui/surface.generated.json'
            ExpectedConfig   = ''
            PurityPolicy     = 'source-set-review'
        }
        'surface.selection' = @{
            AlgorithmId      = 'decl-face.selection.v1'
            Entry            = 'Data/UI/ui-layout-state.json'
            Implementation   = 'Projects/FileDriven/FileDriven.Execution/Settings/UiLayoutStateStore.cs::ComputeSurfaceSelectionFingerprint'
            Product          = 'Data/UI/ui-layout-state.json'
            ExpectedConfig   = ''
            PurityPolicy     = 'not-a-declaration-face'
        }
    }
}
