#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Forms;
using Modules.Frameworks.LayoutKernel.Diagnostics;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 帧事实账的空集合单源（只读）：<c>Empty</c> 单例被多消费者共享，
/// 底层若仍是可变 <see cref="Dictionary{TKey,TValue}"/>，任何一次下转型写入都会污染全局空值（R13/R14）。
/// </summary>
internal static class UiFactCollections
{
    internal static readonly IReadOnlyDictionary<string, int> EmptyCounts =
        new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal));

    internal static readonly IReadOnlyDictionary<string, double> EmptyDurations =
        new ReadOnlyDictionary<string, double>(new Dictionary<string, double>(StringComparer.Ordinal));
}

/// <summary>帧内核契约（唯一来源）：一个窗口 = 一个事务 = 一次遍历 = 一份计划 = 一次呈现 = 一份账。</summary>
internal readonly record struct UiRect(int X, int Y, int Width, int Height);

internal enum UiChannel
{
    Property = 0,
    OwnerDraw = 1,
    Html = 2
}

internal enum UiNodeState
{
    Normal = 0,
    Degraded = 1,
    Pending = 2
}

/// <summary>一次遍历产出的控件组件（字段闭集；新增字段须同步 Check-UiCollect 判据）。</summary>
internal sealed record UiNode(
    string ControlId,
    string? DeclId,
    string Kind,
    UiRect Bounds,
    int Dpi,
    bool Visible,
    string? MaterialRef,
    UiChannel Channel,
    string? SurfaceSlot,
    string? TextKey,
    UiNodeState State,
    string? DegradedReason = null)
{
    /// <summary>Kernel 内部回指（Write 阶段用）；Plan 纯函数不得读取。</summary>
    internal object? Source { get; init; }
}

internal sealed record UiWorld(IReadOnlyList<UiNode> Nodes, long TreeRevision);

internal sealed record LayoutEntry(string ControlId, UiRect Bounds);

internal sealed record MaterialEntry(string ControlId, string MaterialRef);

/// <summary>面降级事实（control/kind/material/step/reason 五元组；原因码是受控词）。</summary>
internal sealed record MaterialDegradation(
    string ControlId,
    string Kind,
    string? MaterialRef,
    string? Step,
    string Reason);

internal sealed record SurfaceEntry(string ControlId, string Slot);

internal sealed record HtmlEntry(string ControlId, string TextKey);

internal sealed record LayoutSection(long Revision, IReadOnlyList<LayoutEntry> Changed);

internal sealed record MaterialSection(
    long Revision,
    IReadOnlyList<MaterialEntry> Changed,
    IReadOnlyList<MaterialDegradation> Degraded);

internal sealed record SurfaceSection(long Revision, IReadOnlyList<SurfaceEntry> Changed);

internal sealed record HtmlSection(long Revision, IReadOnlyList<HtmlEntry> Changed);

/// <summary>唯一计划点（纯函数产物；四个 section 共享同一次遍历的 revision）。</summary>
internal sealed record FramePlan(
    long Revision,
    bool Changed,
    LayoutSection Layout,
    MaterialSection Material,
    SurfaceSection Surface,
    HtmlSection Html);

/// <summary>
/// 主题事实（一次绑定/推送的终态）。
/// <para><see cref="Changed"/>=false ⇒ <see cref="Bytes"/>=0 且 <see cref="Viewers"/>=0（未推送）；
/// <see cref="BindBytes"/> 是**绑定**事实，与推送量分字段保存，禁让「未推送」覆盖「已绑定」（E4/D12）。</para>
/// </summary>
internal sealed record ThemeFacts(bool Changed, int Bytes, int Viewers, string Glass, int BindBytes = 0)
{
    internal static readonly ThemeFacts None = new(false, 0, 0, "-", 0);
}

/// <summary>锚点事实（一次锚点计算的终态；inside=false ∧ landed=true 必须由同一行解释）。</summary>
internal sealed record AnchorFacts(bool Inside, bool Landed, string Fallback, string Coords)
{
    internal static readonly AnchorFacts None = new(false, false, "-", "-");
}

/// <summary>
/// 布局结算裁决的事实投影（唯一生产者 = <see cref="FrontEndDriven.Rendering.Systems.LayoutVerdict"/>）。
/// <para>为什么单独成对象：收敛是单判据，写面/只读面/日志面都只投影它，禁各自再算一次。</para>
/// </summary>
internal readonly record struct LayoutVerdictFacts(bool Observed, string Scope, int Passes, int Remaining, bool Converged)
{
    internal static readonly LayoutVerdictFacts None = new(false, "-", 0, 0, false);
}

