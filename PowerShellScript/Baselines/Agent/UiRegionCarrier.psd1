@{
    Schema     = 'gate-baseline-v1'
    Mode       = 'shadow'
    Baseline   = 0
    Floor      = 1
    Description = '区域承载违规数（生产者注册闭合 / NodesHtml 单一消费 / 面布尔清零 / 循环零区域分派 / 声明闭合）。shadow：只报告不阻断；翻 enforce 前须先清 0 并由 Check-UiRegionCarrier -SelfTest 负对照命中。'
    Recompute  = 'pwsh Environment\CentralTest\Tools\Gate\Agent\Presentation\Check-UiRegionCarrier.ps1 -Check'
}
