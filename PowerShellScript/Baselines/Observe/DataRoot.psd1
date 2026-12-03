@{
    # ===== 数据根优先级（单源；消费方 = 宿主 DataRootBootstrap.Apply 与 Check-LogBudget.ps1）=====
    # 语义：按 Priority 顺序取第一个非空值；命中项写在此处，禁在消费方再各写一份环境变量优先级。
    Schema   = 'data-root-priority-v1'
    Priority = @('WF_DATA_ROOT', '<Root>\Data')
    Note     = '宿主导出环境变量 WF_DATA_ROOT 可在部署时改根；未设置 ⇒ 仓库内 <Root>\Data。捕获写 A、门禁读 B 属缺陷。'
}
