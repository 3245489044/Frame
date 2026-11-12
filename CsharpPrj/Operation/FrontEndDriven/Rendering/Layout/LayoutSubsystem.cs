#nullable enable

using System;
using System.Windows.Forms;
using FrontEndDriven.Abstractions;
using FrontEndDriven.Container;
using FrontEndDriven.ControlRender.Layout.Hosting;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS.Systems;
using FrameworkAbstractions.ComponentRegistry;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Runtime;
using Modules.Frameworks.LayoutKernel.Scheduling;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 反应式布局子系统 façade：回路本体在 LayoutKernel（<see cref="LayoutRuntime"/>）；
/// 本类只装配宿主端口、转发公开方法并保留测试缝，不含收敛阈值与状态机。
/// </summary>
public sealed class LayoutSubsystem : IDisposable
{
    private readonly WinFormsLayoutHostPorts _hosts;
    private readonly LayoutRuntime _runtime;

    private LayoutScheduler? _scheduler;
    private bool _disposed;

    /// <summary>
    /// 生产工厂：校验全部依赖并装配调度器（调度器工作委托引用本实例重排方法，规避构造环）。
    /// </summary>
    public static LayoutSubsystem Create(
        Func<TConfig.Abstractions.IUIDispatcher?> dispatcherResolver,
        Func<HostMountService?> hostMountResolver,
        HostBasisSystem hostBasisSystem,
        LayoutSystem layoutSystem,
        ILayoutProjectionSink projector)
    {
        if (dispatcherResolver == null) throw new ArgumentNullException(nameof(dispatcherResolver));
        if (hostMountResolver == null) throw new ArgumentNullException(nameof(hostMountResolver));
        ArgumentNullException.ThrowIfNull(hostBasisSystem);
        ArgumentNullException.ThrowIfNull(layoutSystem);
        ArgumentNullException.ThrowIfNull(projector);

        var instance = new LayoutSubsystem(
            null,
            LayoutSubsystemAssembly.BuildHostResolver(hostMountResolver, null),
            null, () => Environment.TickCount64,
            hostBasisSystem, layoutSystem, projector,
            production: true);

        instance._scheduler = new LayoutScheduler(
            dispatcherResolver, instance.Reflow, instance.ShouldRetry, instance.Quarantine);
        return instance;
    }

    /// <summary>测试态构造（仅订阅/调度接线；重流依赖为空 → 重流方法短路）。</summary>
    internal LayoutSubsystem(LayoutScheduler scheduler, Func<HostMountService?> hostMountResolver)
        : this(scheduler, hostMountResolver, null, null)
    {
    }

    /// <summary>
    /// 测试态构造（可注入宿主解析 / 时钟 / 就绪判定），可选注入重流依赖以走真实 Reflow→Project 路径。
    /// </summary>
    internal LayoutSubsystem(
        LayoutScheduler scheduler,
        Func<HostMountService?> hostMountResolver,
        Func<string, Control?>? hostResolver,
        Func<long>? clock,
        Func<string, HostReadiness>? readinessResolver = null,
        HostBasisSystem? hostBasisSystem = null,
        LayoutSystem? layoutSystem = null,
        ILayoutProjectionSink? projector = null)
        : this(
            scheduler ?? throw new ArgumentNullException(nameof(scheduler)),
            LayoutSubsystemAssembly.BuildHostResolver(hostMountResolver, hostResolver),
            readinessResolver, clock,
            hostBasisSystem, layoutSystem, projector,
            production: false)
    {
    }

    private LayoutSubsystem(
        LayoutScheduler? scheduler,
        Func<string, Control?> hostResolver,
        Func<string, HostReadiness>? readinessResolver,
        Func<long>? clock,
        HostBasisSystem? hostBasisSystem,
        LayoutSystem? layoutSystem,
        ILayoutProjectionSink? projector,
        bool production)
    {
        _scheduler = scheduler;
        var parts = LayoutSubsystemAssembly.Build(
            hostResolver, readinessResolver, clock,
            hostBasisSystem, layoutSystem, projector, production,
            schedulerAccessor: () => _scheduler);

        _hosts = parts.Hosts;
        _runtime = parts.Runtime;

        // 装配即启用几何契约校验：重算入口必须是 GeometrySubsystem、root 基准必须是物理宿主。
        if (layoutSystem != null)
            layoutSystem.EnforceGeometryContracts = true;

        if (production)
            _runtime.StartTicker();
    }

    /// <summary>注册 scope 宿主并订阅其几何失效信号（幂等：同 scope 同 host 短路）。</summary>
    public void RegisterScope(string scope, Control host)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(scope) || host == null) return;

        AppServiceProvider.Resolve<TabContentReflowSystem>()?.Attach(scope);

        if (_hosts.IsTracking(scope, host)) return; // 幂等短路

        _hosts.Bind(scope, host);
        _runtime.RegisterScope(scope);
        FrontEndDrivenLog.Log("LayoutSubsystem_tracked", new { scope, host = host.Name ?? "<unnamed>" });
    }

    /// <summary>移除 scope：退订全部几何失效信号 + 清收敛状态/几何缓存 + 清跟踪（销毁路径单一收口）。</summary>
    public void RemoveScope(string scope) => _runtime.RemoveScope(scope);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _runtime.Dispose();
    }

    /// <summary>R3·统一重排入口（经 LayoutScheduler 入队）与同步重排（首渲挂载后一次性调用）。</summary>
    public void RequestReflow(string scope)
    {
        if (!_disposed) _runtime.RequestReflow(scope);
    }

    public void ReflowNow(string scope)
    {
        if (!_disposed) _runtime.ReflowNow(scope);
    }

    private bool Reflow(string scope) => !_disposed && _runtime.Reflow(scope);

    private bool ShouldRetry(string scope) => _runtime.ShouldRetry(scope);

    private void Quarantine(string scope) => _runtime.Quarantine(scope);

    internal Modules.Frameworks.LayoutKernel.Geometry.GeometrySnapshot? GetCachedGeometry(string scope) => _runtime.GetCachedGeometry(scope);
    internal int DeferredScopeCount => _runtime.DeferredScopeCount;
    internal long CacheAdvanceCount => _runtime.CacheAdvanceCount;
    internal void RaiseGeometrySignalForTest(string scope) => _runtime.RaiseGeometrySignalForTest(scope);
    internal LayoutConvergenceState GetConvergenceState(string scope) => _runtime.GetConvergenceState(scope);
    internal static bool IsProjecting => LayoutRuntime.IsProjecting;
}
