#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Modules.Frameworks.SurfaceFrame;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.FramePlan;

/// <summary>
/// 一帧的计划会话（**帧内单点构建**）：同一 `(卡, 后端, 背板事实)` 只构建一次；执行侧发布，诊断侧只读。
/// <para>为什么需要：计划原先在 CPU / Engine / 影子 / 合成前置闸各算一次（同一事实四份）。会话把
/// 「这份计划是谁算的」变成结构事实——键含后端与背板事实，跨后端不会互相污染；
/// 「诊断读执行结果」走 <see cref="TryLatest"/>，影子不再自算第二份。</para>
/// <para>生命周期 = 一帧：由合成入口创建并随请求携带，帧结束即丢弃（不做跨帧缓存，缓存键仍由帧指纹负责）。</para>
/// </summary>
public sealed class SurfaceFramePlanSession
{
    private readonly object _gate = new();
    private readonly Dictionary<
        (string Card, SurfaceBackendKind Kind, bool Sampled),
        (SurfaceFramePlan Plan, SurfaceMaterialFrameDocument? Document)> _plans = new();
    private readonly Dictionary<(string Card, SurfaceBackendKind Kind), SurfaceFramePlan> _latest = new();
    private readonly Dictionary<(string Card, SurfaceBackendKind Kind), SurfaceMaterialFrameDocument> _latestDocument = new();
    private readonly Dictionary<(string Card, SurfaceBackendKind Kind), SurfaceBackdropFact> _facts = new();
    private long _builds;
    private long _hits;
    private long _factPublishes;
    private long _factReuses;

    /// <summary>本帧实际构建次数（同键复用不计）。</summary>
    public long Builds => Interlocked.Read(ref _builds);

    /// <summary>本帧命中次数。</summary>
    public long Hits => Interlocked.Read(ref _hits);

    /// <summary>本帧背板事实首次发布次数（同卡同后端重复发布不计）。</summary>
    public long FactPublishes => Interlocked.Read(ref _factPublishes);

    /// <summary>本帧背板事实重复发布次数（可数：>0 说明调用方在多点重算同一事实）。</summary>
    public long FactReuses => Interlocked.Read(ref _factReuses);

    /// <summary>
    /// 发布本卡本后端的背板事实（**帧内单点**）：同键只保留首次发布值，返回已发布的值。
    /// <para>执行后端在解析像素源之后调用；影子/诊断只读 <see cref="TryFact"/>，不得自行发布。</para>
    /// </summary>
    /// <param name="cardKey">卡片键。</param>
    /// <param name="kind">后端类别。</param>
    /// <param name="fact">本面背板事实。</param>
    public SurfaceBackdropFact PublishFact(string cardKey, SurfaceBackendKind kind, SurfaceBackdropFact fact)
    {
        var key = (cardKey, kind);
        lock (_gate)
        {
            if (_facts.TryGetValue(key, out var published))
            {
                Interlocked.Increment(ref _factReuses);
                return published;
            }

            _facts[key] = fact;
            Interlocked.Increment(ref _factPublishes);
            return fact;
        }
    }

    /// <summary>读取本帧该卡该后端已发布的背板事实（未发布 ⇒ false）。</summary>
    /// <param name="cardKey">卡片键。</param>
    /// <param name="kind">后端类别。</param>
    /// <param name="fact">已发布事实。</param>
    public bool TryFact(string cardKey, SurfaceBackendKind kind, out SurfaceBackdropFact fact)
    {
        lock (_gate)
        {
            return _facts.TryGetValue((cardKey, kind), out fact);
        }
    }

