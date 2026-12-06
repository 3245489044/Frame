@{
    Schema      = 'gate-baseline-v1'
    Mode        = 'shadow'
    Baseline    = 0
    Floor       = 1
    Description = '快照覆写单写（SnapshotOverlaySingle）：合并单实现 / 覆写写点唯一 / 基底零写入 / 键派生注入 / schema 校验。shadow：只报告不阻断；清 0 且 -SelfTest 6/6 命中后翻 enforce。'
    Recompute   = 'pwsh Environment\CentralTest\Tools\Gate\Node\Check-SnapshotOverlaySingle.ps1 -Check'
    FlipBy      = @{
        Date      = '2027-06-30'
        Criterion = 'SnapshotOverlaySingle 实测违规=0 且 -SelfTest 6/6 命中，连续 2 个验证批无新增'
        Owner     = 'Frame.Node'
    }
}
