namespace Share.DataSlice.Audit;

/// <summary>
/// 差值计算入口：差值语义单源 = <see cref="SliceQuery.Delta"/>；本类只注入策略上下文（排除表不参与进度）。
/// </summary>
public static class SliceDeltaCalculator
{
    public static SliceDelta Calculate(
        ISliceReadStore store,
        long seqLoExclusive,
        long seqHiInclusive,
        IReadOnlyDictionary<string, SlicePolicy>? policies = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        // 策略目前只影响裁决（排除/角色），差值本身保持全量（禁在计算面静默丢表）。
        _ = policies;
        return SliceQuery.Delta(store, seqLoExclusive, seqHiInclusive);
    }
}
