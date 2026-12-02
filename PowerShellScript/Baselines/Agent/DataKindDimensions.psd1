@{
    # DataKind 10 维冻结基线（02 §6.1 / §6.4）。
    # 用途：T3 KindDimensionComplete 的判据载体；并行分类注册表（datakind.ushar）落地后由注册表取代本基线。
    # 纪律：每维非空；不适用必须写 ⊥:<reason>（显式否定，禁空白）。
    Schema = 'datakind-dimensions-v1'
    Kinds  = @{
        history = @{
            Address    = 'plain'
            Level      = 'history'
            Class      = 'History'
            Storage    = 'histories+session_logs'
            Lifecycle  = 'project/session'
            Write      = 'none'
            Authority  = 'canonical'
            Visibility = 'full(view,code,db)'
            RefCaps    = 'out:history_owns_task,history_owns_window'
            Select     = 'single:1'
            Form       = 'record'
        }
        task = @{
            Address    = 'plain'
            Level      = 'task'
            Class      = 'Task'
            Storage    = 'tasks'
            Lifecycle  = 'task'
            Write      = 'fields:status'
            Authority  = 'canonical'
            Visibility = 'full(view,code,db)'
            RefCaps    = 'in:history_owns_task;out:task_owns_task,cross_db_link,task_owns_round'
            Select     = 'multi:20'
            Form       = 'record'
        }
        node = @{
            Address    = 'plain'
            Level      = 'node'
            Class      = 'Node'
            Storage    = 'nodes'
            Lifecycle  = 'round'
            Write      = 'record'
            Authority  = 'canonical'
            Visibility = 'full(view,code,db)'
            RefCaps    = 'in:cross_db_link,task_owns_round'
            Select     = 'multi:100'
            Form       = 'record'
        }
        direction = @{
            Address    = 'round:<domain-key>'
            Level      = 'node'
            Class      = 'Direction'
            Storage    = 'nodes(logical-only)'
            Lifecycle  = 'round'
            Write      = 'record(round-settlement)'
            Authority  = 'canonical'
            Visibility = 'full(view,code,db)'
            RefCaps    = 'in:task_owns_round'
            Select     = 'multi:100'
            Form       = 'record'
        }
        'session-log' = @{
            Address    = 'plain'
            Level      = 'history'
            Class      = 'History'
            Storage    = 'session_logs'
            Lifecycle  = 'session'
            Write      = 'none(append-only)'
            Authority  = 'canonical'
            Visibility = 'db(history-projection)'
            RefCaps    = 'in:session_owns'
            Select     = 'none'
            Form       = 'record'
        }
        output = @{
            Address    = 'composite'
            Level      = '⊥:non-plane'
            Class      = '⊥:non-plane'
            Storage    = 'operation_output'
            Lifecycle  = 'instant/round'
            Write      = 'none(single-writer)'
            Authority  = '⊥:runtime-cache'
            Visibility = 'none'
            RefCaps    = '⊥:not-referencable'
            Select     = 'none'
            Form       = 'record'
        }
        'work-item' = @{
            Address    = 'work-item.*'
            Level      = '⊥:non-plane'
            Class      = '⊥:non-plane'
            Storage    = 'nodes(sidecar)'
            Lifecycle  = 'task'
            Write      = 'none(ledger)'
            Authority  = '⊥:ledger'
            Visibility = 'none'
            RefCaps    = '⊥:not-referencable'
            Select     = 'none'
            Form       = 'record'
        }
        'llm-raw' = @{
            Address    = 'llm-raw.{sha256}'
            Level      = '⊥:non-plane'
            Class      = '⊥:non-plane'
            Storage    = 'nodes(sidecar)'
            Lifecycle  = 'instant'
            Write      = 'none(append-only)'
            Authority  = '⊥:raw-capture'
            Visibility = 'none'
            RefCaps    = '⊥:not-referencable'
            Select     = 'none'
            Form       = 'record'
        }
        instance = @{
            Address    = 'instance-handle'
            Level      = '⊥:non-plane'
            Class      = '⊥:non-plane'
            Storage    = 'file+handle'
            Lifecycle  = 'project'
            Write      = 'none(transaction-handle)'
            Authority  = '⊥:instance'
            Visibility = 'none'
            RefCaps    = '⊥:not-referencable'
            Select     = 'none'
            Form       = 'handle'
        }
        'ui-store' = @{
            Address    = 'selection|board|...'
            Level      = '⊥:non-plane'
            Class      = '⊥:non-plane'
            Storage    = 'ui_*'
            Lifecycle  = 'session/project'
            Write      = 'none(ui-single-writer)'
            Authority  = '⊥:ui-private'
            Visibility = 'view'
            RefCaps    = '⊥:not-referencable'
            Select     = 'none'
            Form       = 'row'
        }
    }
}
