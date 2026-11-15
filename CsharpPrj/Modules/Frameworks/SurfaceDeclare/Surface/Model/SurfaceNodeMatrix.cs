#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 一条可见边的归属（INV-2：恰一个 owner）。
/// <para>为什么需要：旧实现由「族 EdgeMode / 角色 / 通道能力」三处各推一次，
/// 同一控件因此可能同时有边与无边（07 B1/B2/B3）。本枚举是**唯一取值域**。</para>
/// </summary>
public enum SurfaceEdgeOwner
{
    /// <summary>面自身材质描边（owner-draw 的 stroke 层）。</summary>
    Self = 0,

    /// <summary>祖先/边框宿主补 1px 内衬边（<see cref="SurfaceFrameEdgePainter"/> 路径）。</summary>
    Ancestor = 1,

    /// <summary>平台原生绘制（本栈不承诺）。</summary>
    Platform = 2,

    /// <summary>显式无边（声明层已裁决「本槽不画边」）。</summary>
    None = 3,
}

/// <summary>
/// 一个控件区域的像素归属（INV-1：恰一个写者）。
/// <para>写者互斥由本列保证：绘制会话 / 属性投影 / 平台原生，三者只读同一列。</para>
/// </summary>
public enum SurfaceRenderOwner
{
    /// <summary>窗口帧合成器产出的卡片面（贴图路径）。</summary>
    Composer = 0,

    /// <summary>属性通道投影（<c>Control.BackColor</c> 等）。</summary>
    Property = 1,

    /// <summary>平台原生绘制（本栈不写像素）。</summary>
    Platform = 2,
}

/// <summary>
/// 矩阵行：一个材质槽的**完整裁决**（角色 / 边归属 / 像素归属）。
/// <para><see cref="Role"/> 与 <see cref="PaintsFace"/> 同源：后者由前者投影，
/// 结构上不再可能出现「契约说有面、角色策略说没面」（D1）。</para>
/// </summary>
/// <param name="Slot">唯一键（<see cref="SurfaceSlotNames"/>）。</param>
/// <param name="Role">角色（<see cref="SurfaceRolePolicy"/> 常量）。</param>
/// <param name="EdgeOwner">边归属。</param>
/// <param name="RenderOwner">像素归属。</param>
public sealed record SurfaceNodeDecision(
    string Slot,
    string Role,
    SurfaceEdgeOwner EdgeOwner,
    SurfaceRenderOwner RenderOwner)
{
    /// <summary>本行是否产面（由角色投影，禁止第二处再判）。</summary>
    public bool PaintsFace => SurfaceNodeMatrix.PaintsFaceOfRole(Role);

    /// <summary>边归属的旧载体投影（族声明 / 边框宿主仍读 <see cref="SurfaceEdgeMode"/>）。</summary>
    public SurfaceEdgeMode EdgeMode => SurfaceNodeMatrix.EdgeModeOf(EdgeOwner);

    /// <summary>材质槽 = 槽本身（禁止再映射到别的槽，D2）。</summary>
    public string MaterialSlot => Slot;
}

/// <summary>
/// 表面节点裁决矩阵（**唯一裁决点**）：槽（+ 层级）→ 角色 / 边归属 / 像素归属。
/// <para>为什么需要：同一个问题「这个控件要不要自己的面 / 谁画它的边 / 像素从哪来」
/// 旧实现由 ①控件族表 ②角色策略 ③能力词表 ④载体绘制路径各自回答，结论是否一致靠运气（09 号方案 §0）。</para>
/// <para>本表是**结构事实**（槽名 + 层级为输入），不读控件类型、不读材质、不读执行者叙述；
/// 所有消费方（角色投影 / 合成期装饰 / 绘制会话 / 属性投影 / 边框宿主）只读本表。</para>
/// <para>层级只对 <c>panel_surface</c> 有意义（根 = 卡片，嵌套 = 区域），其余槽与层级无关；
/// 该维度替代旧的「槽 + 父链深度」隐式派生（<see cref="SurfaceRolePolicy.Of"/> 已收口到这里）。</para>
/// </summary>
public static class SurfaceNodeMatrix
{
    /// <summary>根层（不在任何已声明容器内）。</summary>
    public const string Root = "root";

    /// <summary>嵌套层（位于已声明容器内）。</summary>
    public const string Nested = "nested";

    private static readonly Dictionary<string, SurfaceNodeDecision> ByKey = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SurfaceNodeDecision> BySlot = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> RoleSlots = new(StringComparer.Ordinal);

