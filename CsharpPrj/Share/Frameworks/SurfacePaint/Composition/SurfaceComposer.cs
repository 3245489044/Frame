#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Share.SurfacePaint.Carrier;

namespace Share.SurfacePaint.Composition;

/// <summary>合成层计数快照（诊断/测试的判据载体；只增，不做帧内差分）。</summary>
/// <param name="ComposeCalls">进入合成路径的 face 次数（脏区跳过不计）。</param>
/// <param name="CacheHits">命中缓存次数。</param>
/// <param name="CacheMisses">未命中次数。</param>
/// <param name="Produced">实际调用生产者产面的次数。</param>
/// <param name="SkippedByDirty">脏区裁剪跳过的新面次数（未产、未命中）。</param>
/// <param name="Invalidations">显式失效次数。</param>
public readonly record struct SurfaceComposeStats(
    long ComposeCalls,
    long CacheHits,
    long CacheMisses,
    long Produced,
    long SkippedByDirty,
    long Invalidations);

/// <summary>
/// 一帧的合成结果（与请求同序；<c>null</c> = 脏区裁剪下本拍不产该面，窗口保留旧像素）。
/// </summary>
/// <param name="Faces">逐目标 face（可空）。</param>
/// <param name="Fresh">本拍新产的 face 数。</param>
/// <param name="Reused">命中复用（含脏区外命中）的 face 数。</param>
/// <param name="SkippedByDirty">脏区外且无缓存、本拍不产的 face 数。</param>
public sealed record SurfaceComposeFrameResult(
    IReadOnlyList<SurfaceFace?> Faces,
    int Fresh,
    int Reused,
    int SkippedByDirty);

/// <summary>
/// 窗口级 face 修订/缓存器（一个窗口一个实例）：修订键 + 缓存 + 失效 + 脏区裁剪。
/// <para><b>生产入口裁决（X1）</b>：运行时唯一合成入口 = <see cref="Share.SurfacePaint.Hosting.SurfaceFrameComposer"/>
/// （逐卡交付与缓存由 <see cref="Share.SurfacePaint.Hosting.SurfaceCardFaceCache"/> 承担）。本类尚未接线，
/// 仅用于验证「修订键 + 缓存 + 失效」的结构判据，**不得**被当成已生效的第二入口。
/// 接线前不得与 <c>SurfaceFrameComposer</c> 同时对同一窗口产面。</para>
/// <para>像素生产经 <see cref="ISurfaceFaceProducer"/> 注入；本类不采样背板、不算模糊、不解析材质，
/// 因此「同修订直接复用」就是消除无效合成的唯一判据。</para>
/// <para>多窗口：实例按 WindowId 归属，<see cref="Compose"/> / <see cref="Invalidate"/>
/// 收到别的窗口一律显式失败（禁跨窗口串味）。DPI/尺寸变化仍是同一窗口，靠修订键自然失效。</para>
/// </summary>
public sealed class SurfaceComposer : ISurfaceComposer
{
    private readonly string _windowId;
    private readonly ISurfaceFaceProducer _producer;
    private readonly SurfaceFaceCache _cache;
    private long _composeCalls;
    private long _produced;
    private long _skippedByDirty;
    private long _invalidations;

    /// <summary>建一个窗口合成器。</summary>
    /// <param name="window">窗口作用域（只取 WindowId 作为归属；DPI/尺寸变化不换实例）。</param>
    /// <param name="producer">像素生产者（未命中时调用）。</param>
    /// <param name="capacity">face 缓存容量。</param>
    public SurfaceComposer(in WindowSurfaceKey window, ISurfaceFaceProducer producer, int capacity = 64)
        : this(window, producer, new SurfaceFaceCache(capacity))
    {
    }

    /// <summary>建一个窗口合成器（显式缓存；测试/共享用）。</summary>
    /// <param name="window">窗口作用域。</param>
    /// <param name="producer">像素生产者。</param>
    /// <param name="cache">face 缓存（必须与该窗口绑定；跨窗口复用缓存会串味）。</param>
    public SurfaceComposer(in WindowSurfaceKey window, ISurfaceFaceProducer producer, SurfaceFaceCache cache)
    {
        EnsureWindow(window);
        ArgumentNullException.ThrowIfNull(producer);
        ArgumentNullException.ThrowIfNull(cache);
        _windowId = window.WindowId;
        _producer = producer;
        _cache = cache;
    }

    /// <summary>所属窗口 id。</summary>
    public string WindowId => _windowId;

    /// <summary>face 缓存（诊断/测试只读；写入口只在本类与 Initialize 阶段）。</summary>
    public SurfaceFaceCache Cache => _cache;

