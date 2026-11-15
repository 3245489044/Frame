@{
    # ===== 模板参数契约基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Declarations\Check-TemplateContract.ps1）=====
    # 语义：JsonConfig 实例声明（template + 参数）必须满足运行时模板目录的声明契约；
    #       事件绑定面 functionName 与 events.click 恰一（两者同时出现 = 同值双写；两者皆无 = 绑定缺失）。
    Schema = 'gate-baseline-v1'
    Gate   = 'TemplateContract'

    TemplateCatalog = @{
        Value = @{
            Directory  = 'Projects\Information\DrivenConfig\TempletConfig\JsonConfig'
            Composites = 'composites.json'
        }
        Origin = 'Derived'
        DueWhen = ''
    }

    InstanceRoots = @{
        Value = @('Projects\Information\DrivenConfig\JsonConfig')
        Origin = 'Derived'
        DueWhen = ''
    }

    # 非 PlaceholderFramework 模板域（HTML 页组件模板由 HtmlTemplateSet 解析，不走 composites.json）。
    ExcludedPathPatterns = @{
        Value = @('\.htmlPage\.')
        Origin = 'Derived'
        DueWhen = ''
    }

    # 既有债（棘轮）：仅允许这些 (文件|模板) 组合缺失；新增缺失仍判红；条目消失须销账。
    KnownMissingTemplates = @{
        Value = @(
            'Projects\Information\DrivenConfig\JsonConfig\DeepSeekChat.json|secondary-button',
            'Projects\Information\DrivenConfig\JsonConfig\ProducePanel.json|secondary-button',
            'Projects\Information\DrivenConfig\JsonConfig\WorkflowRunner.json|secondary-button'
        )
        Origin = 'Derived'
        DueWhen = ''
    }

    EventBinding = @{
        Value = @{
            Param  = 'functionName'
            Event  = 'click'
            # 参数由 buildEvents 消费（不出现 ${param} 占位符但并非死参）。
            StructuralParams = @('functionName', 'eventName', 'inputs', 'output', 'layout', 'name', 'text')
        }
        Origin = 'Derived'
        DueWhen = ''
    }
}