    /// <summary>不产面的角色（结构宿主 / 嵌套 / 叶子 / 流式）：像素由父面或页场承接。</summary>
    private static readonly HashSet<string> NonPaintingRoles = new(StringComparer.Ordinal)
    {
        SurfaceRolePolicy.Host,
        SurfaceRolePolicy.Nested,
        SurfaceRolePolicy.Leaf,
        SurfaceRolePolicy.Stream,
    };

    static SurfaceNodeMatrix()
    {
        // 卡片/面板：根 = 完整卡；嵌套 = 只保留单层区域底色（旧 depth>0 ⇒ Region 的显式化）。
        Add(SurfaceSlotNames.PanelSurface, SurfaceRolePolicy.Card, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer, Root);
        Add(SurfaceSlotNames.PanelSurface, SurfaceRolePolicy.Region, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer, Nested);

        // 区域主容器：单层区域底色（不再承接环/投影/模糊）。
        Add(SurfaceSlotNames.RegionSurface, SurfaceRolePolicy.Region, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer);
        Add(SurfaceSlotNames.SidebarSurface, SurfaceRolePolicy.Region, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer);
        Add(SurfaceSlotNames.ComposerSurface, SurfaceRolePolicy.Region, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer);

        // 结构宿主：不产面；边由边框宿主补（祖先归属）。
        Add(SurfaceSlotNames.HostSurface, SurfaceRolePolicy.Host, SurfaceEdgeOwner.Ancestor, SurfaceRenderOwner.Composer);

        // 自绘叶子（Button/CheckBox）：必须有自己的面（实体底 + 边 + 内润边）。
        Add(SurfaceSlotNames.ControlSurface, SurfaceRolePolicy.Face, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer);

        // 属性面/行槽：像素由属性通道承接，不另产整卡；属性通道无法表达描边 ⇒ 显式无边。
        Add(SurfaceSlotNames.ControlFace, SurfaceRolePolicy.Leaf, SurfaceEdgeOwner.None, SurfaceRenderOwner.Property);
        Add(SurfaceSlotNames.RowSurface, SurfaceRolePolicy.Leaf, SurfaceEdgeOwner.None, SurfaceRenderOwner.Platform);
        Add(SurfaceSlotNames.RowHover, SurfaceRolePolicy.Leaf, SurfaceEdgeOwner.None, SurfaceRenderOwner.Platform);
        Add(SurfaceSlotNames.LeafSurface, SurfaceRolePolicy.Leaf, SurfaceEdgeOwner.None, SurfaceRenderOwner.Property);

        // 嵌套 / 流式容器：继承父面（不产面、不画边、不写像素）。
        Add(SurfaceSlotNames.NestedSurface, SurfaceRolePolicy.Nested, SurfaceEdgeOwner.None, SurfaceRenderOwner.Platform);
        Add(SurfaceSlotNames.StreamSurface, SurfaceRolePolicy.Stream, SurfaceEdgeOwner.None, SurfaceRenderOwner.Platform);

        // 覆盖层与叶子面：各自产面（覆盖语义由调用方声明）。
        Add(SurfaceSlotNames.OverlaySurface, SurfaceRolePolicy.Overlay, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer);
        Add(SurfaceSlotNames.BubbleSurface, SurfaceRolePolicy.Face, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer);
        Add(SurfaceSlotNames.BubbleStroke, SurfaceRolePolicy.Face, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer);
        Add(SurfaceSlotNames.PanelStroke, SurfaceRolePolicy.Face, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer);

        // 角色 → 槽（唯一实现；旧实现是 SurfacePlanBundle.RoleSlot 的内置 switch）。
        RoleSlots[SurfaceRolePolicy.Host] = SurfaceSlotNames.HostSurface;
        RoleSlots[SurfaceRolePolicy.Card] = SurfaceSlotNames.PanelSurface;
        RoleSlots[SurfaceRolePolicy.Nested] = SurfaceSlotNames.NestedSurface;
        RoleSlots[SurfaceRolePolicy.Leaf] = SurfaceSlotNames.LeafSurface;
        RoleSlots[SurfaceRolePolicy.Region] = SurfaceSlotNames.RegionSurface;
        RoleSlots[SurfaceRolePolicy.Stream] = SurfaceSlotNames.StreamSurface;
        RoleSlots[SurfaceRolePolicy.Overlay] = SurfaceSlotNames.OverlaySurface;
    }

    /// <summary>层级取值（父链深度 → 矩阵层级键）。深度 0 = 根层，其余 = 嵌套层。</summary>
    /// <param name="depth">父链深度（不含窗体）。</param>
    public static string TierOf(int depth) => depth > 0 ? Nested : Root;

