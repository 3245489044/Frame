#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 载体能力集（**数据表**，不是 <c>if (material == …)</c> 分支）：可用算子 + 降级表 + 是否可采样背板。
/// <para>L2 计划阶段据此把不可兑现算子降级为可兑现算子并记原因；执行器不得再做能力判断（INV-6）。</para>
/// </summary>
public sealed class SurfaceOpCapability
{
    private readonly List<SurfaceDrawOp> _available;
    private readonly Dictionary<SurfaceDrawOp, SurfaceDrawOp> _fallbacks;
    private readonly bool _supportsBackdrop;

    /// <summary>构造能力集（可用算子按声明序；降级表键为不可兑现算子）。</summary>
    /// <param name="availableOps">该载体可兑现的算子。</param>
    /// <param name="fallbacks">降级表（不可兑现算子 → 可兑现算子；缺项 ⇒ 该算子只能丢弃）。</param>
    /// <param name="supportsBackdrop">是否可采样背板（关 ⇒ 模糊类算子必须先降级）。</param>
    public SurfaceOpCapability(
        IReadOnlyList<SurfaceDrawOp> availableOps,
        IReadOnlyDictionary<SurfaceDrawOp, SurfaceDrawOp>? fallbacks = null,
        bool supportsBackdrop = true)
    {
        ArgumentNullException.ThrowIfNull(availableOps);
        _available = new List<SurfaceDrawOp>(availableOps.Count);
        for (var i = 0; i < availableOps.Count; i++)
        {
            var op = availableOps[i];
            if (!SurfaceDrawOpVocabulary.IsDefined(op))
            {
                throw new ArgumentOutOfRangeException(nameof(availableOps), op, "能力集内出现词表外算子（INV-2）。");
            }

            if (!_available.Contains(op)) _available.Add(op);
        }

        _fallbacks = new Dictionary<SurfaceDrawOp, SurfaceDrawOp>();
        if (fallbacks is not null)
        {
            foreach (var pair in fallbacks)
            {
                if (!SurfaceDrawOpVocabulary.IsDefined(pair.Key) || !SurfaceDrawOpVocabulary.IsDefined(pair.Value))
                {
                    throw new ArgumentOutOfRangeException(nameof(fallbacks), pair.Key, "降级表内出现词表外算子（INV-2）。");
                }

                _fallbacks[pair.Key] = pair.Value;
            }
        }

        _supportsBackdrop = supportsBackdrop;
    }

    /// <summary>可用算子（固定序）。</summary>
    public IReadOnlyList<SurfaceDrawOp> AvailableOps => _available;

    /// <summary>是否可采样背板。</summary>
    public bool SupportsBackdrop => _supportsBackdrop;

    /// <summary>全算子（载体能力完整）。</summary>
    public static readonly SurfaceOpCapability Full = new(SurfaceDrawOpVocabulary.Ordered);

    /// <summary>
    /// 背板缺失回退表（**唯一声明**）：需要背板像素的算子换手段，两者仍可见。
    /// <para>属计划级策略；<see cref="SurfaceOpCapability.NoBackdrop"/> 与 Planner 共用本表，
    /// 不得各存一份（两份表一旦漂移，同一材质在两个载体上会得到不同降级）。</para>
    /// </summary>
    public static readonly IReadOnlyDictionary<SurfaceDrawOp, SurfaceDrawOp> BackdropFallbacks =
        new Dictionary<SurfaceDrawOp, SurfaceDrawOp>
        {
            [SurfaceDrawOp.Blur] = SurfaceDrawOp.Tint,
            [SurfaceDrawOp.Image] = SurfaceDrawOp.Overlay,
        };

    /// <summary>无背板能力：模糊→染色、位图→覆盖（两者仍可见，禁静默丢步）。</summary>
    public static readonly SurfaceOpCapability NoBackdrop = new(
        WithoutBackdropOps(), BackdropFallbacks, supportsBackdrop: false);

    /// <summary>零能力（载体不能自绘）：任何算子都不可兑现。</summary>
    public static readonly SurfaceOpCapability None = new(
        Array.Empty<SurfaceDrawOp>(), supportsBackdrop: false);

    /// <summary>该算子是否可直接兑现。</summary>
    /// <param name="op">算子。</param>
    public bool Supports(SurfaceDrawOp op) => _available.Contains(op);

    /// <summary>取降级目标（目标本身必须在可用集内；否则视为无降级）。</summary>
    /// <param name="op">不可兑现算子。</param>
    /// <param name="fallback">降级目标。</param>
    public bool TryFallback(SurfaceDrawOp op, out SurfaceDrawOp fallback)
    {
        fallback = default;
        if (!_fallbacks.TryGetValue(op, out var target)) return false;
        if (!_available.Contains(target)) return false;
        fallback = target;
        return true;
    }

    /// <summary>
    /// 能力协商（**唯一入口**）：仅依据宿主声明的合成能力位，不读材质名。
    /// </summary>
    /// <param name="supportsBackdrop">是否可采样背板（窗口/桌面/分层合成）。</param>
    /// <param name="supportsOwnerDraw">宿主是否允许载体自绘。</param>
    public static SurfaceOpCapability Of(bool supportsBackdrop, bool supportsOwnerDraw)
        => !supportsOwnerDraw ? None : supportsBackdrop ? Full : NoBackdrop;

    private static SurfaceDrawOp[] WithoutBackdropOps()
    {
        var available = new List<SurfaceDrawOp>(SurfaceDrawOpVocabulary.Count);
        for (var i = 0; i < SurfaceDrawOpVocabulary.Count; i++)
        {
            var op = SurfaceDrawOpVocabulary.Ordered[i];
            if (op is SurfaceDrawOp.Blur or SurfaceDrawOp.Image) continue;
            available.Add(op);
        }

        return available.ToArray();
    }
}
