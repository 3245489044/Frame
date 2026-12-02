#nullable enable

using System;
using System.Collections.Generic;
using Card.Contract.Plan;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Carrier;
using UiBackend;

namespace SurfaceMaterial.Framework;

/// <summary>材质级玻璃要求（与族级 <see cref="SurfaceFallbackPolicy"/> 同词义，作用于具体材质）。</summary>
public enum SurfaceGlassRequirement
{
    /// <summary>不要求玻璃面。</summary>
    NonGlass = 0,

    /// <summary>允许实心回落。</summary>
    AllowSolid = 1,

    /// <summary>必须保留玻璃身份；不得落到 L5。</summary>
    RequireGlassFace = 2,

    /// <summary>平台面；不参与玻璃裁决。</summary>
    Platform = 3,
}

/// <summary>状态身份（声明词）；用于状态覆盖表的键，不引入 hover/press 分支。</summary>
public enum SurfaceStateId
{
    /// <summary>缺省/静止态。</summary>
    Idle = 0,

    /// <summary>悬停。</summary>
    Hover = 1,

    /// <summary>按下。</summary>
    Pressed = 2,

    /// <summary>焦点。</summary>
    Focus = 3,

    /// <summary>禁用。</summary>
    Disabled = 4,

    /// <summary>选中（列表/节点）。</summary>
    Selected = 5,

    /// <summary>展开。</summary>
    Open = 6,

    /// <summary>收起。</summary>
    Closed = 7,

    /// <summary>可编辑。</summary>
    Editable = 8,

    /// <summary>未识别状态（保留原始名，不静默丢弃）。</summary>
    Unknown = 9,
}

/// <summary>状态词解析：把声明原文（<c>appearance.ushar</c> 的 <c>surface_state_*</c>）映射到稳定身份。</summary>
public static class SurfaceStateIds
{
    /// <summary>解析状态原文；未识别词返回 <see cref="SurfaceStateId.Unknown"/>（不静默丢弃）。</summary>
    /// <param name="name">状态原文。</param>
    public static SurfaceStateId Parse(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        null or "" or "idle" or "default" or "none" => SurfaceStateId.Idle,
        "hover" or "over" => SurfaceStateId.Hover,
        "pressed" or "active" => SurfaceStateId.Pressed,
        "focus" or "focused" => SurfaceStateId.Focus,
        "disabled" or "inert" => SurfaceStateId.Disabled,
        "selected" or "checked" => SurfaceStateId.Selected,
        "open" or "expanded" => SurfaceStateId.Open,
        "closed" or "collapsed" => SurfaceStateId.Closed,
        "editable" or "edit" => SurfaceStateId.Editable,
        _ => SurfaceStateId.Unknown,
    };
}

