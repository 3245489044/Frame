#nullable enable

using System;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 角色语义的**唯一判定点**（表驱动）：角色决定「是否产面」与「能不能承载装饰」。
/// <para>为什么需要：旧实现把「槽 + 父链深度」写成 Gather 里的 if-chain，且 nested/leaf 槽在档里没有映射，
/// 于是未声明容器回落到采集槽 ⇒ 每层容器各得一张完整卡（层叠的第一主因）。</para>
/// <para>本类只做纯映射：输入是结构事实（槽名、深度），输出是角色与能力判定；不读控件类型、不读材质。</para>
/// </summary>
public static class SurfaceRolePolicy
{
    /// <summary>结构宿主（SplitContainer/SplitterPanel）：不产面，边界交给平台/帧宿主。</summary>
    public const string Host = "host";

    /// <summary>内容卡：完整材质面（fill/edge/ring/shadow/chrome 由材质声明决定）。</summary>
    public const string Card = "card";

    /// <summary>区域容器：只保留单层区域底色，不承接环/投影/模糊。</summary>
    public const string Region = "region";

    /// <summary>嵌套容器：继承父面（不产面）。</summary>
    public const string Nested = "nested";

    /// <summary>叶子/行/属性面：继承父面（不产面）。</summary>
    public const string Leaf = "leaf";

    /// <summary>流式容器：继承父面（不产面）。</summary>
    public const string Stream = "stream";

    /// <summary>覆盖层：产面（覆盖语义由调用方声明）。</summary>
    public const string Overlay = "overlay";

    /// <summary>未声明角色（叶子/兜底）：产面，沿用材质声明。</summary>
    public const string Face = "face";

    /// <summary>
    /// 槽名 + 父链深度 → 角色（未声明容器的兜底派生）。
    /// <para>声明了容器角色的（<c>SurfacePlanBundle.DescribeCard</c> 命中）优先，不到这里。</para>
    /// </summary>
    /// <param name="slot">采集期材质槽（结构事实）。</param>
    /// <param name="depth">父链深度（不含窗体）。</param>
    public static string Of(string? slot, int depth)
    {
        // 未声明槽（空/空白）= 未知容器：继承父面（不产面），不得回落成完整卡（ANTI-DUPLICATED-IMPLEMENTATION 的层叠主因）。
        if (string.IsNullOrWhiteSpace(slot)) return Nested;
        var key = slot!.Trim().ToLowerInvariant();
        if (string.Equals(key, SurfaceSlotNames.HostSurface, StringComparison.Ordinal)) return Host;
        if (string.Equals(key, SurfaceSlotNames.NestedSurface, StringComparison.Ordinal)) return Nested;
        if (string.Equals(key, SurfaceSlotNames.LeafSurface, StringComparison.Ordinal)) return Leaf;
        if (string.Equals(key, SurfaceSlotNames.StreamSurface, StringComparison.Ordinal)) return Stream;
        if (string.Equals(key, SurfaceSlotNames.OverlaySurface, StringComparison.Ordinal)) return Overlay;
        if (string.Equals(key, SurfaceSlotNames.RegionSurface, StringComparison.Ordinal)) return Region;
        if (string.Equals(key, SurfaceSlotNames.SidebarSurface, StringComparison.Ordinal)
            || string.Equals(key, SurfaceSlotNames.ComposerSurface, StringComparison.Ordinal))
            return Region;
        // 属性面/叶子槽：像素由属性通道或父面承接，不另产整卡（避免每控件一张卡）。
        if (string.Equals(key, SurfaceSlotNames.ControlFace, StringComparison.Ordinal)
            || string.Equals(key, SurfaceSlotNames.ControlSurface, StringComparison.Ordinal)
            || string.Equals(key, SurfaceSlotNames.RowSurface, StringComparison.Ordinal)
            || string.Equals(key, SurfaceSlotNames.RowHover, StringComparison.Ordinal))
            return Leaf;
        if (string.Equals(key, SurfaceSlotNames.PanelSurface, StringComparison.Ordinal))
            return depth > 0 ? Region : Card;
        return Face;
    }

    /// <summary>
    /// 本角色是否产面（**面所有权判据**）。
    /// <para>host / nested / leaf / stream 恒不产面：它们只是结构或子区域，像素由父面或页场承接。</para>
    /// </summary>
    /// <param name="role">角色名（大小写不敏感）。</param>
    public static bool PaintsFace(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return false;
        var key = role!.Trim().ToLowerInvariant();
        return !(string.Equals(key, Host, StringComparison.Ordinal)
                 || string.Equals(key, Nested, StringComparison.Ordinal)
                 || string.Equals(key, Leaf, StringComparison.Ordinal)
                 || string.Equals(key, Stream, StringComparison.Ordinal));
    }

    /// <summary>
    /// 子面是否需要让出祖先进位（父面有边界 ⇒ 子面裁剪到父内容区）。
    /// <para>与 <see cref="PaintsFace"/> 同源：不产面的祖先没有可被覆盖的边界。</para>
    /// </summary>
    /// <param name="role">角色名。</param>
    public static bool ReservesContentInset(string? role) => PaintsFace(role);
}
