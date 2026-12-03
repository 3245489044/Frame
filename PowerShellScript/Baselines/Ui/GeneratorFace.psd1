@{
    # ===== 生成器面单源（Schema: generator-face-v1）=====
    # 语义：配置生成用到的生成器 = 工程 / 源根 / 二进制 / deps 闭包。
    #   消费方（配置生成脚本、门禁）禁止再手写二进制或工程清单；
    #   闭包由 *.deps.json 的 runtime 段派生，白名单为封闭枚举 + 理由（只降不升）。
    Schema = 'generator-face-v1'

    Generators = @(
        @{
            Id               = 'card-declaration'
            Project          = 'Projects\Card\Card.Declaration\Card.Declaration.csproj'
            SourceRoots      = @(
                'Projects\Card\Card.Declaration'
                'Projects\Card\Card.Visual'
                'Projects\Card\Card.Contract'
                'Projects\Card\Card.Declaration.Compiler'
            )
            BinaryTemplate   = 'Projects\Card\BuildOutput\Declaration\{configuration}\Card.Declaration.dll'
            DepsJsonTemplate = 'Projects\Card\BuildOutput\Declaration\{configuration}\Card.Declaration.deps.json'
            ConfigFollow     = $true
        }
        @{
            Id               = 'usharp-bundle'
            Project          = 'Frame\Usharp\src\Usharp.Bundle\Usharp.Bundle.csproj'
            SourceRoots      = @('Frame\Usharp\src')
            BinaryTemplate   = 'Frame\Usharp\BuildOutput\Debug\Usharp.Bundle.dll'
            DepsJsonTemplate = 'Frame\Usharp\BuildOutput\Debug\Usharp.Bundle.deps.json'
            ConfigFollow     = $false
        }
    )

    # 生成逻辑脚本（非二进制）：改动同样必须让配置判陈旧。
    GeneratorScripts = @(
        'Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1'
        'Frame\PowerShellScript\Share\Ui\Generate-UiBundle.ps1'
        'Frame\PowerShellScript\Share\Ui\UiBundleCompiler.psm1'
        'Frame\PowerShellScript\Baselines\Ui\GeneratorFace.psm1'
    )

    # deps 闭包白名单：Pattern 命中的程序集名不进入生成器面摘要。
    # 口径：① 只排除「不在生成器输出目录」的引用程序集；
    #      ② 排除由 Engine 侧构建产出、并被 Card.Declaration 重新链接的二进制 ——
    #         它们会在「配置生成之后」的构建相位被替换，纳入会让构建后断言看到构建期刚换的副本（自激陈旧）；
    #         其变更由 Card.Declaration 重建 + 生成前自举覆盖。
    ClosureExcludes = @(
        @{ Pattern = '^System\..*';         Reason = 'BCL/运行时程序集，不在生成器输出目录' }
        @{ Pattern = '^Microsoft\..*';      Reason = 'SDK/运行时程序集，不在生成器输出目录' }
        @{ Pattern = '^netstandard$';       Reason = '引用程序集（ref only），不在生成器输出目录' }
        @{ Pattern = '^Modules\.Hardware$'; Reason = 'Engine 产出并经生成器重新链接；构建相位替换 ⇒ 自激陈旧' }
        @{ Pattern = '^EngineVoxelDecl.*';  Reason = 'Engine 产出的体素声明二进制；同上' }
    )
}
