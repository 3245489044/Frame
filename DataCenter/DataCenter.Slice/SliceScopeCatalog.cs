namespace DataCenter.Slice;

/// <summary>源分类（与声明面 <c>Baselines\DataSlice\Scope.psd1</c> 同构；新增源 = 加一行不改代码）。</summary>
public sealed record SliceSourceDeclaration(
    string FileName,
    string RelativePath,
    string Kind,
    string State,
    string Reason,
    string IncludedTables,
    string ExcludedTables);

/// <summary>
/// 源注册表（运行期镜像）。out-of-scope 源不写 gap（从未纳入，不是缺口）；门禁 S8 要求每个库文件都能被分类。
/// </summary>
public sealed class SliceScopeCatalog
{
    private readonly IReadOnlyList<SliceSourceDeclaration> _sources;

    public SliceScopeCatalog(IReadOnlyList<SliceSourceDeclaration> sources)
        => _sources = sources ?? throw new ArgumentNullException(nameof(sources));

    public IReadOnlyList<SliceSourceDeclaration> Sources => _sources;

    /// <summary>与声明面同构的默认目录（S-P0 实测四项）。</summary>
    public static SliceScopeCatalog Default { get; } = new(new[]
    {
        new SliceSourceDeclaration("agent.db", @"Data\agent.db", "sqlite", "in",
            "业务真源：节点/任务/会话/transcript/config", "*", "slice_*"),
        new SliceSourceDeclaration("costcache.db", @"Data\Agent\cost\costcache.db", "sqlite", "out",
            "派生缓存，写量大，无归因价值", "*", "slice_*"),
        new SliceSourceDeclaration("graph.db", @"Data\graph.db", "litedb", "out",
            "无行级钩子；二阶段在唯一写点装饰", "*", "slice_*"),
        new SliceSourceDeclaration("graph-log.db", @"Data\graph-log.db", "litedb", "out",
            "本身即日志语义，纳入会形成双账本", "*", "slice_*"),
        new SliceSourceDeclaration(@"Data\Tests", @"Data\Tests", "sqlite", "out",
            "非运行态（测试库/输出/报告），不做归因", "*", "slice_*"),
        new SliceSourceDeclaration(@"Data\Backups", @"Data\Backups", "sqlite", "out",
            "备份库，非运行态", "*", "slice_*"),
    });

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

    public SliceSourceDeclaration? Find(string fileName)
    {
        foreach (var source in _sources)
        {
            if (string.Equals(source.FileName, fileName, StringComparison.OrdinalIgnoreCase)) return source;
        }

        return null;
    }
}

/// <summary>档位（与声明面 Mode 同值域）。</summary>
public enum SliceMode
{
    Off = 0,
    Shadow = 1,
    Enforce = 2,
}

/// <summary>宿主装配参数（声明值来源 = Scope.psd1；此处只做构造注入）。</summary>
public sealed record SliceOptions(
    SliceMode Mode,
    int BulkRowThreshold = 500,
    int AnchorEveryNCommits = 1000,
    SliceScopeCatalog? Catalog = null,
    string? PrimarySourcePath = null)
{
    public static SliceOptions Default { get; } = new(SliceMode.Shadow);
}
