@{
    # HTML 产出所有权棘轮（Check-HtmlOwnership.ps1 的唯一数值来源）
    # 口径：Projects 子树 .cs 内 HTML 字面量拼接命中行数；允许根 = Projects\Card\Card.Ui。
    # 终态（P6）：MaxOutsideCardUi = 0
    Schema            = 'html-ownership-v1'
    MaxHtmlLines      = 115
    MaxOutsideCardUi  = 99
    AllowedRoot       = 'Projects\Card\Card.Ui'
    Patterns          = @(
        '"<div',
        '"<section',
        '"<html',
        '"<span',
        '"</'
    )
}
