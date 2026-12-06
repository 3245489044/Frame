@{
    # ===== NoFullRepoScan 门禁债务基线（F0；只降不升，F5 判终态）=====
    # 计数口径：对文件原始文本计算下列正则的全部匹配数。
    #   Get-ChildItem\s+[^\r\n]*-Recurse|EnumerateFiles\(|SearchOption\.AllDirectories|GetDirectories\(
    # 扫描面：Projects\BuildFramework、Share\BuildGeneration、Share\AssemblyClosure。
    # 唯一文件级豁免：Projects\BuildFramework\BuildFact\Rebuild-BuildFactStore.ps1（必须授权并写 audit）。
    Schema = 'gate-baseline-v1'
    Gate   = 'NoFullRepoScan'

    Total = @{
        Value   = 50
        Origin  = 'Debt'
        DueWhen = 'F5 验收时实际总命中为 0（受控 bootstrap 白名单除外）；剩余冷路径须逐项经裁决转为显式豁免并同步本基线。'
    }

    Files = @(
        @{
            Path    = 'Frame/PowerShellScript/Share/BuildGeneration/Generation/Fingerprint.psm1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'Frame.BuildGeneration.Generation'
            FlipBy  = 'F3c'
            DueWhen = 'prove/consumed 消费方迁移后该文件计数下调并复测；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Frame/PowerShellScript/Share/BuildGeneration/Generation/Judge.psm1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'Frame.BuildGeneration.Generation'
            FlipBy  = 'F3c'
            DueWhen = '产物对账改读 product-index 后该文件计数下调并复测；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Bake/Check-BakeFramework.ps1'
            Value   = 7
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Bake'
            FlipBy  = 'F3c'
            DueWhen = '烘焙检查改读索引与声明图后该文件计数逐批下调并复测；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Bake/Migrate-ConsumedProvenance.ps1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Bake'
            FlipBy  = 'F3c'
            DueWhen = 'consumed 迁移转为受控维护入口后该文件计数下调并复测；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Distribution/Modules/DistributionCommon.psm1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Distribution'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若保留为受控冷路径，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Distribution/Modules/DistributionManifest.psm1'
            Value   = 4
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Distribution'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若保留为受控冷路径，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Distribution/Modules/DistributionPublish.psm1'
            Value   = 7
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Distribution'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若保留为受控冷路径，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Distribution/Modules/DistributionState.psm1'
            Value   = 2
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Distribution'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若保留为受控冷路径，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Entry/Build-Product.ps1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Entry'
            FlipBy  = 'F3c'
            DueWhen = '产品入口完成产物索引编排迁移后该文件计数下调并复测；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Entry/Check-EnginePerf.ps1'
            Value   = 3
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Entry.Diagnostics'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若保留为受控诊断路径，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Entry/Check-Tests.ps1'
            Value   = 3
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Entry.Diagnostics'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若保留为受控诊断路径，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Foundation/BuildIdentity.psm1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Foundation'
            FlipBy  = 'F3a/F3b'
            DueWhen = '身份文件改由 BuildFact 索引/图查询后该文件计数下调并复测；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Foundation/GateFacts.psm1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Foundation.Gates'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若通用门禁确需保留受控枚举，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Foundation/GateSpec.psm1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Foundation.Gates'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若通用门禁确需保留受控枚举，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Gates/Check-BuildFrameworkModules.ps1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Gates'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若保留为受控门禁维护路径，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Gates/Check-BuildLedgerIncremental.ps1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Gates'
            FlipBy  = 'F5'
            DueWhen = '账本检查改读 BuildFact 记录索引后计数下调；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Gates/Check-BuildPlanSingleActive.ps1'
            Value   = 2
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Gates'
            FlipBy  = 'F5'
            DueWhen = '改为固定计划目录直读后计数下调；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Gates/Check-BuildReceiptSchema.ps1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Gates'
            FlipBy  = 'F5'
            DueWhen = '回执解析统一经 Read-BuildRecord 后计数下调；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Gates/Check-ConsumedClosure.ps1'
            Value   = 4
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Gates'
            FlipBy  = 'F3a/F3b'
            DueWhen = 'consumed 闭包反查改经 GraphStore 后该文件计数逐批下调并复测；F5 归零，或凭裁决登记显式豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Gates/Check-DistributionIncrement.ps1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Gates'
            FlipBy  = 'F5'
            DueWhen = 'F5 棘轮核减至该文件计数 0；若保留为受控分发门禁路径，须经裁决登记显式豁免后销账。'
        }
        @{
            Path    = 'Projects/BuildFramework/Mapping/BuildScope.psm1'
            Value   = 2
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Mapping'
            FlipBy  = 'F3a/F3b'
            DueWhen = 'consumed 与工程发现改走图/ProjectMap 后该文件计数下调并复测；F5 归零，或凭裁决登记显式豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Plan/BuildPlanCompiler.psm1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Plan'
            FlipBy  = 'F3a/F3b'
            DueWhen = '计划编译改用 ProjectMap 后该文件计数下调并复测；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Plan/PlanInputLedger.psm1'
            Value   = 2
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Plan'
            FlipBy  = 'F3a/F3b'
            DueWhen = '新文件发现改用 git 元数据/索引且快照新鲜度只查变更路径后计数下调并复测；F5 归零或经裁决豁免。'
        }
        @{
            Path    = 'Projects/BuildFramework/Safety/BuildGate.psm1'
            Value   = 1
            Origin  = 'Debt'
            Owner   = 'BuildFramework.Safety'
            FlipBy  = 'F5'
            DueWhen = '锁文件改查固定候选路径后计数下调；F5 归零，或凭裁决登记显式冷路径豁免。'
        }
    )
}
