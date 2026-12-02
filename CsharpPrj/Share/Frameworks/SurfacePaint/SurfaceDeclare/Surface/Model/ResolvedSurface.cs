#nullable enable

using System.Collections.Generic;
using System.Linq;
using ContractFramework.Diagnostics;
using Modules.CapabilityResolution;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>解析期可见问题（缺失/降级/不支持；禁静默）。</summary>
/// <remarks>形状单源 = <see cref="OutletRecord"/>（六维记录壳）；本类型只做两维（码 + 定位）的投影。</remarks>
public sealed record SurfaceIssue
{
    /// <summary>由码 + 定位构造（阶段/范围/动作 = 未标注）。</summary>
    /// <param name="code">受控码（material-unknown / mapping-missing / unsupported / emulated / cap-undeclared）。</param>
    /// <param name="detail">定位（容器/槽/图元/层）。</param>
    public SurfaceIssue(string code, string detail) : this(new OutletRecord(code, detail: detail)) { }

    /// <summary>由记录壳构造（协商等已带阶段/范围/动作的场合）。</summary>
    /// <param name="outlet">记录壳。</param>
    public SurfaceIssue(OutletRecord outlet) => Outlet = outlet;

    /// <summary>记录壳。</summary>
    public OutletRecord Outlet { get; }

    /// <summary>受控码。</summary>
    public string Code => Outlet.Code;

    /// <summary>定位（容器/槽/图元/层）。</summary>
    public string Detail => Outlet.Detail;

    /// <summary>发生阶段（空 = 未标注）。</summary>
    public string Stage => Outlet.Stage;

    /// <summary>影响范围（空 = 未标注）。</summary>
    public string Scope => Outlet.Scope;

    /// <summary>动作（空 = 未标注）。</summary>
    public string Action => Outlet.Action;
}

/// <summary>已解析的一层（参数中的 token 已换值）。</summary>
/// <param name="Role">层角色（base/edge/shadow/blur/body/sheen…）。</param>
/// <param name="Primitive">图元。</param>
/// <param name="Z">叠放序。</param>
/// <param name="Params">已解析参数。</param>
public sealed record ResolvedLayer(
    string Role, string Primitive, int Z, IReadOnlyDictionary<string, string> Params)
{
    /// <summary>
    /// 体积列 <c>depth</c>（z 起点；单位 = 声明深度单位，不是 DIP）。
    /// <c>null</c> = 未声明（Unknown）；<c>0</c> = 显式零起点薄片。缺省不补 0（禁把「未知」压平成「零」）。
    /// </summary>
    public float? Depth { get; init; }

    /// <summary>
    /// 体积列 <c>thickness</c>（占据长度；单位 = 声明深度单位）。
    /// <c>null</c> = 未声明；<c>0</c> = 零厚度薄片（不产体积）；<c>&gt;0</c> = 介质体积。
    /// </summary>
    public float? Thickness { get; init; }
}

/// <summary>z 相交时的行为声明（<c>overlap</c> 列的受控词；缺声明 = <c>null</c>，不落缺省值）。</summary>
public enum SurfaceOverlap
{
    /// <summary>层叠（相交时按叠放序盖住，顶层赢）。</summary>
    Stack = 0,

    /// <summary>穿透（相交时进入同一体积求值，共程段混合）。</summary>
    Penetrate = 1,
}

