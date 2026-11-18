#nullable enable

using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 计划 → 载体产物投影端口（替代机制侧对 <c>Share.Projection</c> 的直连）。
/// <para>实现留在载体侧（HTML / WinForms / Text / Headless）；机制只依赖本端口。</para>
/// </summary>
/// <typeparam name="TPlan">计划类型（机制侧 RenderPlan）。</typeparam>
/// <typeparam name="TArtifact">载体产物类型（null 产物 ⇒ 调用方可见化为空态）。</typeparam>
public interface ISurfacePlanProjector<in TPlan, out TArtifact>
{
    /// <summary>投影一次（纯函数；异常由实现转成可见失败，禁静默）。</summary>
    TArtifact? Project(TPlan plan);
}

/// <summary>
/// 卡片几何来源端口（替代机制侧对 <c>Share.SurfacePaint.Hosting</c> 的直连）。
/// <para>实现留在载体侧；机制只读只读集合，不持有几何类型。</para>
/// </summary>
/// <typeparam name="TCard">载体卡片几何类型。</typeparam>
public interface ISurfaceCardSource<out TCard>
{
    /// <summary>本轮采集到的卡片几何（尚未采集 ⇒ 空集合）。</summary>
    IReadOnlyList<TCard> Cards { get; }
}
