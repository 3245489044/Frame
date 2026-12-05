namespace DataCenter.Slice;

/// <summary>运行期源声明（与门禁共享同一份 <c>Scope.json</c>；只保留运行期实际读取的字段）。</summary>
public sealed record SliceSourceDeclaration(
    string FileName,
    string RelativePath,
    string Kind,
    string State);

/// <summary>
/// 源注册表（运行期视图）。声明单源 = <c>Baselines\DataSlice\Scope.json</c>；本类不再持有手写镜像。
/// out-of-scope 源不写 gap（从未纳入，不是缺口）；门禁 S8 要求每个库文件都能被分类。
/// </summary>
public sealed class SliceScopeCatalog
{
    private readonly IReadOnlyList<SliceSourceDeclaration> _sources;

    public SliceScopeCatalog(IReadOnlyList<SliceSourceDeclaration> sources)
        => _sources = sources ?? throw new ArgumentNullException(nameof(sources));

    /// <summary>空目录（仅声明缺失时的禁用档使用；不得作为生产默认）。</summary>
    public static SliceScopeCatalog Empty { get; } = new(Array.Empty<SliceSourceDeclaration>());

    public IReadOnlyList<SliceSourceDeclaration> Sources => _sources;

    /// <summary>由声明面构造（唯一来源；禁在代码里再写一份默认目录）。</summary>
    public static SliceScopeCatalog FromDeclaration(IReadOnlyList<SliceSourceDeclaration>? sources)
        => new(sources ?? throw new ArgumentNullException(nameof(sources)));

    /// <summary>按库文件名/路径判定是否在捕获范围（in-scope 且为 sqlite）。</summary>
    public bool IsInScope(string sourceKeyOrPath)
    {
        if (string.IsNullOrWhiteSpace(sourceKeyOrPath)) return false;
        var fileName = Path.GetFileName(sourceKeyOrPath);
        foreach (var source in _sources)
        {
            if (!string.Equals(source.FileName, fileName, StringComparison.OrdinalIgnoreCase)) continue;
            return string.Equals(source.State, "in", StringComparison.OrdinalIgnoreCase)
                   && string.Equals(source.Kind, "sqlite", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}

/// <summary>档位（与声明面 Mode 同值域）。</summary>
public enum SliceMode
{
    Off = 0,
    Shadow = 1,
    Enforce = 2,
}

/// <summary>宿主装配参数（数值唯一来源 = <see cref="SliceDeclaration"/>；此处只做构造注入）。</summary>
public sealed record SliceOptions(
    SliceMode Mode,
    int BulkRowThreshold,
    int AnchorEveryNCommits,
    SliceScopeCatalog Catalog,
    string? PrimarySourcePath = null,
    Func<string, SliceRowShape?>? RowShape = null,
    CommitFaceRegistry? CommitFaces = null,
    bool ProbeOnly = false)
{
    /// <summary>声明缺失/非法时的显式禁用档（不捕获、不建表；可见化由调用方负责）。</summary>
    public static SliceOptions Disabled { get; } = new(SliceMode.Off, 0, 0, SliceScopeCatalog.Empty);
}
