@{
    # ===== FragmentBoundary 门禁基线（单源；守卫 = Environment\CentralTest\Tools\Gate\Process\Check-FragmentBoundary.ps1）=====
    # 语义：对象↔HTML 字符串的序列化点上限（S1 形态面）。M0 起扫描面扩到 Html\Write\**，
    #   此前只扫桥目录 + UiFragmentWriter ⇒ HtmlBackendRuntime.SurfaceWrite.Prepare 的 bulk 序列化点被漏计（假绿）。
    Schema = 'gate-baseline-v1'
    Gate   = 'FragmentBoundary'

    MaxSerializerCalls = @{
        Value   = 2
        Origin  = 'Debt'
        DueWhen = 'M5 删路收口后降为 0（UiNode→ToHtml→Parse 往返归零）'
    }

    MinScanFiles = @{
        Value   = 45
        Origin  = 'Derived'
        DueWhen = '实测 49（桥+写面）；下限取实测 −4，半坍缩（→25）即红'
    }
}
