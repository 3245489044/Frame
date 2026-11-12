#nullable enable

using System;
using FrontEndDriven.Abstractions;
using FrontEndDriven.ECS.Systems;
using Modules.Frameworks.LayoutKernel.Abstractions;

namespace FrontEndDriven.ControlRender.Layout.Hosting;

/// <summary>
/// 重排能力适配：把宿主基准决议、scope 重算、差异投影与收敛上报收敛为一个内核端口。
/// <para>重算入口固定为 <see cref="LayoutEntrySource.GeometrySubsystem"/>（几何反应式唯一来源）。</para>
/// </summary>
internal sealed class LayoutReflowPortAdapter : ILayoutReflowPort
{
    private readonly HostBasisSystem _hostBasisSystem;
    private readonly LayoutSystem _layoutSystem;
    private readonly ILayoutProjectionSink _projector;
    private readonly Action<string> _activeScope;

    internal LayoutReflowPortAdapter(
        HostBasisSystem hostBasisSystem,
        LayoutSystem layoutSystem,
        ILayoutProjectionSink projector,
        Action<string> activeScope)
    {
        _hostBasisSystem = hostBasisSystem ?? throw new ArgumentNullException(nameof(hostBasisSystem));
        _layoutSystem = layoutSystem ?? throw new ArgumentNullException(nameof(layoutSystem));
        _projector = projector ?? throw new ArgumentNullException(nameof(projector));
        _activeScope = activeScope ?? throw new ArgumentNullException(nameof(activeScope));
    }

    public void ResolveBasis(string scope)
    {
        // 批量挂起窗口在 BeginBatch 前需要知道当前 scope（端口本身无 scope 实参）。
        _activeScope(scope);
        _hostBasisSystem.ResolveBasis(scope);
    }

    public void Recalculate(string scope)
        => _layoutSystem.RecalculateScope(scope, LayoutEntrySource.GeometrySubsystem);

    public int Project(string scope)
    {
        var written = _projector.ProjectScope(scope);
        // 投影端口是「几何已落到实体」的唯一咽喉：只在这里放行收敛报告闸门。
        _layoutSystem.MarkProjected(scope);
        return written;
    }

    public bool RequiresReflowAfterProjection => _projector.RequiresReflowAfterProjection;

    public void FlushReport(string scope) => _layoutSystem.FlushConvergenceReport(scope);
}
