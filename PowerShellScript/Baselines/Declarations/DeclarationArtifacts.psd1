@{
    # ===== DeclarationArtifactsDrift 门禁基线（单源；守卫 = Gate\Declarations\Check-DeclarationArtifactsDrift.ps1）=====
    # 更新纪律：人工改本表；提交须附 git show 差异片段 + 复核人（ANTI-GOLDEN-STAMP）。
    Schema = 'gate-baseline-v1'
    Gate   = 'DeclarationArtifactsDrift'

    MinArtifacts = @{ Value = 16; Origin = 'Derived'; DueWhen = '' }

    # A6 产物新鲜度（声明源指纹）：当前冻结 manifest 的 fingerprint 与重算不一致 —— 已登记债务。
    # 销账条件：canonical 重新生成（invoke-buildeffective / Build-Effective）后把本项改为 Derived 并更新指纹。
    Freshness = @{
        RegisteredFingerprint = '70eedada6a076b8c91a04540b66d83a2c42f9dee3a250c9a5135a1bcee3a0d76'
        Origin = 'Debt'
        DueWhen = 'B4：canonical 重生成后把本项改为 Derived 并更新为实测指纹'
    }

    # 2026-12-09 实测 SHA256（生成物 = 编译结果，手改即漂移）
    Artifacts = @(
        @{ Path = 'Projects/Plug/Agent/src/Agent.Core/Runtime/Declared/declared-manifest.json'; Sha256 = 'AA1968C3B117E3CB87D230B58BD14296327ACDF1F38208BCB19E4832F24BE9BC'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/src/Agent.Core/Runtime/Declared/declared-manifest.json.gz'; Sha256 = '3BB7F9A0BCD27FC2A3AF84EFEA28230125650F3E7548D27D214046DCBD61BD38'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/src/Agent.Core/Runtime/Declared/round-spec.generated.json'; Sha256 = '1440BD576E6F6BB7A864A4F20D4E67251FF81524F49841AFAF669A3778B02201'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/src/Agent.Core/Runtime/Declared/reference-schema.generated.json'; Sha256 = 'E96FCDF5803363E67B0F1C2E031FED4818E730E0526B31A3D851C7BFC951AD39'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/src/Agent.Core/Runtime/Declared/feature.generated.json'; Sha256 = '05C8E825B4DB3165553A437CB4ED8325199EF87832220DDEE205E780B647B3FE'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/src/Agent.Core/Runtime/Declared/workspace-parts.generated.json'; Sha256 = '9DCD9669E004380E37FA21B5299BC38D394FD30DDA6843C640DB076932EE04F7'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/src/Agent.Core/Runtime/Declared/workspace-texts.generated.json'; Sha256 = 'A39BF98E4C617C6F44CBF3441060B0B0441BB695B33B3D64B8A990C0188404B7'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/Config/generated/agent-types.generated.json'; Sha256 = '0F8BE59D61C90E3E48BD9EE8FD1DAB8F17152BD7C4865AF3A119B996F1139355'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/Config/generated/context-interpretation.generated.json'; Sha256 = '04594BDF4B31721528C46BA0619CFD895DE53BE74A1284A894AA4E369402DCDE'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/Config/generated/logical-refs.generated.json'; Sha256 = '9D479B1DC076A93DABACB096B1F64ADE56572727921B5C150E41A43E9F365156'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/Config/gather/gather-views.generated.json'; Sha256 = '0DF896CC056979A07F82D6280E4A53C3264F8E257F5A09DF5F0A324D1D06279B'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/Config/ui/ui.generated.json'; Sha256 = '521050D2C91313BE5A3BC3E3A390B460E11B1818D7BDB3C116AF9DC4181C181B'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/Config/ui/surface-map.generated.json'; Sha256 = '1F81FC0657DB1C234C3763CA37DF0AA9D0BA92E2ED5E3CD85D40452220B94B35'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/Config/ui/ui-declaration.generated.json'; Sha256 = '3604D077298F669F08BE7C6E5875FBC4C5ED0CE1AD1EFE535E66114CC8DA005C'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/Config/commands/ui-commands.generated.json'; Sha256 = '9E2107396DC8DCE6A014A5684B676C227AD738441165C997CCD0815E9E741FB8'; Origin = 'Derived'; DueWhen = '' }
        @{ Path = 'Projects/Plug/Agent/Config/keyspaces/agent.keyspace.generated.json'; Sha256 = '9D9DDD38218BFA9F2D402DC09D6FE52E8776A12143F279CC9E06704073BFCB7D'; Origin = 'Derived'; DueWhen = '' }
    )
}