    /// <summary>取本卡计划（能力由宿主合成事实协商；未命中则构建并发布）。</summary>
    /// <param name="request">本卡后端请求。</param>
    /// <param name="kind">将出像素的后端（键的一部分）。</param>
    /// <param name="backdropSampled">本面背板事实（键的一部分；后端各自给真值）。</param>
    /// <param name="composition">宿主合成能力。</param>
    public SurfaceFramePlan Plan(
        SurfaceBackendRequest request, SurfaceBackendKind kind, bool backdropSampled,
        SurfaceCompositionCapability composition)
        => PlanCore(
            request, kind, backdropSampled,
            () => SurfaceFramePlanRequestFactory.FromCard(
                request, composition, SurfaceFramePlanRequestFactory.BackdropFact(request, backdropSampled)));

    /// <summary>取本卡计划（能力集由调用方给出；未命中则构建并发布）。</summary>
    /// <param name="request">本卡后端请求。</param>
    /// <param name="kind">将出像素的后端（键的一部分）。</param>
    /// <param name="backdropSampled">本面背板事实（键的一部分）。</param>
    /// <param name="capability">算子能力集。</param>
    public SurfaceFramePlan Plan(
        SurfaceBackendRequest request, SurfaceBackendKind kind, bool backdropSampled,
        SurfaceOpCapability capability)
        => PlanCore(
            request, kind, backdropSampled,
            () => SurfaceFramePlanRequestFactory.FromCard(
                request, capability, SurfaceFramePlanRequestFactory.BackdropFact(request, backdropSampled)));

    /// <summary>
    /// 本帧该卡已发布的最新计划（**执行发布、诊断读取**；无执行结果 ⇒ false）。
    /// <para>不按背板事实区分：诊断要记录的是「实际执行的那一份」，而不是用另一套口径重算的旁证。</para>
    /// </summary>
    /// <param name="cardKey">卡片键。</param>
    /// <param name="kind">后端类别。</param>
    /// <param name="plan">已发布的计划。</param>
    public bool TryLatest(string cardKey, SurfaceBackendKind kind, out SurfaceFramePlan? plan)
    {
        lock (_gate)
        {
            return _latest.TryGetValue((cardKey, kind), out plan);
        }
    }

    /// <summary>读取与最新已执行计划同一次构建产生的完整材质文档。</summary>
    public bool TryLatestDocument(
        string cardKey, SurfaceBackendKind kind, out SurfaceMaterialFrameDocument? document)
    {
        lock (_gate)
        {
            return _latestDocument.TryGetValue((cardKey, kind), out document);
        }
    }

    private SurfaceFramePlan PlanCore(
        SurfaceBackendRequest request, SurfaceBackendKind kind, bool sampled, Func<SurfaceFramePlanRequest> build)
    {
        var key = (request.Card.Key, kind, sampled);
        var latestKey = (request.Card.Key, kind);
        lock (_gate)
        {
            if (_plans.TryGetValue(key, out var cached))
            {
                _latest[latestKey] = cached.Plan;
                if (cached.Document is not null)
                    _latestDocument[latestKey] = cached.Document;
                else
                    _latestDocument.Remove(latestKey);
                Interlocked.Increment(ref _hits);
                return cached.Plan;
            }

            // 构建放在锁内：保证同键在本帧内恰好构建一次（并发下也不产生第二份实例）。
            var planRequest = build();
            var created = SurfaceFramePlanner.Build(planRequest);
            SurfaceMaterialFrameDocument? document = null;
            if (created.Faces.Count > 0
                && SurfaceFrameRequestMaterialFacts.TryGet(planRequest, out var material, out var glass)
                && material is not null)
            {
                var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers);
                document = SurfaceMaterialFramePlanner.FromExecutedFace(
                    material, specs, BorderSpecProjection.Inspect(material), created, created.Faces[0],
                    glass, SurfaceFrameProjectionDecision.Gdi(material, sampled),
                    SurfaceMaterialCatalog.Revision);
            }
            if (document is not null)
                _latestDocument[latestKey] = document;
            else
                _latestDocument.Remove(latestKey);
            _plans[key] = (created, document);
            _latest[latestKey] = created;
            Interlocked.Increment(ref _builds);
            return created;
        }
    }
}
