#nullable enable

using System;
using System.Collections.Generic;
using Share.SurfacePaint.Hosting;

namespace Share.Conversation.Rendering.Surface.Gather;

/// <summary>
/// 帧作用域共享槽（**每窗口一份，非静态**）：桥接同一轮聚拢内跨阶段的产物。
/// <para>为什么需要：producer 签名固定为 <c>(need, ct)</c>，<c>surface-decor</c> 必须同时读
/// <c>surface-plan</c> 的产物与 <c>surface-frame-input</c> 的几何。槽位单写者，写入顺序由声明 <c>deps</c> 保证。</para>
/// <para>纪律：每轮 <see cref="Reset"/> 后重新写入；禁止跨窗口/跨轮复用。</para>
/// </summary>
public sealed class SurfaceFrameContext
{
    private readonly object _gate = new();
    private SurfacePlanBundle _plan = SurfacePlanBundle.Empty;
    private SurfacePlanBundle? _planBuilt;
    private int _planBuilds;
    private IReadOnlyList<SurfaceCardGeometry> _cards = Array.Empty<SurfaceCardGeometry>();

    /// <summary>本轮计划产物（尚未生产 ⇒ <see cref="SurfacePlanBundle.Empty"/>）。</summary>
    public SurfacePlanBundle Plan
    {
        get { lock (_gate) { return _plan; } }
    }

    /// <summary>
    /// 本轮计划的实际构建次数（**同帧构建次数证据**）：正常恒为 1（无声明需求时为 0），&gt;1 即缓存被绕过。
    /// </summary>
    public int PlanBuildCount
    {
        get { lock (_gate) { return _planBuilds; } }
    }

    /// <summary>本轮采集到的卡片几何（尚未采集 ⇒ 空）。</summary>
    public IReadOnlyList<SurfaceCardGeometry> Cards
    {
        get { lock (_gate) { return _cards; } }
    }

    /// <summary>
    /// 取本帧唯一计划（**帧内一次构建**）：已构建 ⇒ 直接复用（空产物也算已构建，空 ≠ 未构建）；
    /// 未构建 ⇒ 调用 <paramref name="build"/> 一次并记账。
    /// <para>
    /// 供 <c>surface-plan</c> / <c>surface-degradations</c> 等多个 provider 共用：两者产出同一次构建的不同切片，
    /// 因此「每帧构建次数」与该帧的 need 数量无关。帧边界 = <see cref="Reset"/>（渲染器每拍入口调用）。
    /// </para>
    /// </summary>
    /// <param name="build">构建函数（仅本帧首次调用时执行）。</param>
    public SurfacePlanBundle PlanOnce(Func<SurfacePlanBundle> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        lock (_gate)
        {
            if (_planBuilt is not null) return _planBuilt;
            var plan = build() ?? SurfacePlanBundle.Empty;
            _planBuilt = plan;
            _plan = plan;
            _planBuilds++;
            return plan;
        }
    }

    /// <summary>写入卡片几何（单写者 = <c>surface-frame-input</c> 生产者）。</summary>
    /// <param name="cards">卡片几何。</param>
    public void SetCards(IReadOnlyList<SurfaceCardGeometry> cards)
    {
        lock (_gate) { _cards = cards ?? Array.Empty<SurfaceCardGeometry>(); }
    }

    /// <summary>每轮开始前清空（禁跨轮残留；同时把「已构建」标记与构建次数归零）。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _plan = SurfacePlanBundle.Empty;
            _planBuilt = null;
            _planBuilds = 0;
            _cards = Array.Empty<SurfaceCardGeometry>();
        }
    }
}
