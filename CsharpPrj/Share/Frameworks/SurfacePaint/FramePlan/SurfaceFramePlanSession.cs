#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Modules.Frameworks.SurfaceFrame;
using Share.SurfacePaint.Hosting;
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
    private readonly Dictionary<(string Card, SurfaceBackendKind Kind, bool Sampled), SurfaceFramePlan> _plans = new();
    private readonly Dictionary<(string Card, SurfaceBackendKind Kind), SurfaceFramePlan> _latest = new();
    private long _builds;
    private long _hits;

    /// <summary>本帧实际构建次数（同键复用不计）。</summary>
    public long Builds => Interlocked.Read(ref _builds);

    /// <summary>本帧命中次数。</summary>
    public long Hits => Interlocked.Read(ref _hits);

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

    private SurfaceFramePlan PlanCore(
        SurfaceBackendRequest request, SurfaceBackendKind kind, bool sampled, Func<SurfaceFramePlanRequest> build)
    {
        var key = (request.Card.Key, kind, sampled);
        lock (_gate)
        {
            if (_plans.TryGetValue(key, out var cached))
            {
                _latest[(request.Card.Key, kind)] = cached;
                Interlocked.Increment(ref _hits);
                return cached;
            }

            // 构建放在锁内：保证同键在本帧内恰好构建一次（并发下也不产生第二份实例）。
            var created = SurfaceFramePlanner.Build(build());
            _plans[key] = created;
            _latest[(request.Card.Key, kind)] = created;
            Interlocked.Increment(ref _builds);
            return created;
        }
    }
}
