@{
    # ===== 生成器内部诊断白名单（Schema: ui-tool-diagnostics-v1）=====
    # 语义：渲染声明生成器会打印 `<kind>: errors=N`；N 之前被包装器直接丢弃。
    #   Mode=shadow  只可见化（写 record + 打印），不改退出码；
    #   Mode=enforce N>0 且不在 Known ⇒ Stale(tool-diagnostics)（红）。
    # 翻档只改 Mode 一行；Known 条目必须写明语义核实来源（禁「看着像已知」）。
    Schema = 'ui-tool-diagnostics-v1'
    Mode   = 'shadow'
    Known  = @()
    Note   = 'enforce 前须逐条核实 errors 语义；核实后按 <kind>:<N> 登记到 Known。'
}
