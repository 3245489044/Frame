@{
    # ===== BuildGraph 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Build\Check-BuildGraph.ps1）=====
    Schema = 'gate-baseline-v1'
    Gate   = 'BuildGraph'

    # 扫描面下限（防声明解析坍缩成空图 ⇒ 假绿）。
    MinTargets = @{
        Value   = 12
        Origin  = 'Derived'
        DueWhen = ''
    }

    # launch profile 的必需目标数（装配闭包 K1 的输入）；只可增不可减。
    MinLaunchTargets = @{
        Value   = 11
        Origin  = 'Derived'
        DueWhen = ''
    }

    # 生成物头标记：缺标记 ⇒ 有人手改 props（判红）。
    GeneratedMarker = @{
        Value   = 'DO NOT EDIT'
        Origin  = 'Derived'
        DueWhen = ''
    }
}
