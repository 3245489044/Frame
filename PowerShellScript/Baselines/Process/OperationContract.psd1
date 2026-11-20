@{
    Schema = 'gate-baseline-v1'
    Gate   = 'OperationContract'

    # 计数事实 = 源码静态计数（git 索引面：Frame\CsharpPrj + Projects，排除 BuildOutput/obj/bin/_deprecated）。
    # Debt = 目标未达，DueWhen 给出销账条件；Derived = 由结构与声明面推导出的下限/单源值。
    CancelAfterOutside = @{ Value = 38;   Origin = 'Debt';    DueWhen = 'B1 时钟收拢完成时收敛到 0（只允许 Operations 工厂与 Threading 内部存在）' }
    IdentityFallback   = @{ Value = 2;    Origin = 'Debt';    DueWhen = 'B6 身份单源完成时收敛到 0（RunIdentity.ResolveRequired 之外禁兜底）' }
    PoolConstruction   = @{ Value = 1;    Origin = 'Derived'; DueWhen = '' }
    ConfigureCallSites = @{ Value = 1;    Origin = 'Derived'; DueWhen = '' }
    SendFactoryImpls   = @{ Value = 1;    Origin = 'Derived'; DueWhen = '' }
    OperationsFiles    = @{ Value = 12;   Origin = 'Derived'; DueWhen = '' }
    AgentScanFloor     = @{ Value = 1500; Origin = 'Derived'; DueWhen = '' }
    HostKindSwitch     = @{ Value = 0;    Origin = 'Derived'; DueWhen = '' }
    LedgerDefinitions  = @{ Value = 1;    Origin = 'Derived'; DueWhen = '' }
    CapabilityWriters  = @{ Value = 1;    Origin = 'Derived'; DueWhen = '' }
}
