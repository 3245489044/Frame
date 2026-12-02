@{
    # 流端口生产者登记表（判据载体 = 声明面结构事实；消费方 = Check-DeclaredFlowConsumers.ps1 的 DC3）
    #   Flows        = 本批判据域（未登记 flow 不参与闭合扫描，skip 可见）。
    #   Producers    = 声明端口 → 生产者（Kind ∈ RunSeed | StepOutput | Derived）。
    #                  StepOutput 必须给出 Producer 步骤名且该步骤在本步之前（顺序 = 声明面 step 序）。
    #   NotApplicable= 声明面显式「本流不适用」（Step 缺省 = 该 flow 所有步骤）。
    #   Mode         = report（只报不阻断）| enforce（违规即红）。
    Schema = 'flow-port-producers-v1'
    Mode   = 'enforce'

    Flows = @('ClinePlanActVerify')

    Producers = @(
        @{ Flow = 'ClinePlanActVerify'; Port = 'tool_manifest'; Kind = 'RunSeed'; Producer = 'AgentRunnerFlowBackend'; Empty = 'Required'; Note = 'WorkToolFace.Allowed' }
        @{ Flow = 'ClinePlanActVerify'; Port = 'acceptance'; Kind = 'RunSeed'; Producer = 'AgentRunnerFlowBackend'; Empty = 'Required'; Note = 'OperationRequest.Acceptance' }
        @{ Flow = 'ClinePlanActVerify'; Port = 'changed_files'; Kind = 'Derived'; Producer = 'capsule_capture_act'; Empty = 'OptionalVisible'; Note = 'exec_result 派生；空 = no-write-effects' }
        @{ Flow = 'ClinePlanActVerify'; Port = 'receipts'; Kind = 'StepOutput'; Producer = 'receipts_capture'; Empty = 'Required'; Note = 'capsule_receipts' }
    )

    NotApplicable = @(
        @{ Flow = 'ClinePlanActVerify'; Port = 'task_brief'; Reason = 'goal 为主生产者；task_brief 仅函数内回退读取' }
        @{ Flow = 'ClinePlanActVerify'; Port = 'handoff_json'; Step = 'plan_prompt'; Reason = '首步无前置交接单（可选输入）' }
    )
}