    /// <summary>计数器快照。</summary>
    public SurfaceComposeStats Snapshot() => new(
        Interlocked.Read(ref _composeCalls),
        _cache.Hits,
        _cache.Misses,
        Interlocked.Read(ref _produced),
        Interlocked.Read(ref _skippedByDirty),
        Interlocked.Read(ref _invalidations));

    /// <inheritdoc />
    public SurfaceFace Compose(in SurfaceComposeRequest request) => ComposeCore(request, out _);

    /// <summary>
    /// 窗口级合成入口：按脏矩形裁剪，未相交且已缓存的 face 直接复用，未相交且无缓存的 face 本拍不产。
    /// <para>首帧（缓存为空）忽略脏区过滤：没有旧像素可保留时跳过会留洞。</para>
    /// </summary>
    /// <param name="requests">本拍需要的 face（与结果同序）。</param>
    /// <param name="dirtyPx">本拍脏矩形（像素；null/空 = 全量）。</param>
    public SurfaceComposeFrameResult ComposeFrame(
        IReadOnlyList<SurfaceComposeRequest> requests, SurfaceRectPx? dirtyPx = null)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var faces = new SurfaceFace?[requests.Count];
        var fresh = 0;
        var reused = 0;
        var skipped = 0;

        var filter = dirtyPx is { } dirty && !dirty.IsEmpty;
        if (filter && _cache.Count == 0) filter = false;

        for (var i = 0; i < requests.Count; i++)
        {
            var request = requests[i];
            SurfaceComposeRequest.Validate(request);
            EnsureSameWindow(request.Window);

            if (filter && !Intersects(request.Destination, dirtyPx!.Value))
            {
                var revision = SurfaceRevision.Compute(request);
                if (_cache.TryGet(new SurfaceFaceCache.Key(request.TargetKey, revision), out var cached))
                {
                    faces[i] = cached;
                    reused++;
                }
                else
                {
                    // 脏区外且没有可复用面：本拍不产，窗口该区域保留旧像素（首帧已被上方禁用过滤）。
                    skipped++;
                    Interlocked.Increment(ref _skippedByDirty);
                }

                continue;
            }

            faces[i] = ComposeCore(request, out var hit);
            if (hit) reused++;
            else fresh++;
        }

        return new SurfaceComposeFrameResult(faces, fresh, reused, skipped);
    }

    /// <inheritdoc />
    public void Invalidate(in WindowSurfaceKey window, SurfaceInvalidationScope scope)
    {
        EnsureSameWindow(window);
        _cache.Invalidate(scope);
        Interlocked.Increment(ref _invalidations);
    }

    /// <summary>取某目标的「上一张已知正确」face（resize 后新面就绪前的呈现保留）。</summary>
    public bool TryGetLastKnown(string targetKey, out SurfaceFace face)
        => _cache.TryGetLastKnown(targetKey, out face);

    private SurfaceFace ComposeCore(in SurfaceComposeRequest request, out bool hit)
    {
        SurfaceComposeRequest.Validate(request);
        EnsureSameWindow(request.Window);

        var revision = SurfaceRevision.Compute(request);
        var key = new SurfaceFaceCache.Key(request.TargetKey, revision);
        Interlocked.Increment(ref _composeCalls);

        if (_cache.TryGet(key, out var cached))
        {
            hit = true;
            return cached;
        }

        hit = false;
        var produced = _producer.Produce(request);
        if (!string.IsNullOrEmpty(produced.Window.WindowId) && !produced.Window.SameWindow(request.Window))
        {
            throw new InvalidOperationException(
                "surface-face-window-mismatch: producer=" + produced.Window.WindowId + " request=" + request.Window.WindowId);
        }

        // 修订身份由合成器单点盖章：生产者不得自造第二份。
        var face = produced with { Revision = revision, Window = request.Window };
        _cache.Store(key, face, request.BackdropDependent, request.NeedsBlur);
        Interlocked.Increment(ref _produced);
        return face;
    }

    private static void EnsureWindow(in WindowSurfaceKey window)
        => SurfaceComposeRequest.ValidateWindow(window);

    /// <summary>两像素矩形是否有正面积交集（共享矩形类型不提供该判据，本层自用不扩展共享类型）。</summary>
    private static bool Intersects(in SurfaceRectPx a, in SurfaceRectPx b)
        => !a.IsEmpty && !b.IsEmpty
           && b.X < a.X + a.Width && a.X < b.X + b.Width
           && b.Y < a.Y + a.Height && a.Y < b.Y + b.Height;

    private void EnsureSameWindow(in WindowSurfaceKey window)
    {
        if (!string.Equals(window.WindowId, _windowId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "surface-composer-window-mismatch: composer=" + _windowId + " request=" + window.WindowId,
                nameof(window));
        }
    }
}