/// <summary>已解析材质（容器级或部件级共用）。</summary>
/// <remarks>
/// 本类型即通用框架 §2.3 的 L2 解析产物（文档名 <c>ResolvedSurface</c>；仓内该名已被视图级
/// <see cref="ResolvedSurface"/> 占用，故沿用既有的 <c>ResolvedMaterial</c> 名，避免改声明/视图层签名）。
/// 唯一生产点 = <see cref="MaterialResolver"/>。
/// </remarks>
/// <param name="Slot">语义槽（panel_surface / bubble_surface / row_hover…）。</param>
/// <param name="MaterialId">声明的材质 id（可能已回退）。</param>
/// <param name="FallbackUsed">实际生效的回退材质（null = 未回退）。</param>
/// <param name="Layers">层栈（z 升序）。</param>
/// <param name="Issues">解析问题（**材质级唯一登记点**：图元不支持/模拟、资源缺失、装饰未知、材质未知；不向上复制到容器）。</param>
public sealed record ResolvedMaterial(
    string Slot,
    string MaterialId,
    string? FallbackUsed,
    IReadOnlyList<ResolvedLayer> Layers,
    IReadOnlyList<SurfaceIssue> Issues)
{
    /// <summary>回落梯度步（L0–L5；由 <see cref="SurfaceFaceFallbackPolicy"/> 按能力协商与声明事实裁决，默认 L0 保持旧调用方零变化）。</summary>
    public SurfaceFallbackStep FallbackStep { get; init; } = SurfaceFallbackStep.L0Full;

    /// <summary>材质显式声明的装饰能力（<c>decor</c> 列；None = 未声明）。</summary>
    public SurfaceDecoration Decoration { get; init; } = SurfaceDecoration.None;

    /// <summary>
    /// 材质显式声明的回退材质 id（<c>fallback</c> 列；空 = 未声明）。
    /// <para>与 <see cref="FallbackUsed"/> 是两件事：本字段是声明，后者是本次解析实际用到的回退。
    /// 声明式回退形态（<c>SurfaceGlassSpec.WithoutBackdrop</c>）只读本字段。</para>
    /// </summary>
    public string Fallback { get; init; } = string.Empty;

    /// <summary>材质是否写了 <c>decor</c> 列（区分「声明为空」与「根本没声明」）。</summary>
    public bool DecorDeclared { get; init; }

    /// <summary>
    /// z 相交行为（<c>overlap</c> 列）：<c>null</c> = 未声明（Unknown），<see cref="SurfaceOverlap.Stack"/> = 显式声明层叠。
    /// 两事实不可互相冒充：缺声明时下游必须自己显式选缺省，不许读成「声明过 stack」。
    /// </summary>
    public SurfaceOverlap? Overlap { get; init; }

    /// <summary>
    /// UI 板介质节点名（声明键 <c>material_&lt;id&gt;_voxel_node</c>）：空 = 未声明。
    /// <para>只由声明面给出（本类不按材质名猜）；板路径缺该值 ⇒ 显式缺失，不写默认节点。</para>
    /// </summary>
    public string VoxelNode { get; init; } = string.Empty;

    /// <summary>
    /// 本材质的**像素承载方式**（玻璃身份 × alpha 的显式三态；<c>null</c> = 未判定，例如测试直接构造）。
    /// <para>由 <see cref="SurfaceResolver"/> 在解析期唯一写入：属性通道（<c>PrecompositeOpaque</c>）或
    /// 回退到无 backdrop 声明的材质（如 <c>flat</c>）⇒ <see cref="SurfaceGlassIdentity.FlatOnly"/>，
    /// 结构上不再留下「EmulatedGlass + 不透明像素」的合法状态。</para>
    /// </summary>
    public SurfaceGlassIdentity? GlassIdentity { get; init; }

    /// <summary>
    /// 本次解析生效的状态 id（空 = 未指定状态；默认态不写 <c>idle</c>，避免把「没状态」伪装成「声明过 idle」）。
    /// <para>状态只影响声明覆盖（令牌/材质选择）与修订键，不改变层栈语义。</para>
    /// </summary>
    public string StateId { get; init; } = string.Empty;

    /// <summary>对玻璃族施加最低档约束后的生效档位（未声明最低档 ⇒ 与 <see cref="FallbackStep"/> 同值）。</summary>
    public SurfaceFallbackStep EffectiveStep { get; init; } = SurfaceFallbackStep.L0Full;

    /// <summary>原始档位是否越过族声明的最低档（未声明最低档 ⇒ false）。</summary>
    public bool BelowMinimum { get; init; }

    /// <summary>本面生效的背板模糊 σ（DIP；无背板/已降级 ⇒ 0）。</summary>
    public float EffectiveSigmaDip { get; init; }

    /// <summary>本面生效的背板模糊 σ（设备像素；由 DPI 唯一换算得到）。</summary>
    public float EffectiveSigmaPixels { get; init; }

    /// <summary>解析所用设备 DPI（0 = 未判定/测试直接构造）。</summary>
    public int Dpi { get; init; }

    /// <summary>
    /// 结构化降级原因码（<c>unsupported:&lt;primitive&gt;</c> / <c>emulated:&lt;primitive&gt;</c> /
    /// <c>material-degraded:&lt;fallback&gt;</c> / <c>precomposite-opaque</c> / <c>blur-clamped</c> /
    /// <c>backdrop-unavailable</c> / <c>below-minimum:…</c>）。空 = 无降级。
    /// <para>与 <see cref="Issues"/> 同源但面向门禁/缓存：Issues 保留定位与既有码，Reasons 提供载体无关的受控词。</para>
    /// </summary>
    public IReadOnlyList<string> Reasons { get; init; } = System.Array.Empty<string>();

    /// <summary>解析修订键（材质 × 状态 × 通道 × 档位 × σ × DPI 的确定性摘要；face/blur 缓存共用）。</summary>
    public string Revision { get; init; } = string.Empty;
}

/// <summary>已解析容器（结构 + 容器级外观）。</summary>
/// <param name="Id">view:key。</param>
/// <param name="Key">DOM 名。</param>
/// <param name="Role">角色。</param>
/// <param name="Slot">结构槽。</param>
/// <param name="Write">写模式。</param>
/// <param name="Parent">父容器键（可空）。</param>
/// <param name="Structure">载体结构属性（tag/cls/control…）。</param>
/// <param name="Materials">槽 → 已解析材质。</param>
/// <param name="Issues">解析问题（**容器级唯一登记点**：mapping 缺失/未声明；不含材质级问题的副本）。</param>
public sealed record ResolvedContainer(
    string Id,
    string Key,
    string Role,
    string Slot,
    string Write,
    string? Parent,
    IReadOnlyDictionary<string, string> Structure,
    IReadOnlyDictionary<string, ResolvedMaterial> Materials,
    IReadOnlyList<SurfaceIssue> Issues);

/// <summary>
/// 一次解析产物（**唯一外观/结构解析结果**）：视图 × 外观档 × 载体。
/// <para>指纹 = program + 视图 + 档 + 载体 + 覆盖（写槽键与外观缓存的失效依据）。</para>
/// </summary>
/// <param name="View">视图键。</param>
/// <param name="Profile">外观档。</param>
/// <param name="Carrier">载体 id。</param>
/// <param name="Fingerprint">解析指纹。</param>
/// <param name="Containers">容器（声明序）。</param>
/// <param name="Issues">全局问题（程序未装配/视图未声明…）。</param>
public sealed record ResolvedSurface(
    string View,
    string Profile,
    string Carrier,
    string Fingerprint,
    IReadOnlyList<ResolvedContainer> Containers,
    IReadOnlyList<SurfaceIssue> Issues)
{
    /// <summary>按 DOM 名取容器（未声明 ⇒ null）。</summary>
    /// <param name="key">容器键。</param>
    public ResolvedContainer? Container(string key)
        => Containers.FirstOrDefault(c => string.Equals(c.Key, key, System.StringComparison.Ordinal));
}
