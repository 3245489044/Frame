namespace Share.SurfaceVolume.Optical;

/// <summary>
/// 一次 <see cref="ISurfaceOpticalFieldPort.CommitFrame"/> 的结果（失败也必须入账，不得只返回 bool）。
/// </summary>
public readonly record struct SurfaceFieldCommit(
    bool Ok,
    long Version,
    SurfaceFieldResolution Resolution,
    int Cards,
    int ChangedCells,
    int WrittenCells,
    SurfaceFieldEmptyReason EmptyReason,
    string? ErrorCode)
{
    /// <summary>失败账（<see cref="Version"/> 保持不变，上一份快照继续有效）。</summary>
    public static SurfaceFieldCommit Fail(SurfaceFieldEmptyReason reason, string errorCode, long version)
        => new(false, version, default, 0, 0, 0, reason, errorCode);
}
