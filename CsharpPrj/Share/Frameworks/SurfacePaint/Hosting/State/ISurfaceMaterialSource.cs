#nullable enable

using Share.SurfacePaint.Materials;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 材质发布源（**只读端口**）：宿主按窗口实现；绘制侧只读当前整份发布，不碰进程级静态目录。
/// <para>未注入（<c>null</c>）⇒ 调用方回落 <see cref="SurfaceMaterialCatalog"/>，迁移期行为不变。</para>
/// </summary>
public interface ISurfaceMaterialSource
{
    /// <summary>本窗口当前的整份材质发布（不可变快照；未装配 ⇒ <see cref="SurfaceMaterialPublication.Empty"/>）。</summary>
    SurfaceMaterialPublication Materials { get; }
}
