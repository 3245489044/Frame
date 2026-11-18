#nullable enable

using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 宿主合成事实源（**只读端口**）：宿主按窗口实现；选层/渲染只读本窗口事实。
/// <para>未注入（<c>null</c>）⇒ 调用方回落进程级 <see cref="SurfaceHostFacts"/>，迁移期行为不变。</para>
/// </summary>
public interface ISurfaceHostFactSource
{
    /// <summary>本窗口默认槽事实快照。</summary>
    SurfaceHostFactsSnapshot Current { get; }

    /// <summary>本窗口指定载体/视图的事实快照（未登记 ⇒ 回落进程级，仍无 ⇒ 全显式不可用）。</summary>
    SurfaceHostFactsSnapshot CurrentFor(string? carrier, string? view);
}
