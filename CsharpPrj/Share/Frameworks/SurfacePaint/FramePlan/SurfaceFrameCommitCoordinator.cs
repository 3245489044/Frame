#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.SurfacePaint.FramePlan;

/// <summary>帧准备阶段的裁决。</summary>
public enum SurfaceFrameCommitStage
{
    /// <summary>通过准入，可以执行整批传输。</summary>
    Prepared = 0,

    /// <summary>内容与已提交帧相同，无需再次传输。</summary>
    Duplicate = 1,

    /// <summary>宿主帧号落后于已提交或正在提交的帧。</summary>
    Stale = 2,

    /// <summary>同一宿主帧号携带了不同内容，禁止覆盖既有身份。</summary>
    Conflict = 3,
}

/// <summary>帧传输后的总体结果。</summary>
public enum SurfaceFrameCommitKind
{
    Committed = 0,
    Unchanged = 1,
    Stale = 2,
    Conflict = 3,
    Failed = 4,
    Partial = 5,
}

/// <summary>单面提交状态；发布与实际上屏分开记录。</summary>
public enum SurfaceFaceCommitState
{
    Pending = 0,
    Presented = 1,
    Failed = 2,
    Skipped = 3,
}

/// <summary>单面传输回执。</summary>
public sealed record SurfaceFaceTransportResult(
    string FaceId,
    string? Fingerprint,
    SurfaceFaceCommitState State,
    string? Reason = null)
{
    /// <summary>面已由载体执行并呈现。</summary>
    public static SurfaceFaceTransportResult Presented(string faceId, string? fingerprint = null)
        => new(faceId, fingerprint, SurfaceFaceCommitState.Presented);

    /// <summary>面传输或执行失败。</summary>
    public static SurfaceFaceTransportResult Failed(string faceId, string reason)
        => new(faceId, null, SurfaceFaceCommitState.Failed, reason);

    /// <summary>面按合法槽级策略跳过（不等于旧帧或失败）。</summary>
    public static SurfaceFaceTransportResult Skipped(string faceId, string reason)
        => new(faceId, null, SurfaceFaceCommitState.Skipped, reason);
}

/// <summary>整批传输结果；Success=true 只表示通道接受整批，逐面失败仍由 Faces 表达。</summary>
public sealed record SurfaceFrameTransportResult(
    bool IsSuccess,
    string? Reason = null,
    IReadOnlyList<SurfaceFaceTransportResult>? Faces = null,
    bool IsStale = false)
{
    /// <summary>脚本到达时已有更新帧；不是传输失败，也不推进已提交水位。</summary>
    public static SurfaceFrameTransportResult Stale(string reason = "stale-frame")
        => new(false, reason, null, true);
    /// <summary>整批传输成功，可附带逐面执行回执。</summary>
    public static SurfaceFrameTransportResult Success(IReadOnlyList<SurfaceFaceTransportResult>? faces = null)
        => new(true, null, faces);

    /// <summary>整批传输失败；不得推进已提交水位。</summary>
    public static SurfaceFrameTransportResult Failure(string reason)
        => new(false, reason);
}

/// <summary>准备句柄；只有本次 Prepare 返回的句柄可以 Commit。</summary>
public sealed record SurfaceFramePrepareResult(
    SurfaceFrameCommitStage Kind,
    SurfaceFrameEnvelope? Frame,
    string? Reason = null,
    long TransactionId = 0,
    bool OrderByRevision = false)
{
    /// <summary>是否允许传输。</summary>
    public bool CanTransport => Kind == SurfaceFrameCommitStage.Prepared && Frame is not null;
}

/// <summary>逐面提交事实。</summary>
public sealed record SurfaceFaceCommitResult(
    string FaceId,
    string? Fingerprint,
    SurfaceFaceCommitState State,
    string? Reason);

/// <summary>整帧提交回执；窗口指纹与逐面身份同时保留。</summary>
public sealed record SurfaceFrameCommitResult(
    SurfaceFrameCommitKind Kind,
    long HostFrameId,
    string Fingerprint,
    string? Reason,
    IReadOnlyList<SurfaceFaceCommitResult> Faces)
{
    /// <summary>是否产生了可归因的新提交。</summary>
    public bool IsCommitted => Kind is SurfaceFrameCommitKind.Committed or SurfaceFrameCommitKind.Partial;
}

/// <summary>
/// 单写者的整帧提交协调器：帧号管新旧，指纹管幂等，逐面回执管真实落地。
/// <para>同一帧号只允许同一内容；失败不推进已提交水位，可原样重试。正在传输的更新帧会拒绝旧帧。
/// 它不负责窗口 OnPaint 对已发布快照的缓存重绘。</para>
/// </summary>
public sealed class SurfaceFrameCommitCoordinator
{
    private readonly object _gate = new();
    private readonly Dictionary<long, string> _identities = new();
    private readonly Dictionary<long, string> _contentIdentities = new();
    private long _committedHostFrameId = long.MinValue;
    private long _pendingHostFrameId = long.MinValue;
    private long _pendingTransactionId;
    private long _nextTransactionId;
    private string _committedFingerprint = string.Empty;
    private SurfaceFrameCommitResult? _latestResult;
    private long _committedRevision = long.MinValue;
    private long _pendingRevision = long.MinValue;

