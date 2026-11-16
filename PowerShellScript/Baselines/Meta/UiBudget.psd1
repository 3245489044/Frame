@{
    # ===== UiBudget 门禁基线（单源；守卫 = Operation\DSL\Meta\Check-UiBudget.ps1）=====
    # 语义：Append/Trim 动词四层闭合（契约 / 协调器 / 原语 / JS）+ 刷新分层（Tick 只产叶子）+ 气泡段流契约。
    #   帧预算阈值（ops/bytes/ms + degradeReason）随后续批扩项。
    Schema = 'gate-baseline-v1'
    Gate   = 'UiBudget'

    VerbClosureLayers = @{
        Value = @(
            'Frame\CsharpPrj\Plate\HtmlViewer\Abstractions\UiWritePlan.cs',
            'Frame\CsharpPrj\Plate\HtmlViewer\Html\Write\HtmlBackendRuntime.PlanWrite.cs',
            'Frame\CsharpPrj\Plate\HtmlViewer\Html\Write\DomOps.cs',
            'Frame\CsharpPrj\Plate\HtmlViewer\Assets\scripts\reconcile.js'
        )
        Origin = 'Derived'
        DueWhen = ''
    }

    # B0 下限（ERR-8）：层数下限独立于「声明层 ⊆ 判据面」的同源比较——
    # 否则同时删一层声明与一层判据不会有人红（删判据 = 放水）。只降不升。
    VerbClosureMinLayers = @{
        Value  = 4
        Origin = 'Derived'
        DueWhen = ''
    }

    # 单源（M6）：四层闭合的「文件 → 必须出现的结构事实」由本表给出；脚本不再硬编码。
    VerbClosureMust = @{
        Value = @(
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Abstractions\UiWritePlan.cs';
               Must = @('Append,', 'Trim,', 'record UiStreamAppend', 'record UiStreamTrim', 'record UiStreamItem') },
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Html\Write\HtmlBackendRuntime.PlanWrite.cs';
               Must = @('case UiWriteKind.Append:', 'case UiWriteKind.Trim:', 'WriteStreamCoreStatusAsync', 'WriteStreamAsync') },
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Html\Write\DomOps.cs';
               Must = @('Append = "append"', 'Trim = "trim"') },
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Assets\scripts\reconcile.js';
               Must = @('append:streamAppend', 'trim:streamTrim', 'function streamAppend', 'function streamTrim') }
        )
        Origin = 'Derived'
        DueWhen = ''
    }

    # B6：Tick 只产叶子（唯一产地 = AsTick；其函数体内禁出现区域/树/流动词）。
    TickPath = @{
        Value = @{
            Pipeline = 'Frame\CsharpPrj\Operation\FrontEndDriven\Rendering\Html\RegionRenderPipeline.cs'
            EntryToken = 'private static RenderOutput AsTick'
            TickToken = 'UiWriteSource.Tick'
            LeafToken = 'UiWriteKind.Leaf'
            ForbiddenTokens = @('UiWritePlan.Trees(', 'UiWritePlan.AppendMany(', 'UiWriteKind.Region')
            WindowRadius = 600
        }
        Origin = 'Derived'
        DueWhen = ''
    }

    # B7：气泡段流契约四层（计划方向枚举 / JS 方向分支 / 段键前缀 / 渲染器分段入口）。
    StreamSectionContract = @{
        Value = @(
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Abstractions\UiWritePlan.cs';
               Must = @('enum UiStreamDirection', 'OldestFirst', 'UiStreamAppend') },
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Assets\scripts\reconcile.js';
               Must = @('direction', 'oldestFirst') },
            @{ File = 'Frame\CsharpPrj\Plate\Surface\Html\UiViewNames.cs';
               Must = @('StreamSectionPrefix', 'bubbles:') },
            @{ File = 'Frame\CsharpPrj\Operation\FrontEndDriven\Rendering\Html\HtmlStreamRenderer.cs';
               Must = @('RenderSections(') },
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Html\Render\Composition\HtmlShellProjector.cs';
               Must = @('WrapStreamSection(') }
        )
        Origin = 'Derived'
        DueWhen = ''
    }

    # B5：帧预算 + 指标 + 灰度开关（单源载体：选项 / 指标 / 协调器降级入口）。
    # S2 起：预算主维度 = 节点数（MaxNodesPerBeat），MaxOpsPerFlush 降为辅助判据。
    WriteRuntimeContract = @{
        Value = @(
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Html\Write\UiWriteRuntimeOptions.cs';
               Must = @('FrameBudget', 'InteractiveFastPath', 'MaxOpsPerFlush', 'MaxBytesPerFlush', 'MaxNodesPerBeat') },
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Html\Write\UiWriteMetrics.cs';
               Must = @('class UiWriteMetrics', 'CoalescedOps', 'DroppedOps', 'LastDegradeReason', 'ApplyLatencyP95Ms', 'StreamLagMs') },
            @{ File = 'Frame\CsharpPrj\Plate\HtmlViewer\Html\Write\HtmlBackendRuntime.PlanWrite.cs';
               Must = @('ApplyFrameBudget', 'OnDropped', 'ReportMetricsIfDue', 'InteractiveFastPath') }
        )
        Origin = 'Derived'
        DueWhen = ''
    }

    # B12：布局单位闭合（声明面「比例父 + 像素子」混用计数，棘轮只降不升）。
    # 未命中 ⇒ 基线缺节（判据不可判），禁静默跳过。
    LayoutUnitClosure = @{
        Value = @{
            MaxRatioParentFixedChild = 0
            Declaration = 'Projects\Information\DrivenConfig\JsonConfig\MainLayout.json'
        }
        Origin = 'Derived'
        DueWhen = ''
    }
}