/// <summary>
/// 状态覆盖（纯数据）：<see cref="MaterialId"/> 为空 = 不改材质，只覆盖 <see cref="Values"/>。
/// <para>覆盖值语义与材质 <c>values</c> 相同（数值或 token 名）；解析仍在 L2，本层不换值。</para>
/// </summary>
/// <param name="MaterialId">覆盖后的材质 id（空 = 沿用基础材质）。</param>
/// <param name="Values">参数覆盖（键 → 值/token；空 = 无覆盖）。</param>
public sealed record SurfaceMaterialOverride(
    string MaterialId,
    IReadOnlyDictionary<string, string> Values)
{
    /// <summary>无覆盖。</summary>
    public static readonly SurfaceMaterialOverride Empty = new(
        string.Empty, new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>是否为空覆盖（无材质替换且无参数覆盖）。</summary>
    public bool IsEmpty => MaterialId.Length == 0 && Values.Count == 0;
}

/// <summary>
/// 状态覆盖表（L1 数据）：让 WinForms 的 hover/press 与 CSS 的 <c>:hover/:active</c> 共用一份声明。
/// <para>缺省态与四个交互态固定；其余声明态（selected/open/closed/editable）经 <see cref="Extra"/> 扩展。</para>
/// </summary>
public sealed record SurfaceStateMap(
    SurfaceMaterialOverride Idle,
    SurfaceMaterialOverride Hover,
    SurfaceMaterialOverride Pressed,
    SurfaceMaterialOverride Focus,
    SurfaceMaterialOverride Disabled)
{
    /// <summary>空状态表（所有态均无覆盖）。</summary>
    public static readonly SurfaceStateMap Empty = new(
        SurfaceMaterialOverride.Empty,
        SurfaceMaterialOverride.Empty,
        SurfaceMaterialOverride.Empty,
        SurfaceMaterialOverride.Empty,
        SurfaceMaterialOverride.Empty);

    /// <summary>扩展状态覆盖（未知/新增状态走这里，不修改固定五态）。</summary>
    public IReadOnlyDictionary<SurfaceStateId, SurfaceMaterialOverride> Extra { get; init; }
        = new Dictionary<SurfaceStateId, SurfaceMaterialOverride>();

    /// <summary>取某状态的覆盖；无覆盖 ⇒ <see cref="SurfaceMaterialOverride.Empty"/>。</summary>
    /// <param name="state">状态身份。</param>
    public SurfaceMaterialOverride For(SurfaceStateId state) => state switch
    {
        SurfaceStateId.Idle => Idle,
        SurfaceStateId.Hover => Hover,
        SurfaceStateId.Pressed => Pressed,
        SurfaceStateId.Focus => Focus,
        SurfaceStateId.Disabled => Disabled,
        _ => Extra.TryGetValue(state, out var value) ? value : SurfaceMaterialOverride.Empty,
    };
}

/// <summary>声明层色值（保留原文：token 名或 <c>#AARRGGBB</c>；本层不解析颜色）。</summary>
/// <param name="Value">声明原文（空 = 未声明）。</param>
public readonly record struct SurfaceTint(string Value)
{
    /// <summary>未声明。</summary>
    public static readonly SurfaceTint None = new(string.Empty);

    /// <summary>是否已声明。</summary>
    public bool IsDeclared => Value.Length > 0;
}

/// <summary>
/// 光学描述（L1）：与引擎玻璃参数契约同源，四个 Params 只是后端投影。
/// <para>数值均为声明原文解析后的可空值；<c>null</c> = 未声明（不得按缺省伪造）。</para>
/// </summary>
/// <param name="ThicknessDip">厚度（DIP）。</param>
/// <param name="Ior">折射率（可空）。</param>
/// <param name="Tint">染色（声明原文）。</param>
/// <param name="BlurPerDepth">每深度模糊（可空）。</param>
/// <param name="FresnelStrength">菲涅耳强度（可空）。</param>
/// <param name="DispersionStrength">色散强度（可空）。</param>
public sealed record SurfaceOpticalSpec(
    float ThicknessDip,
    float? Ior,
    SurfaceTint Tint,
    float? BlurPerDepth,
    float? FresnelStrength,
    float? DispersionStrength);

/// <summary>
/// 材质描述（L1 唯一单源）：层栈 + 状态覆盖 + 光学 + 回落。
/// <para><see cref="MaterialId"/> 是唯一身份；槽名只是 <see cref="SurfaceBinding.MaterialId"/> 的默认绑定值。</para>
/// <para><see cref="FallbackMaterialId"/> 只允许指向已登记材质；空 = 无回退材质。</para>
/// </summary>
/// <param name="MaterialId">材质 id（唯一身份）。</param>
/// <param name="Layers">层栈（复用既有 <see cref="SurfaceLayerSpec"/> 声明形态）。</param>
/// <param name="States">状态覆盖（数据，不是 <c>if (hover)</c> 分支）。</param>
/// <param name="Optics">光学描述（可空 = 未声明）。</param>
/// <param name="FallbackMaterialId">回退材质 id（空 = 无）。</param>
/// <param name="Requirement">玻璃要求。</param>
public sealed record SurfaceMaterialSpec(
    string MaterialId,
    IReadOnlyList<SurfaceLayerSpec> Layers,
    SurfaceStateMap States,
    SurfaceOpticalSpec? Optics,
    string FallbackMaterialId,
    SurfaceGlassRequirement Requirement);

/// <summary>
/// 控件绑定（L1）：目标 → 材质 → 槽 → 参与方式 → 写出口 → 内容。
/// <para><see cref="Outlet"/> 是「写到哪」，与「谁画」分离。</para>
/// <para><see cref="ComponentId"/> 是 HTML <c>data-surface-part</c> 与 WinForms 族键的共同锚点。</para>
/// </summary>
/// <param name="TargetSelector">目标选择器（WinForms 类型键/名称；HTML 部件选择器）。</param>
/// <param name="MaterialId">材质 id。</param>
/// <param name="Slot">语义槽。</param>
/// <param name="Participation">参与方式。</param>
/// <param name="Outlet">像素写出口。</param>
/// <param name="FallbackPolicy">族级回落策略。</param>
/// <param name="MinimumStep">最低回落档。</param>
/// <param name="StyleRole">旧样式色角色。</param>
/// <param name="Content">内容绘制归属。</param>
/// <param name="ComponentId">两载体共用组件 id。</param>
public sealed record SurfaceBinding(
    string TargetSelector,
    string MaterialId,
    string Slot,
    SurfaceParticipation Participation,
    UiWriteOutlet Outlet,
    SurfaceFallbackPolicy FallbackPolicy,
    SurfaceFallbackStep MinimumStep,
    SurfaceStyleRole StyleRole,
    SurfaceContentKind Content,
    string ComponentId)
{
    /// <summary>是否拥有自表面（仅 <see cref="SurfaceParticipation.Owned"/>）。</summary>
    public bool OwnsSurface => Participation == SurfaceParticipation.Owned;

    /// <summary>是否写像素（<see cref="SurfaceParticipation.Inherited"/> / <see cref="SurfaceParticipation.Platform"/> 不写）。</summary>
    public bool WritesPixels =>
        Participation is SurfaceParticipation.Owned or SurfaceParticipation.Borrowed;
}

/// <summary>
/// 声明层预算（L1）：四个上限的可配置形态。
/// <para>数值单一来源仍是 <see cref="SurfaceFrameBudget"/>；本类型只做声明/配置接线，不另写一套缺省值。</para>
/// </summary>
/// <param name="Quality">质量档。</param>
/// <param name="MaxPixels">单帧像素上限。</param>
/// <param name="MaxBlurSigmaDip">模糊 σ 上限（DIP）。</param>
/// <param name="MinRecomputeIntervalMs">模糊重算最小间隔（毫秒）。</param>
/// <param name="MaxReadbackLatencyMs">回读延迟上限（毫秒）。</param>
public readonly record struct SurfaceBudgetSpec(
    SurfaceFrameQuality Quality,
    int MaxPixels,
    float MaxBlurSigmaDip,
    int MinRecomputeIntervalMs,
    int MaxReadbackLatencyMs)
{
    /// <summary>平衡档缺省预算（委托 <see cref="SurfaceFrameBudget.Default"/>）。</summary>
    public static readonly SurfaceBudgetSpec Default = From(SurfaceFrameBudget.Default);

    /// <summary>从运行时帧预算投影（唯一数值来源）。</summary>
    /// <param name="budget">帧预算。</param>
    public static SurfaceBudgetSpec From(SurfaceFrameBudget budget) => new(
        budget.Quality,
        budget.MaxPixels,
        budget.MaxBlurSigma,
        budget.IntervalMs,
        budget.MaxReadbackLatencyMs);

    /// <summary>按质量档取预算（委托 <see cref="SurfaceFrameBudget.FromQuality"/>）。</summary>
    /// <param name="quality">质量档。</param>
    public static SurfaceBudgetSpec FromQuality(SurfaceFrameQuality quality)
        => From(SurfaceFrameBudget.FromQuality(quality));

    /// <summary>投影回运行时帧预算。</summary>
    public SurfaceFrameBudget ToFrameBudget() => new(
        Quality, MaxPixels, MaxBlurSigmaDip, MinRecomputeIntervalMs, MaxReadbackLatencyMs);
}
