@{
    # ===== 数据面内核表门禁（DataKernelTables）的唯一数值载体 =====
    # 纪律：脚本内禁内联数值基线；本文件是 MinTables / MinBudgets 的单源。
    # 增长期口径：新增表 ⇒ 同批上调 MinTables；新增 budget.* 行 ⇒ 同批上调 MinBudgets（只升不降，防面坍缩）。
    Schema     = 'data-kernel-tables-v1'
    Origin     = 'Derived'
    MinTables  = 9     # Config\runtime\*.ushar（不含 runtime-governance.rules.ushar）
    MinBudgets = 6     # deadlines.ushar 的 budget.* 行
}