/// <summary>
/// 事务外观测（布局/主题/锚点/光样由各自生产者记录，事务 Commit 时一次性读入）。
/// <para>单一写者：<see cref="UiKernelEntry"/>；单一读者：<see cref="UiTransaction"/>。</para>
/// </summary>
internal sealed record FrameObservations(
    LayoutProjectionStats Projection,
    LayoutVerdictFacts LayoutVerdict,
    double LayoutMs,
    int LeafCalibrations,
    ThemeFacts Theme,
    AnchorFacts Anchor,
    IReadOnlyDictionary<string, int> LightDegradedByReason)
{
    internal static readonly FrameObservations Empty = new(
        LayoutProjectionStats.Empty,
        LayoutVerdictFacts.None,
        0,
        0,
        ThemeFacts.None,
        AnchorFacts.None,
        UiFactCollections.EmptyCounts);
}

/// <summary>唯一事实账（所有计数唯一来源；日志只读它）。</summary>
internal sealed record FrameFacts(
    int Controls,
    int Cards,
    int Projected,
    int Materialized,
    int Changed,
    int Degraded,
    string DegradedSamples,
    IReadOnlyDictionary<string, int> DegradedByReason,
    IReadOnlyDictionary<string, double> DurationsMs,
    FrameObservations Observed)
{
    internal static readonly FrameFacts Empty = new(
        0, 0, 0, 0, 0, 0, "-",
        UiFactCollections.EmptyCounts,
        UiFactCollections.EmptyDurations,
        FrameObservations.Empty);
}

/// <summary>唯一呈现票据；无变化时 <see cref="None"/>。</summary>
internal sealed record PresentTicket(string FrameId, FrameFacts Facts, IReadOnlyList<string> Sections)
{
    internal static readonly PresentTicket None = new("none", FrameFacts.Empty, Array.Empty<string>());
}

/// <summary>事实出口（日志是投影，不是独立通道）。</summary>
internal interface IUiFactSink
{
    void Emit(FrameFacts facts, string scope, string transactionId);

    void EmitDetail(FrameFacts facts, string reason);
}

/// <summary>
/// 目标几何来源（M3 接线点）：由载体侧把"已结算的目标矩形"注入 Kernel。
/// <para>返回 false = 本节点无目标几何（保持当前 Bounds，Layout 段不产生变更）。
/// 实现方唯一（ECS 适配器），禁止在 Kernel 内自算布局——布局算法仍归 LayoutKernel。</para>
/// </summary>
internal interface IUiGeometrySource
{
    bool TryGetTarget(UiNode node, out UiRect bounds);
}

/// <summary>默认几何来源：无目标（Plan 退化为纯快照差异，Apply 为 no-op）。</summary>
internal sealed class NullGeometrySource : IUiGeometrySource
{
    internal static readonly NullGeometrySource Instance = new();

    public bool TryGetTarget(UiNode node, out UiRect bounds)
    {
        bounds = default;
        return false;
    }
}

/// <summary>单控件材质绑定（值域 = 装饰器读面的结构事实；reason 为受控原因码）。</summary>
internal readonly record struct UiMaterialBinding(string? MaterialId, string? Step, string? DegradedReason);

/// <summary>
/// 材质/降级来源（对偶 <see cref="IUiGeometrySource"/>）：一次遍历时把装饰器的
/// 材质与降级原因读进快照，Plan 因此可纯函数派生 degraded 事实。
/// <para>实现方唯一 = 宿主侧适配器（读 <c>SkinDecorator</c> 与 <c>SkinDiagnostics</c>）；
/// Kernel 只持有接口，不自算材质、不写日志。</para>
/// </summary>
internal interface IUiMaterialSource
{
    bool TryGet(Control control, out UiMaterialBinding binding);

    IReadOnlyDictionary<string, int> LightDegradedByReason();
}

/// <summary>默认材质来源：无绑定（degraded 恒 0，Plan 退化为纯快照差异）。</summary>
internal sealed class NullMaterialSource : IUiMaterialSource
{
    internal static readonly NullMaterialSource Instance = new();

    public bool TryGet(Control control, out UiMaterialBinding binding)
    {
        binding = default;
        return false;
    }

    public IReadOnlyDictionary<string, int> LightDegradedByReason()
        => UiFactCollections.EmptyCounts;
}

