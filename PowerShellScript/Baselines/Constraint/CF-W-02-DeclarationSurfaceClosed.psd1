@{
    Schema = 'gate-baseline-v1'
    Gate = 'CF-W-02-DeclarationSurfaceClosed'
    Source = 'Environment\CentralTest\Tools\Gate\Constraint\Check-CF-W-02-DeclarationSurfaceClosed.ps1'

    PathKeys = @{
        Version = 'path-key-v1'
        Ledger  = 'Constraint/_pathkey-ledger.json'
        Origin  = 'Derived'
        DueWhen = ''
    }

    ScanFiles = @{ Value = 55; Origin = 'Derived'; DueWhen = '' }

    # 棘轮：只减不增。存量 = D 契约/模型中的 object/Delegate/平台类型等显式禁型。
    FileCounts = @{
        Value = @{
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Models/Dtos.cs' = 2
            'ns:WorkFlowMethod.Skeletons.NodeProcess.Models/NodeDefinition.cs' = 2
            'ns:TConfig/EventBindingOptions.cs' = 3
            'ns:TConfig/IControlFinderStrategy.cs' = 2
            'ns:TConfig/IEventBinder.cs' = 8
            'ns:TConfig/IEventBindingService.cs' = 2
            'ns:TConfig/IEventBus.cs' = 11
            'ns:TConfig/IEventExecutionService.cs' = 2
            'ns:TConfig/IEventHandlerFactory.cs' = 2
            'ns:TConfig/IEventMappingRegistry.cs' = 1
            'ns:TConfig/IEventTriggerResult.cs' = 1
            'ns:TConfig/IEventTriggerService.cs' = 2
            'ns:TConfig/IExecutionEngine.cs' = 1
            'ns:TConfig/IFunctionExecutor.cs' = 9
            'ns:TConfig.Abstractions/IRenderPipeline.cs' = 13
            'ns:TConfig/ConfigModels.cs' = 1
            'ns:TConfig/ControlConfig.cs' = 2
            'ns:TConfig/ConversionOptions.cs' = 1
            'ns:TConfig/EventBinding.cs' = 1
            'ns:TConfig/EventResult.cs' = 2
            'ns:TConfig/ExecutionModels.cs' = 17
            'ns:TConfig/ExecutionPlan.cs' = 4
            'ns:TConfig/FunctionContext.cs' = 5
            'ns:TConfig/FunctionUnit.cs' = 9
            'ns:TConfig/IDataAccessor.cs' = 2
            'ns:TConfig/IEventBindingResolver.cs' = 2
            'ns:TConfig/ParamConfig.cs' = 2
            'ns:TConfig/ParameterExecutionRequest.cs' = 2
            'ns:TConfig/ParameterExecutionResult.cs' = 2
            'ns:TConfig/TrConfigRecord.cs' = 3
            'ns:TConfig/WorkflowDefinitionEntry.cs' = 6
        }
        Origin = 'Debt'
        DueWhen = 'CW-02 声明面闭合（object/Delegate/平台类型替换为强类型端口/DTO）后逐项销账'
        Sum = 122
    }
}
