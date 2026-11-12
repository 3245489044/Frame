#nullable enable

using System;
using System.Windows.Forms;
using Common.Diagnostics;
using FrontEndDriven.Abstractions;
using FrontEndDriven.Container;
using FrontEndDriven.ECS.Systems;
using FrameworkAbstractions.ComponentRegistry;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Runtime;

namespace FrontEndDriven.ControlRender.Layout.Hosting;

/// <summary>回路装配：把内核 Runtime 与宿主端口接起来，供 façade 只持字段。</summary>
internal static class LayoutSubsystemAssembly
{
    internal readonly record struct Parts(
        WinFormsLayoutHostPorts Hosts,
        LayoutRuntime Runtime,
        WinFormsLayoutTickSource? Tick);

    internal static Func<string, Control?> BuildHostResolver(
        Func<HostMountService?> hostMountResolver,
        Func<string, Control?>? hostResolver)
    {
        ArgumentNullException.ThrowIfNull(hostMountResolver);
        return hostResolver ?? (scope => hostMountResolver()?.ResolveHost(scope));
    }

    internal static Parts Build(
        Func<string, Control?> hostResolver,
        Func<string, HostReadiness>? readinessResolver,
        Func<long>? clock,
        HostBasisSystem? hostBasisSystem,
        LayoutSystem? layoutSystem,
        ILayoutProjectionSink? projector,
        bool production,
        Func<LayoutScheduler?> schedulerAccessor)
    {
        ArgumentNullException.ThrowIfNull(hostResolver);
        ArgumentNullException.ThrowIfNull(schedulerAccessor);

        var trace = new LayoutTraceAdapter(hostResolver);
        var hosts = new WinFormsLayoutHostPorts(hostResolver, hostBasisSystem, readinessResolver);

        var reflow = hostBasisSystem != null && layoutSystem != null && projector != null
            ? new LayoutReflowPortAdapter(hostBasisSystem, layoutSystem, projector, hosts.SetActiveScope)
            : null;

        LayoutRuntime? runtime = null;
        hosts.GeometrySignal = scope => runtime!.OnHostGeometryChange(scope, quiet: false);
        var tick = production ? new WinFormsLayoutTickSource() : null;

        runtime = new LayoutRuntime(
            hosts,
            hosts,
            tick,
            hosts,
            reflow,
            new FuncClock(clock ?? (() => Environment.TickCount64)),
            trace,
            (key, windowMs) => LogEmissionGate.ShouldEmit(key, windowMs),
            hosts.IsHostAlive,
            scope => schedulerAccessor()?.Schedule(scope),
            scope => AppServiceProvider.Resolve<TabContentReflowSystem>()?.Detach(scope),
            useGeometryGate: hostBasisSystem != null);

        return new Parts(hosts, runtime, tick);
    }

    internal sealed class FuncClock : ILayoutClock
    {
        private readonly Func<long> _now;
        internal FuncClock(Func<long> now) => _now = now;
        public long NowMs => _now();
    }
}
