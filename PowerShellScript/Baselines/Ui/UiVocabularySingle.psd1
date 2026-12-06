@{
    # 表面词表单源档位（R-4）：shadow = V7 只报告计数；enforce = V7 > 0 判红。
    # 翻档只改本文件（不改门禁代码）。
    Mode = 'shadow'
    FlipBy = @{
        Date      = '2027-06-30'
        Criterion = 'V7 词表实测计数=0 且门禁 -SelfTest 负对照命中，连续 2 个验证批无新增'
        Owner     = 'Ui.Vocabulary'
    }
}
