#nullable enable

// 2026-11-16 A6：计划类型已整体搬入 Card.Contract.Plan（唯一类型身份）。
// 本文件保留为「搬迁锚点」，不再定义任何类型：
//   UiPresentModel / UiBackdropSource / UiAlphaPolicy / UiSlotRow / UiSlotPlan / UiPipelinePlan / UiRenderPlan
// 均经 Hosting\CardPlanAliases.cs 的 global using 别名指向 Card.Contract.Plan。
// 搬迁理由：计划对象跨 Agent/Engine/WinForms/HTML 边界，只能以 Card.Contract 为共同类型身份；
// 在 Frame 侧保留副本会让「同一事实两种类型」在 ALC 边界上不可互认。

using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 呈现模型取值域（<c>Composed</c> / <c>Legacy</c> 的**唯一**枚举；禁第二处布尔开关）。
/// </summary>
public enum UiPresentModel
{
    /// <summary>逐控件自绘（控件拥有像素；结构面禁止 alpha）。</summary>
    Legacy = 0,

    /// <summary>整窗合成后切片上屏（控件必须 paint-free；结构面允许 alpha）。</summary>
    Composed = 1,
}

/// <summary>
/// 合成图底来源（词表与声明 <c>pipeline.pageFieldSource</c> 同源）。
/// </summary>
public enum UiBackdropSource
{
    /// <summary>无背板：不承诺透明，按统一底色填充。</summary>
    Uniform = 0,

    /// <summary>矩阵基底（页面矩阵的底色层）。</summary>
    MatrixBase = 1,

    /// <summary>页面场（pageField）承接背板。</summary>
    PageField = 2,
}

/// <summary>
/// 结构面透明度策略（<c>Legacy</c> 下必须为 <see cref="Opaque"/>；防「无背板半透明按钮隐形」回归）。
/// </summary>
public enum UiAlphaPolicy
{
    /// <summary>不透明（A=255）。</summary>
    Opaque = 0,

    /// <summary>结构面允许 alpha（必须由 Composed 的背板承接）。</summary>
    Structural = 1,

    /// <summary>属性通道预合成（A=255 参与像素，不参与 alpha 决策）。</summary>
    PropertyOpaque = 2,
}

/// <summary>
/// 声明槽行（入口 <c>@slot</c> 的直投影；<c>tier</c> ∈ {root, nested}）。
/// </summary>
/// <param name="Slot">材质槽名。</param>
/// <param name="Tier">层级（root / nested）。</param>
/// <param name="Role">角色。</param>
/// <param name="EdgeOwner">边归属。</param>
/// <param name="RenderOwner">像素归属。</param>
public sealed record UiSlotRow(string Slot, string Tier, string Role, string EdgeOwner, string RenderOwner);

/// <summary>
/// 单槽计划：声明事实（槽 / 角色 / 边归属 / 像素归属）在本窗口的**裁决结果**。
/// </summary>
/// <param name="Slot">材质槽名。</param>
/// <param name="Role">角色。</param>
/// <param name="EdgeOwner">边归属（self / ancestor / platform / none）。</param>
/// <param name="RenderOwner">像素归属（composer / property / platform）。</param>
/// <param name="AlphaPolicy">该槽在本窗口适用的透明度策略。</param>
public sealed record UiSlotPlan(string Slot, string Role, string EdgeOwner, string RenderOwner, UiAlphaPolicy AlphaPolicy);

