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
        _catalog = options.Catalog ?? SliceScopeCatalog.Default;
        _observer = new SliceCaptureObserver(
            options.Mode,
            options.BulkRowThreshold,
            options.AnchorEveryNCommits,
            causeSource,
            _catalog.IsInScope);

        _primarySourcePath = options.PrimarySourcePath
                             ?? _catalog.Sources.FirstOrDefault(s => string.Equals(s.State, "in", StringComparison.OrdinalIgnoreCase))?.RelativePath
                             ?? string.Empty;
        Mode = options.Mode;
    }

    public SliceMode Mode { get; }

    /// <summary>注入写 host 的观察者列表（恰一个）。</summary>
    public IReadOnlyList<IWriteConnectionObserver> Observers => new[] { _observer };

    public IReadOnlyCollection<string> AttachedSources => _observer.AttachedSources;

    /// <summary>登记命名切片引用（run/round/iter/cand 边界调用）。</summary>
    public void Mark(string scope, string name) => _observer.Mark(scope, name);

    /// <summary>run 边界：开始 / 结束。</summary>
    public void MarkRunStart(string runId) => Mark(SliceRefNames.RunScope, SliceRefNames.RunStart(runId));

    public void MarkRunEnd(string runId) => Mark(SliceRefNames.RunScope, SliceRefNames.RunEnd(runId));

    /// <summary>轮次边界：开始 / 结束。</summary>
    public void MarkRoundStart(string runId, int round) => Mark(SliceRefNames.RoundScope, SliceRefNames.RoundStart(runId, round));

    public void MarkRoundEnd(string runId, int round) => Mark(SliceRefNames.RoundScope, SliceRefNames.RoundEnd(runId, round));

    /// <summary>迭代边界：进入 / 终裁（终裁 = settle）。</summary>
    public void MarkIterationStart(string iterationId) => Mark(SliceRefNames.IterationScope, SliceRefNames.IterationStart(iterationId));

    public void MarkIterationSettle(string iterationId) => Mark(SliceRefNames.IterationScope, SliceRefNames.IterationSettle(iterationId));

    /// <summary>候选边界：应用前 / 验证后（B-P4 前置）。</summary>
    public void MarkCandidateBase(string candidateId) => Mark(SliceRefNames.CandidateScope, SliceRefNames.CandidateBase(candidateId));

    public void MarkCandidateResult(string candidateId) => Mark(SliceRefNames.CandidateScope, SliceRefNames.CandidateResult(candidateId));

    /// <summary>引用落盘补写（边界处调用；失败在 shadow 下只记可见告警）。</summary>
    public bool TryFlushRefs() => _observer.TryFlushRefs(_primarySourcePath);

    public void Dispose() => _observer.Dispose();
}
