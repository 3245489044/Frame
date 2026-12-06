using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace DataCenter.Slice;

/// <summary>运行期源声明（与门禁共享同一份 <c>Scope.json</c>；只保留运行期实际读取的字段）。</summary>
public sealed record SliceSourceDeclaration(
    string FileName,
    string RelativePath,
    string Kind,
    string State,
    string? PathPrefix = null,
    string? TableSelection = null);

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

    /// <summary>
    /// 按完整相对/规范路径判定范围。PathPrefix 优先；文件声明必须匹配完整 RelativePath，
    /// 只有旧声明缺少路径分隔信息时才回退文件名，避免不同目录同名库共享结论。
    /// </summary>
    public bool IsInScope(string sourceKeyOrPath)
    {
        if (string.IsNullOrWhiteSpace(sourceKeyOrPath)) return false;

        var normalizedSource = NormalizeSeparators(SqliteSourceKey.Normalize(sourceKeyOrPath));
        var fileName = Path.GetFileName(normalizedSource);

        // 目录声明优先于任何文件名声明；多个目录同时命中时取最具体（最长）前缀，保证 out 子目录覆盖 in 父目录。
        SliceSourceDeclaration? bestPrefix = null;
        var bestLength = -1;
        foreach (var source in _sources)
        {
            if (string.IsNullOrWhiteSpace(source.PathPrefix)) continue;
            if (!PathMatchesPrefix(normalizedSource, source.PathPrefix)) continue;
            var length = source.PathPrefix.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length;
            if (length > bestLength)
            {
                bestLength = length;
                bestPrefix = source;
            }
        }

        if (bestPrefix is not null) return IsCaptureSource(bestPrefix);

        foreach (var source in _sources)
        {
            if (!string.IsNullOrWhiteSpace(source.PathPrefix)) continue;

            if (Path.IsPathRooted(source.RelativePath))
            {
                var declared = NormalizeSeparators(SqliteSourceKey.Normalize(source.RelativePath));
                if (PathsEqual(normalizedSource, declared))
                    return IsCaptureSource(source);
                continue;
            }

            if (source.RelativePath.Contains(Path.DirectorySeparatorChar)
                || source.RelativePath.Contains(Path.AltDirectorySeparatorChar))
            {
                var declared = NormalizeSeparators(source.RelativePath).TrimStart(Path.DirectorySeparatorChar);
                if (normalizedSource.EndsWith(Path.DirectorySeparatorChar + declared, StringComparison.OrdinalIgnoreCase))
                    return IsCaptureSource(source);
                continue;
            }

            if (string.Equals(source.FileName, fileName, StringComparison.OrdinalIgnoreCase))
                return IsCaptureSource(source);
        }

        return false;
    }

    private static bool IsCaptureSource(SliceSourceDeclaration source)
        => string.Equals(source.State, "in", StringComparison.OrdinalIgnoreCase)
           && string.Equals(source.Kind, "sqlite", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeSeparators(string path)
        => path.Trim().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

    private static bool PathsEqual(string left, string right)
        => string.Equals(left.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            right.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static bool PathMatchesPrefix(string source, string prefix)
    {
        var normalizedPrefix = NormalizeSeparators(prefix);
        var trimmed = normalizedPrefix.TrimEnd(Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(trimmed))
        {
            try { trimmed = Path.GetFullPath(trimmed); } catch { /* 保留原声明做安全失败匹配 */ }
            return source.StartsWith(trimmed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        var relative = trimmed.TrimStart(Path.DirectorySeparatorChar);
        var segment = Path.DirectorySeparatorChar + relative + Path.DirectorySeparatorChar;
        return source.IndexOf(segment, StringComparison.OrdinalIgnoreCase) >= 0
               || source.StartsWith(relative + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>档位（与声明面 Mode 同值域）。</summary>
public enum SliceMode
{
    Off = 0,
    Shadow = 1,
    Enforce = 2,
}

/// <summary>声明装配状态：区分「没开(Disabled)」与「配错(Invalid)」，禁两者压成同一状态。</summary>
public enum SliceDeclarationStatus
{
    /// <summary>声明可解析且通过启动前自检。</summary>
    Valid = 0,

    /// <summary>声明缺失/不可读：切片显式关闭（不建表、不捕获）。</summary>
    Disabled = 1,

    /// <summary>声明存在但非法：切片关闭，但原因可读（不得读成「没开」）。</summary>
    Invalid = 2,
}

/// <summary>宿主装配参数（数值唯一来源 = <see cref="SliceDeclaration"/>；此处只做构造注入）。</summary>
/// <param name="Mode">采集档。</param>
/// <param name="BulkRowThreshold">批量行阈值。</param>
/// <param name="AnchorEveryNCommits">锚点间隔提交数。</param>
/// <param name="Catalog">源范围声明。</param>
/// <param name="PrimarySourcePath">主账源路径。</param>
/// <param name="RowShape">行形状（声明驱动；未注入 ⇒ 过渡默认形状）。</param>
/// <param name="Capture">单表采集策略（物理表名 → 策略；null = 未声明表，记覆盖缺口）。</param>
/// <param name="RowLedgerByTap">
/// 行级主账由提交出口（CommitFactSliceTap）承担 ⇒ 钩子只保留 DDL。
/// <para><c>capture=full</c> 仍表示「进主账」；主账写者由 <c>SliceLedger.Mode</c> 决定（本参数即该决定的投影），
/// 与 <c>capture=probe</c>（表级探针）是两条轴，禁混用同一词。</para>
/// </param>
/// <param name="DeclarationStatus">声明装配状态（Valid/Disabled/Invalid）。</param>
/// <param name="DeclarationError">Invalid 时的原因（可读；禁只留日志）。</param>
public sealed record SliceOptions(
    SliceMode Mode,
    int BulkRowThreshold,
    int AnchorEveryNCommits,
    SliceScopeCatalog Catalog,
    string? PrimarySourcePath = null,
    Func<string, SliceRowShape?>? RowShape = null,
    Func<string, SliceCaptureMode?>? Capture = null,
    bool RowLedgerByTap = false,
    SliceDeclarationStatus DeclarationStatus = SliceDeclarationStatus.Valid,
    string? DeclarationError = null)
{
    /// <summary>声明缺失时的显式禁用档（不捕获、不建表；可见化由调用方负责）。</summary>
    public static SliceOptions Disabled { get; } =
        new(SliceMode.Off, 0, 0, SliceScopeCatalog.Empty, DeclarationStatus: SliceDeclarationStatus.Disabled);

    /// <summary>声明非法时的显式禁用档（运行期仍关闭，但状态与原因可读）。</summary>
    public static SliceOptions Invalid(string reason) =>
        new(SliceMode.Off, 0, 0, SliceScopeCatalog.Empty,
            DeclarationStatus: SliceDeclarationStatus.Invalid,
            DeclarationError: reason);
}