/// <summary>
/// 呈现管线计划：声明值 + 宿主事实 ⇒ 本窗口唯一的 <see cref="UiPresentModel"/>。
/// </summary>
/// <param name="DeclaredPresentModel">声明值（auto / composed / legacy）。</param>
/// <param name="DeclaredPageFieldSource">声明值（matrix-base / pagefield / wallpaper）。</param>
/// <param name="ProduceVolumes">是否产体积。</param>
/// <param name="WriteSideband">是否写侧带。</param>
/// <param name="PaintFreeRequired">Composed 下是否强制控件 paint-free。</param>
/// <param name="PresentModel">裁决结果（唯一来源）。</param>
/// <param name="Backdrop">背板来源（唯一来源）。</param>
/// <param name="ComposedAlpha">Composed 下结构面的透明度策略（声明 <c>alpha.composed</c>）。</param>
/// <param name="LegacyAlpha">Legacy 下的策略（声明 <c>alpha.legacy</c>；必须为 Opaque）。</param>
/// <param name="PropertyAlpha">属性通道策略（声明 <c>alpha.property</c>）。</param>
public sealed record UiPipelinePlan(
    string DeclaredPresentModel,
    string DeclaredPageFieldSource,
    bool ProduceVolumes,
    bool WriteSideband,
    bool PaintFreeRequired,
    UiPresentModel PresentModel,
    UiBackdropSource Backdrop,
    UiAlphaPolicy ComposedAlpha = UiAlphaPolicy.Structural,
    UiAlphaPolicy LegacyAlpha = UiAlphaPolicy.Opaque,
    UiAlphaPolicy PropertyAlpha = UiAlphaPolicy.PropertyOpaque);

/// <summary>
/// 唯一渲染计划：合成器 / WinForms 载体 / HTML 投影 / 门禁诊断的**唯一输入**。
/// <para>为什么需要：此前「是否合成 / 控件是否 paint-free / alpha 是否可用 / 背板从哪来」
/// 由六处各自再判一次（14 号方案 D2/D3）；本记录把裁决收口到 <see cref="UiRenderPlanFactory"/>。</para>
/// </summary>
/// <param name="Profile">生效外观档（用户态覆盖已合并）。</param>
/// <param name="Fingerprint">声明指纹（= ui.generated.json 的 fingerprint）。</param>
/// <param name="Pipeline">呈现管线裁决。</param>
/// <param name="Slots">槽计划（M2 前为空；由 <see cref="SlotsSource"/> 显式声明来源）。</param>
/// <param name="RoleSlots">角色 → 材质槽映射（声明事实，唯一来源）。</param>
/// <param name="SlotsSource">槽计划来源（可见化：空清单必须能解释，禁静默为空）。</param>
public sealed record UiRenderPlan(
    string Profile,
    string Fingerprint,
    UiPipelinePlan Pipeline,
    IReadOnlyList<UiSlotPlan> Slots,
    IReadOnlyDictionary<string, string> RoleSlots,
    string SlotsSource)
{
    /// <summary>空计划（未装载声明时的显式占位；禁伪造 idle/composed 冒充事实）。</summary>
    public static UiRenderPlan Empty { get; } = new(
        string.Empty,
        string.Empty,
        new UiPipelinePlan("legacy", "matrix-base", false, false, false, UiPresentModel.Legacy, UiBackdropSource.Uniform),
        Array.Empty<UiSlotPlan>(),
        new Dictionary<string, string>(StringComparer.Ordinal),
        "unloaded-declaration");

    /// <summary>是否合成路径（唯一的布尔视图，禁各处自判字符串）。</summary>
    public bool IsComposed => Pipeline.PresentModel == UiPresentModel.Composed;

    /// <summary>
    /// 按像素归属取透明度策略（**唯一规则表**：策略取值来自声明 <c>alpha.*</c>；Legacy 恒不透明）。
    /// </summary>
    /// <param name="renderOwner">像素归属（composer / property / platform）。</param>
    public UiAlphaPolicy AlphaPolicyFor(string renderOwner) => ResolveAlphaPolicy(Pipeline, renderOwner);

    /// <summary>
    /// 透明度策略唯一规则（静态入口：供工厂在计划构造期间复用，禁第二份映射）。
    /// </summary>
    /// <param name="pipeline">管线裁决。</param>
    /// <param name="renderOwner">像素归属。</param>
    public static UiAlphaPolicy ResolveAlphaPolicy(UiPipelinePlan pipeline, string renderOwner)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        if (pipeline.PresentModel != UiPresentModel.Composed) return pipeline.LegacyAlpha;
        if (string.Equals(renderOwner, "property", StringComparison.OrdinalIgnoreCase)) return pipeline.PropertyAlpha;
        if (string.Equals(renderOwner, "composer", StringComparison.OrdinalIgnoreCase)) return pipeline.ComposedAlpha;
        return pipeline.LegacyAlpha;
    }
}
