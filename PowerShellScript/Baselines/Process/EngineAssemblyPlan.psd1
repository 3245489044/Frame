@{
    # ===== 三入口装配计划基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Process\Check-EngineAssemblyPlan.ps1）=====
    # 语义：本表是「计划必须等于什么」的**外部快照**。源码侧只有一张计划表（每行自带名称/致命性/种类），
    #   自证无法证明顺序/行数/种类没被同步改坏；本表把三档逐行钉死，任一端漂移即红。
    # 事实行格式：步骤清单 = '名称:fatal:EngineAssemblyStepKind'；枚举 = 值名。
    Schema = 'gate-baseline-v1'
    Gate   = 'EngineAssemblyPlan'

    HostSteps = @{
        Value    = @(
            'prepare:true:Prepare'
            'voxel-declaration:true:Declaration'
            'run-stage-pipeline:true:StagePipeline'
            'chunk-stream-options:true:StreamOptions'
            'hinge-bind:true:HingeBind'
            'recovery-wiring:true:RecoveryWiring'
            'frame-timing:true:FrameTiming'
            'data-root-resolve:false:DataRoot'
            'persistence:false:Persist'
            'slice-camera:true:SliceCamera'
            'viewport-session:true:ViewportSession'
            'mark-running:true:MarkRunning'
            'card-attach:false:CardAttach'
        )
        Origin   = 'Derived'
        DueWhen  = ''
    }

    StandaloneSteps = @{
        Value    = @(
            'voxel-declaration:true:Declaration'
            'run-stage-pipeline:true:StagePipeline'
            'chunk-stream-options:true:StreamOptions'
            'hinge-bind:true:HingeBind'
            'standalone-smoke:false:AfterBind'
            'slice-camera:true:SliceCamera'
            'frame-timing:true:FrameTiming'
        )
        Origin   = 'Derived'
        DueWhen  = ''
    }

    PerfSteps = @{
        Value    = @(
            'voxel-declaration:true:Declaration'
            'run-stage-pipeline:true:StagePipeline'
            'chunk-stream-options:true:StreamOptions'
            'hinge-bind:true:HingeBind'
        )
        Origin   = 'Derived'
        DueWhen  = ''
    }

    StepKinds = @{
        Value    = @(
            'Prepare'
            'Declaration'
            'StagePipeline'
            'StreamOptions'
            'HingeBind'
            'RecoveryWiring'
            'FrameTiming'
            'DataRoot'
            'Persist'
            'SliceCamera'
            'AfterBind'
            'ViewportSession'
            'MarkRunning'
            'CardAttach'
        )
        Origin   = 'Derived'
        DueWhen  = ''
    }
}
