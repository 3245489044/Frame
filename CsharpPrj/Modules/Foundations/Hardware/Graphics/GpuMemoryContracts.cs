namespace Modules.Hardware.Graphics;

/// <summary>显存分类账：四类独立计数，淘汰不跨类别挪用。</summary>
public enum GpuMemoryClass
{
    /// <summary>几何（顶点/索引/实例缓冲）。</summary>
    Geometry,

    /// <summary>纹理与 UAV。</summary>
    Texture,

    /// <summary>上传暂存（staging ring）。</summary>
    Staging,

    /// <summary>帧内临时目标（含 MSAA 解析目标）。</summary>
    Transient
}

/// <summary>
/// 资源回收代际：<see cref="RetireFrame"/> 之后、且 fence 完成前不得复用。
/// <para>与交换链双/三缓冲对齐，避免"刚提交就回收"。</para>
/// </summary>
public readonly record struct GpuLifetime(long CreateFrame, long LastUseFrame, long RetireFrame)
{
    public static GpuLifetime Create(long frame) => new(frame, frame, long.MaxValue);

    public GpuLifetime WithUse(long frame)
        => new(CreateFrame, frame > LastUseFrame ? frame : LastUseFrame, RetireFrame);

    public GpuLifetime RetireAt(long frame) => new(CreateFrame, LastUseFrame, frame);

    /// <summary>当前帧是否已可回收（仅看代际；fence 由后端另行判定）。</summary>
    public bool IsRetirableAt(long frame) => RetireFrame != long.MaxValue && frame >= RetireFrame;
}

/// <summary>某类显存在某一时刻的账目快照。</summary>
public readonly record struct GpuMemorySnapshot(
    long BudgetBytes,
    long GeometryBytes,
    long TextureBytes,
    long StagingBytes,
    long TransientBytes)
{
    public long TotalBytes => GeometryBytes + TextureBytes + StagingBytes + TransientBytes;

    public double UsageRatio => BudgetBytes > 0 ? (double)TotalBytes / BudgetBytes : 0d;

    public long BytesOf(GpuMemoryClass memoryClass) => memoryClass switch
    {
        GpuMemoryClass.Geometry => GeometryBytes,
        GpuMemoryClass.Texture => TextureBytes,
        GpuMemoryClass.Staging => StagingBytes,
        GpuMemoryClass.Transient => TransientBytes,
        _ => 0
    };
}

/// <summary>一次显存预留的租约；<see cref="Dispose"/> 归还未使用的余量（不是资源本身）。</summary>
public readonly struct GpuLease : IDisposable
{
    private readonly IGpuMemoryBudget? _budget;

    internal GpuLease(IGpuMemoryBudget budget, GpuMemoryClass memoryClass, long bytes)
    {
        _budget = budget;
        MemoryClass = memoryClass;
        Bytes = bytes;
    }

    public GpuMemoryClass MemoryClass { get; }

    public long Bytes { get; }

    public bool IsValid => _budget is not null && Bytes > 0;

    public void Dispose() => _budget?.Release(MemoryClass, Bytes);
}

/// <summary>
/// 显存预算：按类别预留/归还/裁剪。实现方负责数据源（如适配器预算），接口不绑定后端。
/// </summary>
public interface IGpuMemoryBudget
{
    GpuMemorySnapshot Snapshot { get; }

    /// <summary>尝试预留；不足时返回 false（不自动跨类别挪用）。</summary>
    bool TryReserve(GpuMemoryClass memoryClass, long bytes, out GpuLease lease);

    /// <summary>归还预留（由 <see cref="GpuLease.Dispose"/> 调用）。</summary>
    void Release(GpuMemoryClass memoryClass, long bytes);

    /// <summary>把某类别裁到目标比例；调用方负责给出可淘汰清单（见 <see cref="IGpuResource"/>）。</summary>
    void Trim(GpuMemoryClass memoryClass, double targetRatio);
}

/// <summary>可被预算与代际管理的 GPU 资源视图（后端实现，契约只读）。</summary>
public interface IGpuResource : IDisposable
{
    long Bytes { get; }

    GpuMemoryClass MemoryClass { get; }

    GpuLifetime Lifetime { get; }
}
