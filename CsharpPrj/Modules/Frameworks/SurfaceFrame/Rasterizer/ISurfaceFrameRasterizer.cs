#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 帧执行器（L3）：只把 <see cref="SurfaceFaceDrawPlan"/> 的 step 翻成载体 API。
/// <para>执行器内禁止再判材质/档位/能力（INV-3）：能力不足已在 L2 降级为可兑现算子；
/// 未映射算子必须回传问题，不得静默丢步（INV-6 的可见前提）。</para>
/// </summary>
/// <typeparam name="TTarget">载体目标（GDI 目标 / CSS 规则集 / 引擎桥上下文）；本模块不引用具体载体。</typeparam>
public interface ISurfaceFrameRasterizer<in TTarget>
{
    /// <summary>按 plan 落笔一面。</summary>
    /// <param name="target">载体目标（由载体侧构造）。</param>
    /// <param name="face">面计划（Steps 已定序，执行器只按序翻译）。</param>
    SurfaceFrameRasterResult Rasterize(TTarget target, SurfaceFaceDrawPlan face);
}

/// <summary>
/// 一次执行结果（**可见化载体**）：落笔/丢弃计数 + 稳定问题码。
/// <para>丢弃非零意味着本执行器兑现不了该算子——调用方据此记账，禁当作正常态。</para>
/// </summary>
/// <param name="PaintedSteps">已落笔 step 数。</param>
/// <param name="DroppedSteps">未映射而丢弃的 step 数（≠0 ⇒ 必须记账）。</param>
/// <param name="Issues">问题码（稳定词，形如 <c>op-unmapped:Blur</c>）。</param>
public readonly record struct SurfaceFrameRasterResult(
    int PaintedSteps,
    int DroppedSteps,
    IReadOnlyList<string> Issues,
    int DelegatedSteps = 0)
{
    /// <summary>无落笔/无丢弃。</summary>
    public static readonly SurfaceFrameRasterResult Empty =
        new(0, 0, Array.Empty<string>());

    /// <summary>构造结果并冻结问题列表。</summary>
    /// <param name="painted">落笔数。</param>
    /// <param name="dropped">丢弃数。</param>
    /// <param name="issues">问题码。</param>
    /// <param name="delegated">已由 Border/Texture 等其他唯一出口负责的 step 数（不是丢弃）。</param>
    public static SurfaceFrameRasterResult Of(
        int painted, int dropped, IReadOnlyList<string>? issues, int delegated = 0)
        => new(painted, dropped, issues ?? Array.Empty<string>(), delegated);
}
