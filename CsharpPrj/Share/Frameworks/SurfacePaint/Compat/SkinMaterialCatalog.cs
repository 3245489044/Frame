#nullable enable

using System.Collections.Generic;
using System.Drawing;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Materials;

namespace Share.SurfacePaint.Compat;

/// <summary>
/// 材质目录（宿主兼容门面）：实现单源 = <see cref="SurfaceMaterialCatalog"/>。
/// <para>**只读转发 + 清空**：写入入口只有 <see cref="SurfaceMaterialCatalog.Publish"/>（整份快照），
/// 本门面不再暴露逐面 <c>Set*</c>——逐面写会留下「draw 已换、property 还是旧档」的半换状态，
/// 且会把一次换档拆成多次可观察状态（Revision 多次自增）。</para>
/// </summary>
public static class SkinMaterialCatalog
{
    /// <summary>按材质槽取族级属性通道材质。</summary>
    public static ResolvedMaterial? FamilyProperty(string? slot) => SurfaceMaterialCatalog.FamilyProperty(slot);

    /// <summary>按材质槽取族级绘制通道材质。</summary>
    public static ResolvedMaterial? FamilyDraw(string? slot) => SurfaceMaterialCatalog.FamilyDraw(slot);

    /// <summary>清空目录。</summary>
    public static void Clear() => SurfaceMaterialCatalog.Clear();

    /// <summary>页面底色。</summary>
    public static Color? PageBackground => SurfaceMaterialCatalog.PageBackground;

    /// <summary>设置页面底色。</summary>
    public static void SetPageBackground(Color? color) => SurfaceMaterialCatalog.SetPageBackground(color);

    /// <summary>全局回退材质（绘制通道）。</summary>
    public static ResolvedMaterial? Global => SurfaceMaterialCatalog.Global;

    /// <summary>全局回退材质（属性通道）。</summary>
    public static ResolvedMaterial? GlobalProperty => SurfaceMaterialCatalog.GlobalProperty;

    /// <summary>设置全局回退材质。</summary>
    public static void SetGlobal(ResolvedMaterial? material) => SurfaceMaterialCatalog.SetGlobal(material);

    /// <summary>设置属性通道全局回退材质。</summary>
    public static void SetGlobalProperty(ResolvedMaterial? material) => SurfaceMaterialCatalog.SetGlobalProperty(material);

    /// <summary>按容器键取材质（绘制通道）。</summary>
    public static IReadOnlyDictionary<string, ResolvedMaterial>? For(string? key) => SurfaceMaterialCatalog.For(key);

    /// <summary>按容器键取材质（属性通道）。</summary>
    public static IReadOnlyDictionary<string, ResolvedMaterial>? ForProperty(string? key)
        => SurfaceMaterialCatalog.ForProperty(key);

    /// <summary>当前目录快照。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> Snapshot
        => SurfaceMaterialCatalog.Snapshot;

    /// <summary>属性通道目录快照。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>> SnapshotProperty
        => SurfaceMaterialCatalog.SnapshotProperty;

    /// <summary>目录条目数。</summary>
    public static int Count => SurfaceMaterialCatalog.Count;

    /// <summary>目录代次（U-2 前置事实单源；任一通道发布即递增）。</summary>
    public static long Revision => SurfaceMaterialCatalog.Revision;

    /// <summary>进程内是否已发布任何可绘制/可属性化的表面（启用判据单源）。</summary>
    public static bool HasPublishedSurfaces => SurfaceMaterialCatalog.HasPublishedSurfaces;
}
