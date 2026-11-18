#nullable enable

using System.Collections.Generic;
using System.Drawing;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Materials;

/// <summary>
/// 材质目录的一次**完整发布**（替换语义）：null 字段 = 该面不存在。
/// <para>为什么必须是一整份快照：目录有六个相互关联的面（draw/property 容器目录、draw/property 族槽、
/// 两个全局回退）与一个页面底色。旧实现用多个 <c>Set*</c> 逐个写入，「哪些字段必须一起换」只能靠调用方纪律；
/// 装配顺序一变就会出现「draw 已换、property 还是旧档」的半换状态，且每个 Set 各 bump 一次代次。</para>
/// <para>本记录不含通道参数：发布 = 全量快照，两个装配点各自构造一份完整 <see cref="SurfaceMaterialPublication"/>。</para>
/// </summary>
/// <param name="Containers">绘制通道容器目录（容器键 → 槽 → 材质）。</param>
/// <param name="PropertyContainers">属性通道容器目录（已按能力降级）。</param>
/// <param name="FamilyDraw">绘制通道族槽目录（槽 → 材质）。</param>
/// <param name="FamilyProperty">属性通道族槽目录。</param>
/// <param name="Global">绘制通道全局回退材质。</param>
/// <param name="GlobalProperty">属性通道全局回退材质。</param>
/// <param name="PageBackground">页面底色（未上色背后的唯一兜底）。</param>
/// <param name="PropertyFrost">属性通道是否把窗口背板采样色作为磨砂底（声明 <c>property_frost</c>）。</param>
public sealed record SurfaceMaterialPublication(
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>? Containers,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, ResolvedMaterial>>? PropertyContainers,
    IReadOnlyDictionary<string, ResolvedMaterial>? FamilyDraw,
    IReadOnlyDictionary<string, ResolvedMaterial>? FamilyProperty,
    ResolvedMaterial? Global,
    ResolvedMaterial? GlobalProperty,
    Color? PageBackground,
    bool PropertyFrost = false)
{
    /// <summary>空发布（清空全部面；<see cref="SurfaceMaterialCatalog.Clear"/> 的唯一实现）。</summary>
    public static SurfaceMaterialPublication Empty { get; } =
        new(null, null, null, null, null, null, null);

    /// <summary>
    /// 本份发布是否含任何可绘制/可属性化的表面（与进程级目录的启用判据同一口径）。
    /// <para>窗口级发布用它回答「本窗口是否已装配材质」，不能再去读进程级静态目录。</para>
    /// </summary>
    public bool HasPublishedSurfaces
        => (Containers?.Count ?? 0) > 0
           || (PropertyContainers?.Count ?? 0) > 0
           || (FamilyProperty?.Count ?? 0) > 0
           || (FamilyDraw?.Count ?? 0) > 0
           || Global is not null
           || GlobalProperty is not null;
}
