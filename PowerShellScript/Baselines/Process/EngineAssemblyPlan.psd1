@{
    # ===== 三入口装配计划基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Process\Check-EngineAssemblyPlan.ps1）=====
    # 语义：本表是「计划必须等于什么」的**外部快照**。源码侧自证（Host 派生自 EngineStartupPlan.HostSteps）
    #   只能证明两处文本互相一致，不能证明顺序/行数没被同步改坏；本表把两端都钉死，任一端漂移即红。
    # 事实行格式：步骤清单 = '名称:fatal'；Kind 表 = '名称=EngineAssemblyStepKind'；枚举 = 值名。
    Schema = 'gate-baseline-v1'
    Gate   = 'EngineAssemblyPlan'

    HostSteps = @{
        Value    = @(
            'prepare:true'
            'voxel-declaration:true'
            'run-stage-pipeline:true'
            'chunk-stream-options:true'
            'hinge-bind:true'
            'recovery-wiring:true'
            'frame-timing:true'
            'data-root-resolve:false'
            'persistence:false'
            'slice-camera:true'
            'viewport-session:true'
            'mark-running:true'
            'card-attach:false'
        )
        Origin   = 'Derived'
        DueWhen  = ''
    }

    StandaloneSteps = @{
        Value    = @(
            'voxel-declaration:true'
            'run-stage-pipeline:true'
            'chunk-stream-options:true'
            'hinge-bind:true'
            'standalone-smoke:false'
            'slice-camera:true'
            'frame-timing:true'
        )
        Origin   = 'Derived'
        DueWhen  = ''
    }

    PerfSteps = @{
        Value    = @(
            'voxel-declaration:true'
            'run-stage-pipeline:true'
            'chunk-stream-options:true'
            'hinge-bind:true'
        )
        Origin   = 'Derived'
        DueWhen  = ''
    }

    HostKinds = @{
        Value    = @(
            'prepare=Prepare'
            'voxel-declaration=Declaration'
            'run-stage-pipeline=StagePipeline'
            'chunk-stream-options=StreamOptions'
            'hinge-bind=HingeBind'
            'recovery-wiring=RecoveryWiring'
            'frame-timing=FrameTiming'
            'data-root-resolve=DataRoot'
            'persistence=Persist'
            'slice-camera=SliceCamera'
            'viewport-session=ViewportSession'
            'mark-running=MarkRunning'
            'card-attach=CardAttach'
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