    /// <summary>最近一次成功整批提交的宿主帧号；尚无提交为 0。</summary>
    public long CommittedHostFrameId => Math.Max(0, _committedHostFrameId);

    /// <summary>最近一次已结算的整帧回执（含失败/陈旧状态与逐面呈现状态）。</summary>
    public SurfaceFrameCommitResult? LatestResult => _latestResult;

    /// <summary>为不改变材质帧身份的 tokens/parts 推送分配同源单调序列。</summary>
    public long NextSequence()
    {
        lock (_gate) return ++_nextTransactionId;
    }

    /// <summary>按内容 Revision 准备（HTML 等没有可信 HostFrameId 的载体）。</summary>
    public SurfaceFramePrepareResult PrepareContent(SurfaceFrameEnvelope frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            if (_contentIdentities.TryGetValue(frame.Revision, out var known)
                && !string.Equals(known, frame.Fingerprint, StringComparison.Ordinal))
                return new(SurfaceFrameCommitStage.Conflict, frame, "frame-revision-conflict");

            var newest = Math.Max(_committedRevision, _pendingRevision);
            if (frame.Revision < newest)
                return new(SurfaceFrameCommitStage.Stale, frame, "stale-frame");
            if (frame.Revision == _committedRevision
                && string.Equals(frame.Fingerprint, _committedFingerprint, StringComparison.Ordinal))
                return new(SurfaceFrameCommitStage.Duplicate, frame, "fingerprint-unchanged");
            if (frame.Revision == _pendingRevision && _pendingTransactionId > 0)
                return new(SurfaceFrameCommitStage.Prepared, frame, null, _pendingTransactionId, true);

            _contentIdentities[frame.Revision] = frame.Fingerprint ?? string.Empty;
            _pendingRevision = frame.Revision;
            _pendingTransactionId = ++_nextTransactionId;
            return new(SurfaceFrameCommitStage.Prepared, frame, null, _pendingTransactionId, true);
        }
    }

    /// <summary>准备整帧传输；不产生任何载体副作用。</summary>
    public SurfaceFramePrepareResult Prepare(SurfaceFrameEnvelope frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var fingerprint = frame.Fingerprint ?? string.Empty;
        lock (_gate)
        {
            if (_identities.TryGetValue(frame.HostFrameId, out var known)
                && !string.Equals(known, fingerprint, StringComparison.Ordinal))
            {
                return new(SurfaceFrameCommitStage.Conflict, frame, "frame-generation-conflict");
            }

            var newest = Math.Max(_committedHostFrameId, _pendingHostFrameId);
            if (frame.HostFrameId < newest)
                return new(SurfaceFrameCommitStage.Stale, frame, "stale-frame");

            if (frame.HostFrameId == _committedHostFrameId
                && string.Equals(fingerprint, _committedFingerprint, StringComparison.Ordinal))
                return new(SurfaceFrameCommitStage.Duplicate, frame, "fingerprint-unchanged");

            _identities[frame.HostFrameId] = fingerprint;
            _pendingHostFrameId = frame.HostFrameId;
            _pendingTransactionId = ++_nextTransactionId;
            return new(SurfaceFrameCommitStage.Prepared, frame, null, _pendingTransactionId);
        }
    }

    /// <summary>结算整批传输；成功后才推进已提交水位。</summary>
    public SurfaceFrameCommitResult Commit(
        SurfaceFramePrepareResult prepared, SurfaceFrameTransportResult transport)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(transport);
        if (prepared.Frame is null)
            return ResultOf(prepared.Kind == SurfaceFrameCommitStage.Duplicate
                ? SurfaceFrameCommitKind.Unchanged
                : prepared.Kind == SurfaceFrameCommitStage.Stale
                    ? SurfaceFrameCommitKind.Stale
                    : SurfaceFrameCommitKind.Conflict,
                null, prepared.Reason, Array.Empty<SurfaceFaceCommitResult>());

        var frame = prepared.Frame;
        var faces = MergeFaceResults(frame, transport.Faces);
        lock (_gate)
        {
            if (prepared.Kind != SurfaceFrameCommitStage.Prepared
                || _pendingTransactionId != prepared.TransactionId
                || (prepared.OrderByRevision
                    ? _pendingRevision != frame.Revision
                    : _pendingHostFrameId != frame.HostFrameId))
            {
                // 这是旧事务的晚到结算，只返回它自己的 Stale 回执；不得覆盖更新帧的 latest 诊断。
                return new SurfaceFrameCommitResult(
                    SurfaceFrameCommitKind.Stale, frame.HostFrameId, frame.Fingerprint,
                    "superseded-before-commit", faces);
            }

            if (!transport.IsSuccess)
            {
                if (prepared.OrderByRevision) _pendingRevision = long.MinValue;
                else _pendingHostFrameId = long.MinValue;
                _pendingTransactionId = 0;
                var rejected = new SurfaceFrameCommitResult(
                    transport.IsStale ? SurfaceFrameCommitKind.Stale : SurfaceFrameCommitKind.Failed,
                    frame.HostFrameId, frame.Fingerprint,
                    transport.Reason ?? (transport.IsStale ? "stale-frame" : "frame-transport-failed"), faces);
                _latestResult = rejected;
                return rejected;
            }

            _committedFingerprint = frame.Fingerprint ?? string.Empty;
            if (prepared.OrderByRevision)
            {
                _committedRevision = frame.Revision;
                _pendingRevision = long.MinValue;
            }
            else
            {
                _committedHostFrameId = frame.HostFrameId;
                _pendingHostFrameId = long.MinValue;
            }

            _pendingTransactionId = 0;
            var failed = faces.Count(face => face.State == SurfaceFaceCommitState.Failed);
            var result = new SurfaceFrameCommitResult(
                failed > 0 ? SurfaceFrameCommitKind.Partial : SurfaceFrameCommitKind.Committed,
                frame.HostFrameId, frame.Fingerprint, failed > 0 ? "face-present-failed" : null, faces);
            _latestResult = result;
            return result;
        }
    }

    /// <summary>
    /// 回填单个真实执行面结果；返回新的不可变整帧回执，供多控件并行重绘后整体替换。
    /// <para>未报告的面保持 Pending；任何 Failed 都会让总体为 Partial（整批已发布但部分面失败）。
    /// 非 Committed/Partial 回执或旧帧不会覆盖协调器的最新结果。</para>
    /// </summary>
    public SurfaceFrameCommitResult RecordFace(
        SurfaceFrameCommitResult current, SurfaceFaceTransportResult update)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(update);
        lock (_gate)
        {
            // 只有已接受的整批提交才能接收逐面回执。Failed/Stale/Conflict 没有有效事务，
            // 晚到的 OnPaint 成功不得把整帧改写成 Committed。
            if (current.Kind is not (SurfaceFrameCommitKind.Committed or SurfaceFrameCommitKind.Partial))
                return current;

            // 并发 Paint 可能持有同一个旧 current；以协调器内最新回执为基底，避免后写覆盖先回传的其他面。
            var isLatest = _latestResult is not null
                && _latestResult.HostFrameId == current.HostFrameId
                && string.Equals(_latestResult.Fingerprint, current.Fingerprint, StringComparison.Ordinal);
            // 旧快照的正常重绘只更新自己的不可变回执；不得借用或覆盖更新帧的 latest 结果。
            var baseline = isLatest ? _latestResult! : current;
            var faces = baseline.Faces.Select(face => string.Equals(face.FaceId, update.FaceId, StringComparison.Ordinal)
                ? new SurfaceFaceCommitResult(update.FaceId,
                    update.Fingerprint ?? face.Fingerprint, update.State, update.Reason)
                : face).ToArray();
            if (!faces.Any(face => string.Equals(face.FaceId, update.FaceId, StringComparison.Ordinal)))
            {
                faces = faces.Append(new SurfaceFaceCommitResult(update.FaceId, update.Fingerprint,
                    update.State, update.Reason)).ToArray();
            }

            var failed = faces.Count(face => face.State == SurfaceFaceCommitState.Failed);
            var updated = current with
            {
                Kind = failed > 0 ? SurfaceFrameCommitKind.Partial : SurfaceFrameCommitKind.Committed,
                Reason = failed > 0 ? "face-present-failed" : null,
                Faces = faces,
            };
            if (isLatest) _latestResult = updated;
            return updated;
        }
    }

    private static IReadOnlyList<SurfaceFaceCommitResult> MergeFaceResults(
        SurfaceFrameEnvelope frame, IReadOnlyList<SurfaceFaceTransportResult>? received)
    {
        var byId = received?
            .GroupBy(face => face.FaceId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal)
            ?? new Dictionary<string, SurfaceFaceTransportResult>(StringComparer.Ordinal);
        var results = new List<SurfaceFaceCommitResult>(frame.Faces.Count);
        foreach (var face in frame.Faces)
        {
            var faceId = face.Face.CardKey.Length > 0 ? face.Face.CardKey : face.Slot;
            if (byId.TryGetValue(faceId, out var outcome))
            {
                results.Add(new(faceId, outcome.Fingerprint ?? face.LayerHash, outcome.State, outcome.Reason));
            }
            else
            {
                results.Add(new(faceId, face.LayerHash, SurfaceFaceCommitState.Pending, "face-result-unreported"));
            }
        }

        return results;
    }

    private static SurfaceFrameCommitResult ResultOf(
        SurfaceFrameCommitKind kind,
        SurfaceFrameEnvelope? frame,
        string? reason,
        IReadOnlyList<SurfaceFaceCommitResult> faces)
        => new(kind, frame?.HostFrameId ?? 0, frame?.Fingerprint ?? string.Empty, reason, faces);
}
