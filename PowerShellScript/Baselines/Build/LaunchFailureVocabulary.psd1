@{
    # ===== 启动构建失败原因词表（Schema: launch-failure-vocabulary-v1）=====
    # 语义：S4 从构建输出提取失败原因的唯一词表（生产方/消费方共用，禁各写一份正则）。
    #   生产方（Assert-BakeFreshness 等）输出 `[FAIL] <reason>: ...` 即可命中首条。
    Schema   = 'launch-failure-vocabulary-v1'
    Patterns = @(
        '^\s*\[FAIL\]'
        ': error [A-Z]+[0-9]+'
        'error MSB[0-9]+'
        ': fatal '
    )
    Note     = '新增失败形态只改本表；消费方 = Share\Launch\Invoke-LaunchEntry.ps1（S4 原因提取）。'
}
