@{
    # ===== 构建作用域判据基线（单源；消费方 = Projects\BuildFramework\Mapping\BuildScope.psm1::Get-BuildScopeMode）=====
    # Mode = shadow  ⇒ 只记账 + 可见化（Rejected 记录但不拦截；回退口径）
    # Mode = enforce ⇒ 无改动工程一律拒绝（exit 2，零构建）
    # 翻档是一行声明，不改代码；缺失/非法 ⇒ 判据不可判（调用方 throw，禁隐式默认）。
    Schema = 'build-scope-v1'
    Mode   = 'enforce'
}
