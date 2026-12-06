using Share.DataSlice;
using UniversalWorkflowFramework.StorageFramework.Abstractions;

namespace DataCenter.Slice;

/// <summary>
/// 切面运行时根（装配点）：持有唯一捕获观察者与源声明；不建静态槽（DF8 单根）。
/// 宿主把 <see cref="Observers"/> 注入写 host 构造函数；切片引用经 <see cref="Mark"/> 登记。
/// </summary>
public sealed class SliceHost : IDisposable
{
    private readonly SliceCaptureObserver _observer;
    private readonly SliceScopeCatalog _catalog;
    private readonly string _primarySourcePath;

    public SliceHost(SliceOptions options, ISliceCauseSource? causeSource = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _catalog = options.Catalog;
        _observer = new SliceCaptureObserver(
            options.Mode,
            options.BulkRowThreshold,
            options.AnchorEveryNCommits,
            causeSource,
            _catalog.IsInScope,
            options.RowShape,
            options.Capture,
            options.RowLedgerByTap);

        _primarySourcePath = options.PrimarySourcePath
                             ?? _catalog.Sources.FirstOrDefault(s => string.Equals(s.State, "in", StringComparison.OrdinalIgnoreCase))?.RelativePath
                             ?? string.Empty;
        Mode = options.Mode;
        DeclarationStatus = options.DeclarationStatus;
        DeclarationError = options.DeclarationError;
    }

    public SliceMode Mode { get; }

    /// <summary>声明装配状态（Valid / Disabled / Invalid；读面可区分「没开」与「配错」）。</summary>
    public SliceDeclarationStatus DeclarationStatus { get; }

    /// <summary>Invalid 时的原因（其余状态为 null）。</summary>
    public string? DeclarationError { get; }

    /// <summary>注入写 host 的观察者列表（恰一个）。</summary>
    public IReadOnlyList<IWriteConnectionObserver> Observers => new[] { _observer };

    /// <summary>登记命名切片引用（边界命名由消费方组合；本层不解释 scope/name 语义）。</summary>
    public void Mark(string scope, string name) => _observer.Mark(_primarySourcePath, scope, name);

    /// <summary>引用落盘补写（边界处调用；失败在 shadow 下只记可见告警）。</summary>
    public bool TryFlushRefs() => _observer.TryFlushRefs(_primarySourcePath);

    public void Dispose() => _observer.Dispose();
}