    /// <summary>
    /// 按槽 + 层级取裁决行（未登记槽 ⇒ <see cref="SurfaceRolePolicy.Face"/> 兜底，保旧行为）。
    /// </summary>
    /// <param name="slot">材质槽（可空；空 ⇒ 未声明容器 = 嵌套）。</param>
    /// <param name="tier">层级键（null/未知 ⇒ 根层）。</param>
    public static SurfaceNodeDecision Resolve(string? slot, string? tier)
    {
        if (string.IsNullOrWhiteSpace(slot))
        {
            // 未声明槽 = 未知容器：继承父面（不产面），不得回落成完整卡（层叠主因）。
            return new SurfaceNodeDecision(string.Empty, SurfaceRolePolicy.Nested,
                SurfaceEdgeOwner.None, SurfaceRenderOwner.Platform);
        }

        var key = slot!.Trim().ToLowerInvariant();
        var effectiveTier = string.Equals(tier, Nested, StringComparison.OrdinalIgnoreCase) ? Nested : Root;
        if (ByKey.TryGetValue(KeyOf(key, effectiveTier), out var decision)) return decision;
        if (BySlot.TryGetValue(key, out decision)) return decision;
        return new SurfaceNodeDecision(key, SurfaceRolePolicy.Face, SurfaceEdgeOwner.Self, SurfaceRenderOwner.Composer);
    }

    /// <summary>按槽取裁决行（层级取根层；诊断/门禁用）。</summary>
    /// <param name="slot">材质槽。</param>
    public static SurfaceNodeDecision Resolve(string slot) => Resolve(slot, Root);

    /// <summary>该角色是否产面（**唯一判据**；不再由第二处 switch 判）。</summary>
    /// <param name="role">角色名（大小写不敏感）。</param>
    public static bool PaintsFaceOfRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return false;
        return !NonPaintingRoles.Contains(role!.Trim().ToLowerInvariant());
    }

    /// <summary>角色 → 材质槽（未登记 ⇒ 空串；缺表即由门禁判红，不再静默回落）。</summary>
    /// <param name="role">角色名。</param>
    public static string SlotOfRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return string.Empty;
        var key = role!.Trim().ToLowerInvariant();
        return RoleSlots.TryGetValue(key, out var slot) ? slot : string.Empty;
    }

    /// <summary>边归属 → 旧载体（族声明的 <see cref="SurfaceEdgeMode"/>）。</summary>
    /// <param name="owner">边归属。</param>
    public static SurfaceEdgeMode EdgeModeOf(SurfaceEdgeOwner owner) => owner switch
    {
        SurfaceEdgeOwner.Self => SurfaceEdgeMode.Material,
        SurfaceEdgeOwner.Ancestor => SurfaceEdgeMode.FrameHost,
        // None 在旧载体上没有独立取值（旧口径「无边」= 不进入任何绘制通道）。
        _ => SurfaceEdgeMode.Native,
    };

    /// <summary>旧载体 → 边归属（兼容读取方；禁反向写回矩阵）。</summary>
    /// <param name="mode">族声明边缘归属。</param>
    public static SurfaceEdgeOwner EdgeOwnerOfMode(SurfaceEdgeMode mode) => mode switch
    {
        SurfaceEdgeMode.Material => SurfaceEdgeOwner.Self,
        SurfaceEdgeMode.FrameHost => SurfaceEdgeOwner.Ancestor,
        _ => SurfaceEdgeOwner.Platform,
    };

    /// <summary>像素归属（按槽；层级无关行与根层同值）。</summary>
    /// <param name="slot">材质槽。</param>
    public static SurfaceRenderOwner RenderOwnerOfSlot(string? slot) => Resolve(slot).RenderOwner;

    /// <summary>槽级行（同槽多层级取根层一行；门禁/用例的枚举面）。</summary>
    public static IReadOnlyCollection<SurfaceNodeDecision> Rows => BySlot.Values;

    /// <summary>全部行（含层级分叉；结构计数用）。</summary>
    public static IReadOnlyCollection<SurfaceNodeDecision> AllRows => ByKey.Values;

    private static void Add(
        string slot, string role, SurfaceEdgeOwner edge, SurfaceRenderOwner render, string? tier = null)
    {
        var decision = new SurfaceNodeDecision(slot, role, edge, render);
        if (tier is null)
        {
            ByKey[KeyOf(slot, Root)] = decision;
            ByKey[KeyOf(slot, Nested)] = decision;
            BySlot[slot] = decision;
            return;
        }

        ByKey[KeyOf(slot, tier)] = decision;
        if (string.Equals(tier, Root, StringComparison.Ordinal)) BySlot[slot] = decision;
    }

    private static string KeyOf(string slot, string tier) => slot + "|" + tier;
}
