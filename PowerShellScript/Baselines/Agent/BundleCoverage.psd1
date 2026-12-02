@{
    # T5 BundleCoverage：显式「未入包」白名单（只允许已登记项；新增未入包 role ⇒ 红）。
    # 判据：role ∈ bundle 并集 ∨ 本表有非空 Reason。
    # 未登记事实（02 §15-V1）：这 6 个 role 的实际装载点仍未核实；核实后把 LoadPoint 填上并从本表移除。
    Schema = 'bundle-coverage-v1'
    Unbundled = @{
        agents    = @{ Reason = '装载点未核实（02 §15-V1）；当前无 bundle 声明，删除 bundle 项会静默不装载'; LoadPoint = '' }
        model     = @{ Reason = '装载点未核实（02 §15-V1）；配置产物由运行期模型装配读取，不入内容包'; LoadPoint = '' }
        policy    = @{ Reason = '装载点未核实（02 §15-V1）；策略由组合根直接读取，不入内容包'; LoadPoint = '' }
        rules     = @{ Reason = '装载点未核实（02 §15-V1）；规则由组合根直接读取，不入内容包'; LoadPoint = '' }
        decisions = @{ Reason = '装载点未核实（02 §15-V1）；决策矩阵由运行期读取，不入内容包'; LoadPoint = '' }
        runtime   = @{ Reason = '装载点未核实（02 §15-V1）；运行时描述符由宿主装配读取，不入内容包'; LoadPoint = '' }
    }
}
