#nullable enable

using System;
using System.Collections.Generic;
using Share.SurfacePaint.FramePlan;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 窗口帧快照存储（每窗口最新 + 上一代）：供绘制期间旧代仍可安全引用。
/// <para>所有权：快照内的引擎位图由帧泵持有（借用），本存储只管理引用，不 Dispose 借用帧。</para>
/// <para>零宿主依赖（不引 Share.Composition）：存储语义自足，Form 宿主可再包一层。</para>
/// </summary>
public sealed class SurfaceFrameStore
{
    private readonly Dictionary<string, SurfaceFrameSnapshot> _latest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SurfaceFrameSnapshot> _previous = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly Dictionary<string, SurfaceFrameCommitCoordinator> _commitCoordinators =
        new(StringComparer.Ordinal);
    private long _published;
    private long _released;

    /// <summary>发布次数（诊断）。</summary>
    public long Published => System.Threading.Volatile.Read(ref _published);

    /// <summary>释放次数（诊断）。</summary>
    public long Released => System.Threading.Volatile.Read(ref _released);

    /// <summary>最新快照（未生产 ⇒ null）。</summary>
    public SurfaceFrameSnapshot? Read(string windowId)
    {
        if (string.IsNullOrWhiteSpace(windowId)) return null;
        lock (_gate)
        {
            return _latest.TryGetValue(windowId, out var snapshot) ? snapshot : null;
        }
    }

    /// <summary>
    /// 读取最新快照并给出**接管裁决**（三条件唯一判定：产图 / 卡面齐全 / 落笔同代）。
    /// <para>落笔侧不得再用 <see cref="SurfaceFrameSnapshot.HasContent"/> 自行推断「能不能贴」——
    /// 那会把「落后代」与「无图」压成同一件事。</para>
    /// </summary>
    /// <param name="windowId">窗口 id。</param>
    /// <param name="pinnedGeneration">落笔侧钉住的代次（当期性判据）。</param>
    /// <param name="hasOpportunity">本拍是否真的有一次可判定的上屏机会。</param>
    public SurfacePresentVerdict ReadVerdict(
        string windowId, long pinnedGeneration, bool hasOpportunity = true)
        => SurfacePresentVerdict.Evaluate(Read(windowId), pinnedGeneration, hasOpportunity);

    /// <summary>发布新快照：旧最新转为「上一代」，更早代直接丢弃引用（借用位图由泵释放）。</summary>
    public SurfaceFramePrepareResult Publish(SurfaceFrameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SurfaceFramePrepareResult admission;
        lock (_gate)
        {
            if (!_commitCoordinators.TryGetValue(snapshot.WindowId, out var coordinator))
            {
                coordinator = new SurfaceFrameCommitCoordinator();
                _commitCoordinators[snapshot.WindowId] = coordinator;
            }

            // 只裁决“新快照发布”；不触碰 latest/previous，因此迟到帧不会妨碍窗口重绘上一张正确图。
            admission = coordinator.Prepare(snapshot.ToEnvelope());
            if (admission.Kind is SurfaceFrameCommitStage.Stale or SurfaceFrameCommitStage.Conflict)
            {
                snapshot.Commit = new SurfaceFrameCommitResult(
                    admission.Kind == SurfaceFrameCommitStage.Stale
                        ? SurfaceFrameCommitKind.Stale
                        : SurfaceFrameCommitKind.Conflict,
                    snapshot.Generation, snapshot.Fingerprint, admission.Reason,
                    Array.Empty<SurfaceFaceCommitResult>());
                return admission;
            }

            if (_latest.TryGetValue(snapshot.WindowId, out var current))
            {
                if (_previous.TryGetValue(snapshot.WindowId, out var older)) older.ReleaseFrames();
                _previous[snapshot.WindowId] = current;
            }

            _latest[snapshot.WindowId] = snapshot;
            snapshot.Commit = admission.Kind == SurfaceFrameCommitStage.Duplicate
                ? coordinator.LatestResult is { } previous
                    ? previous with { Kind = SurfaceFrameCommitKind.Unchanged, Reason = admission.Reason }
                    : new SurfaceFrameCommitResult(SurfaceFrameCommitKind.Unchanged,
                        snapshot.Generation, snapshot.Fingerprint, admission.Reason,
                        Array.Empty<SurfaceFaceCommitResult>())
                : coordinator.Commit(admission, SurfaceFrameTransportResult.Success());
            snapshot.CommitRecorder = coordinator.RecordFace;
        }

        System.Threading.Interlocked.Increment(ref _published);
        return admission;
    }

    /// <summary>消费完成后释放早于 <paramref name="generation"/> 的上一代引用（幂等）。</summary>
    public bool Release(string windowId, long generation)
    {
        if (string.IsNullOrWhiteSpace(windowId)) return false;
        lock (_gate)
        {
            if (!_previous.TryGetValue(windowId, out var previous)) return false;
            if (previous.Generation >= generation) return false;
            _previous.Remove(windowId);
            previous.ReleaseFrames();
        }

        System.Threading.Interlocked.Increment(ref _released);
        return true;
    }

    /// <summary>清空（卸载/测试）：当前代与上一代引用一并丢弃，避免卸载后仍读到旧帧。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            foreach (var snapshot in _latest.Values) snapshot.ReleaseFrames();
            foreach (var snapshot in _previous.Values) snapshot.ReleaseFrames();
            _latest.Clear();
            _previous.Clear();
            _commitCoordinators.Clear();
        }
    }
}
