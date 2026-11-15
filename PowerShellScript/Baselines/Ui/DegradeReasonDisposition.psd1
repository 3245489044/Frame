@{
    # D0 冻结：67 个受控码 → 处置类（方案 11 §3）。码集权威 = registry 的 requiredKeys（expectedMinimum=67）。
    # 完成判据：A 类运行期发射=0；B 类矩阵单值；C 类保留码且计数可观测（无换源分支）；D 类码与分支删除；E 类稳态=0。
    # 权威: axioms AX.NoSilentOutlet / SEP.JudgmentCarrierStructural；码单源 = SurfacePaint.Contracts.SurfaceReasonCode
    Schema   = 'gate-baseline-v1'
    Gate     = 'DegradeReasonReachability'
    Registry = 'Environment/CentralTest/Tools/Gate/Registry/surface.degrade-reasons.registry.json'
    Classes  = @(
        @{ Value = @{ Id = 'A'; Name = '声明期可判'; Batch = 'D1'; Done = 'bake 退出码≠0 且无产物；运行期发射=0' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Id = 'B'; Name = '能力归属'; Batch = 'D2'; Done = '矩阵 RenderOwner/EdgeOwner 单值；运行期无「试着画→失败→记账」' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Id = 'C'; Name = '端口/数据缺失'; Batch = 'D4'; Done = '保留码，语义=本拍无产出；有占位+计数；无换源分支' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Id = 'D'; Name = '兜底阶梯'; Batch = 'D4'; Done = '运行期无 fallback 调用点；码删除或转 A 类在 bake 判红' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Id = 'E'; Name = '兜底出口'; Batch = 'D5'; Done = '稳态 unspecified 计数=0' }; Origin = 'Derived'; DueWhen = '' }
    )
    Codes    = @(
        @{ Value = @{ Code = 'port-missing'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'port-not-ready'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'port-call-exception'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'port-empty'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'response-parse-error'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'item-overflow'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'no-pixels'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'pixels-unreadable'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'engine-frame-missing'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'backdrop-unavailable'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'backdrop-pending'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'backdrop-not-requested'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'surface-frame-view-unavailable'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'surface-refresh-failed'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'decor-undeclared'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'backend-missing'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'shadow-degraded'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'page-field-unavailable'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'compose-skipped'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'card-face-fallback'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'card-face-short-circuit'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'card-face-missing'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'layered-backdrop-absent'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'layered-backdrop-hole'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'layered-backdrop-degraded'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'layered-backdrop-exception'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'glass-unsupported'; Class = 'B' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'glass-undeclared'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'glass-look-undeclared'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'tier-unavailable'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'tier-clamped'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'blur-clamped'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'composition-missing'; Class = 'B' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'light-stale'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'light-source-failed'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'light-unavailable'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'stage-orphan'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'layer-unknown'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'unsupported'; Class = 'B' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'emulated'; Class = 'B' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'material-degraded'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'carrier-undeclared'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'value-out-of-domain'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'program-unavailable'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'backdrop-scope-self-feedback'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'backdrop-scope-undeclared'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'backdrop-scope-unenumerable'; Class = 'B' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'carrier-visual-divergence'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'inherited-face-under-volume'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'volume-frame-source-missing'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'contract-slot-not-glass'; Class = 'B' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'glass-emulated'; Class = 'B' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'carrier-unmet'; Class = 'B' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'glass-optics-degraded'; Class = 'D' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'contract-backdrop-structural-exception'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'contract-declared-not-delivered'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'contract-consumed-not-declared'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'property-contract-missing'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'declaration'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'family-unregistered'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'slot-unclaimed'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'face-unsupported'; Class = 'B' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'base-not-bitmap'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'material-missing'; Class = 'A' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'frame-edge'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'cpu-render-failed'; Class = 'C' }; Origin = 'Derived'; DueWhen = '' }
        @{ Value = @{ Code = 'unspecified'; Class = 'E' }; Origin = 'Derived'; DueWhen = '' }
    )
}

