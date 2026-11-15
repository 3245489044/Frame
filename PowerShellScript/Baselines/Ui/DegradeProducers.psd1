@{
    # D0 冻结登记（方案 11 §2/§5）：判据载体 = 「运行期能独立产出『换来源继续出像素』结论」的代码点。
    # 行号 = 2026-11-16 实测；D4 删完后 TargetState 达成，Emitters 计数由 NoRuntimeFallback 门棘轮只降。
    # 权威: axioms Strategy.SingleImplementation / Strategy.RedundancyElimination / AX.BlastRadiusNonExemption
    Schema = 'gate-baseline-v1'
    Gate   = 'NoRuntimeFallback'
    Producers = @(
        @{
            Value = @{
                Id      = 'G1'
                Title   = '材质回退阶梯（主材质降级 => 用 fallback 重建层栈）'
                Cites   = @(
                    'Frame/CsharpPrj/Modules/Frameworks/CapabilityResolution/LayeredResolver.cs:88-106',
                    'Frame/CsharpPrj/Modules/Frameworks/CapabilityResolution/LayeredResolver.cs:137-160'
                )
                Emitters = @('fallbackResolution', 'material-degraded', 'SurfaceFallbackStep')
                TargetState = 'Resolve/ResolveGraded 均不换栈；fallback 仅在 bake 展开为声明别名；运行期 material-degraded 发射=0'
                Batch   = 'D4'
            }
            Origin  = 'Derived'
            DueWhen = ''
        }
        @{
            Value = @{
                Id      = 'G2'
                Title   = '槽位回落（目标槽解析不到 => row_surface => panel_surface => 属性面）'
                Cites   = @(
                    'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Appearance/SkinAppearanceInstaller.cs:200-211',
                    'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Materials/SurfacePropertyMaterialPolicy.cs:81-97'
                )
                Emitters = @('SelectGlobal(', 'ResolveProfileSlot(RowSurface', 'LegacyFallbackOverride')
                TargetState = '矩阵 MaterialSlot 唯一；SelectGlobal 运行期调用点=0；LegacyFallbackOverride 删除'
                Batch   = 'D4'
            }
            Origin  = 'Derived'
            DueWhen = ''
        }
        @{
            Value = @{
                Id      = 'G3'
                Title   = '目录回落（族槽找不到 => 全局 => null）'
                Cites   = @(
                    'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Materials/SurfaceMaterialResolver.cs:135-141',
                    'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Skin/SkinDecorator.Material.cs:121-133'
                )
                Emitters = @('SurfaceMaterialSource.Global', 'SurfaceMaterialCatalog.Global', 'GlobalProperty')
                TargetState = '缺键 = 启动 fail-fast；运行期 Global 读取点=0；miss 只落矩阵 Platform/None'
                Batch   = 'D3'
            }
            Origin  = 'Derived'
            DueWhen = ''
        }
        @{
            Value = @{
                Id      = 'G4'
                Title   = 'Enabled 闸（目录未发布 => 全体 Detach）'
                Cites   = @(
                    'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Skin/SkinDecorator.Attach.cs:55',
                    'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Skin/SkinDecorator.Attach.cs:68-72',
                    'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Appearance/SkinAppearanceInstaller.cs:276-279',
                    'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Appearance/SkinAppearanceInstaller.cs:296'
                )
                Emitters = @('!Enabled => Detach', 'HasPublishedSurfaces', 'OwnerDrawEnabled')
                TargetState = 'Enabled 写入点=1（装配根）；Attach/NeedsAttach 读点=0；装配末尾 AssertCatalogComplete 一次断言'
                Batch   = 'D3'
            }
            Origin  = 'Derived'
            DueWhen = ''
        }
        @{
            Value = @{
                Id      = 'G5'
                Title   = '帧链无面（缺卡面 => 不画；自绘叶子退整窗合成切片 + 三级底色回落）'
                Cites   = @(
                    'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Skin/SurfaceLeafFace.cs:72-75',
                    'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Skin/SurfaceLeafFace.cs:196-215',
                    'Frame/CsharpPrj/Share/Frameworks/SurfacePaint/Hosting/SurfacePaintSession.cs:194-250'
                )
                Emitters = @('TryCropComposite', '_compositeFallback', 'ApplyBackColor')
                TargetState = 'TryCropComposite 生产调用点=0；改为拒绝落笔+占位+leaf-face-missing 计数（CompositeFallbackCount 语义=拒绝次数）'
                Batch   = 'D4'
            }
            Origin  = 'Derived'
            DueWhen = ''
        }
        @{
            Value = @{
                Id      = 'G6'
                Title   = '属性通道（无可承载底色 => false；描边不可表达 => 只记日志）'
                Cites   = @(
                    'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Skin/WinFormsPropertyProjector.cs:44-52',
                    'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Skin/WinFormsPropertyProjector.cs:57-61',
                    'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Skin/WinFormsPropertyProjector.cs:216-228'
                )
                Emitters = @('no-material', 'owner-', 'no-opaque-base', 'SkinDecorator_property_stroke_unavailable')
                TargetState = 'LogUnavailable 删除；描边不可表达 => 矩阵 EdgeOwner=None 声明结论；property_stroke_unavailable=0'
                Batch   = 'D2'
            }
            Origin  = 'Derived'
            DueWhen = ''
        }
        @{
            Value = @{
                Id      = 'G7'
                Title   = '声明式 UI 双写（声明一套色，属性通道换肤再写一套）'
                Cites   = @(
                    'Frame/CsharpPrj/Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Skin/WinFormsPropertyProjector.cs:70-82',
                    'Projects/Information/DrivenConfig/Templates/styles.json:5-11',
                    'Projects/Information/DrivenConfig/Templates/composites.json:138-152'
                )
                Emitters = @('control.BackColor =', 'control.ForeColor =')
                TargetState = '属性通道只写声明未赋值属性；主按钮像素 = 声明色 #2563EB；标签周围无可见矩形边界'
                Batch   = 'D4'
            }
            Origin  = 'Derived'
            DueWhen = ''
        }
    )
}

