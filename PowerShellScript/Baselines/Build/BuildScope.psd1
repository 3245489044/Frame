@{
    # ===== 构建作用域判据基线（单源；消费方 = Projects\BuildFramework\Mapping\BuildScope.psm1::Get-BuildScopeMode）=====
    # Mode = shadow  ⇒ 只记账 + 可见化（Rejected 记录但不拦截；回退口径）
    # Mode = enforce ⇒ 无改动工程一律拒绝（exit 2，零构建）
    # 缺失/非法 ⇒ 判据不可判（调用方 throw，禁隐式默认）。
    Schema = 'build-scope-v1'
    # UNUSED-5：运行期档位 Mode 已删除（唯一消费方曾是门禁 CC11；运行期零 getter/分支）。
    # 本文件现为「门禁声明」：说明构建门判定为 enforce（拒绝无改动工程），不带可切换档位。
}
