#nullable enable

using System;
using System.Collections.Generic;

namespace FrontEndDriven.Kernel;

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
    UiNodeState State)
{
    /// <summary>Kernel 内部回指（Write 阶段用）；Plan 纯函数不得读取。</summary>
    internal object? Source { get; init; }
}

internal sealed record UiWorld(IReadOnlyList<UiNode> Nodes, long TreeRevision);

internal sealed record LayoutEntry(string ControlId, UiRect Bounds);

internal sealed record MaterialEntry(string ControlId, string MaterialRef);

internal sealed record SurfaceEntry(string ControlId, string Slot);

internal sealed record HtmlEntry(string ControlId, string TextKey);

internal sealed record LayoutSection(long Revision, IReadOnlyList<LayoutEntry> Changed);

internal sealed record MaterialSection(long Revision, IReadOnlyList<MaterialEntry> Changed);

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

/// <summary>唯一事实账（所有计数唯一来源；日志只读它）。</summary>
internal sealed record FrameFacts(
    int Controls,
    int Cards,
    int Projected,
    int Materialized,
    int Changed,
    int Degraded,
    IReadOnlyDictionary<string, int> DegradedByReason,
    IReadOnlyDictionary<string, double> DurationsMs)
{
    internal static readonly FrameFacts Empty = new(
        0, 0, 0, 0, 0, 0,
        new Dictionary<string, int>(StringComparer.Ordinal),
        new Dictionary<string, double>(StringComparer.Ordinal));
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

