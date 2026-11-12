#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Windows.Forms;
using FrontEndDriven.ECS.Systems;
using Modules.Frameworks.LayoutKernel.Abstractions;
using KernelGeometrySnapshot = Modules.Frameworks.LayoutKernel.Geometry.GeometrySnapshot;

namespace FrontEndDriven.ControlRender.Layout.Hosting;

/// <summary>
/// WinForms 宿主适配：几何快照/就绪分类（<see cref="IHostMetrics"/>）、几何信号订阅（<see cref="ILayoutSignalSource"/>）、
/// 批量挂起窗口（<see cref="IBoundsSink"/>）。平台事实只在本类出现，内核不感知控件。
/// </summary>
internal sealed class WinFormsLayoutHostPorts : IHostMetrics, ILayoutSignalSource, IBoundsSink
{
    private sealed record Tracked(Control Host, EventHandler Handler);

    private readonly Func<string, Control?> _resolve;
    private readonly HostBasisSystem? _hostBasisSystem;
    private readonly Func<string, HostReadiness>? _readinessResolver;

    // 注册时显式绑定的宿主：优先于解析器（单测无法构造完整容器注册表）。
    private readonly ConcurrentDictionary<string, Control> _bound = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Tracked> _tracked = new(StringComparer.OrdinalIgnoreCase);

    private Control? _batchHost;

    internal WinFormsLayoutHostPorts(
        Func<string, Control?> resolve,
        HostBasisSystem? hostBasisSystem,
        Func<string, HostReadiness>? readinessResolver)
    {
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        _hostBasisSystem = hostBasisSystem;
        _readinessResolver = readinessResolver;
    }

    /// <summary>几何信号回调（由回路注入；触发时回调当前 scope）。</summary>
    internal Action<string>? GeometrySignal { get; set; }

    /// <summary>当前重排 scope（供批量挂起窗口定位宿主；由重排端口在 BeginBatch 前设置）。</summary>
    internal void SetActiveScope(string scope) => _activeScope = scope;

    internal void Bind(string scope, Control host) => _bound[scope] = host;

    internal bool IsTracking(string scope, Control host)
        => _tracked.TryGetValue(scope, out var tracked) && ReferenceEquals(tracked.Host, host);

    /// <summary>宿主是否可解析且未释放（清理/挂起判据；与就绪分类分离）。</summary>
    internal bool IsHostAlive(string scope)
    {
        var host = ResolveHost(scope);
        return host != null && !host.IsDisposed && !host.Disposing;
    }

    public void Attach(string scope)
    {
        var host = ResolveHost(scope);
        if (host == null || host.IsDisposed || host.Disposing)
            return;

        if (_tracked.TryGetValue(scope, out var existing))
        {
            if (ReferenceEquals(existing.Host, host))
                return; // 幂等短路：同 scope 同宿主不重复订阅
            Unsubscribe(existing);
            _tracked.TryRemove(scope, out _);
        }

        // 同一回调挂接 Resize/Move 两路几何信号（DPI 变化随宿主 Resize 同步触发）。
        EventHandler handler = (_, _) => GeometrySignal?.Invoke(scope);
        host.Resize += handler;
        host.Move += handler;
        _tracked[scope] = new Tracked(host, handler);
    }

    public void Detach(string scope)
    {
        if (_tracked.TryRemove(scope, out var tracked))
            Unsubscribe(tracked);
        _bound.TryRemove(scope, out _);
    }

    public bool TryGetSnapshot(string scope, out KernelGeometrySnapshot snapshot)
    {
        snapshot = default;

        var host = ResolveHost(scope);
        if (host == null || host.IsDisposed || host.Disposing)
            return false;

        // 无几何真源（测试态）→ 不提供快照，回路按「提醒即调度」语义工作。
        if (_hostBasisSystem == null)
            return false;

        if (HostBasisSystem.TryBuildGeometrySnapshot(host) is not { IsValid: true } built)
            return false;

        snapshot = new KernelGeometrySnapshot
        {
            Width = built.Width,
            Height = built.Height,
            OriginX = built.OriginX,
            OriginY = built.OriginY,
            DeviceDpi = built.DeviceDpi,
        };
        return true;
    }

    public HostReadiness Classify(string scope)
        => _readinessResolver?.Invoke(scope) ?? HostBasisSystem.ClassifyHost(ResolveHost(scope));

    public int ResolveDeviceDpi(LayoutNodeId node) => 0;

    public int Apply(string scope, IReadOnlyList<LayoutWrite> writes) => 0;

    public bool RequiresReflowAfterApply => false;

    public void BeginBatch()
    {
        var host = ResolveHost(_activeScope);
        _batchHost = host is { IsDisposed: false, Disposing: false } ? host : null;
        _batchHost?.SuspendLayout();
    }

    public void EndBatch()
    {
        var host = _batchHost;
        _batchHost = null;
        if (host == null)
            return;

        // true = 一次到位；异常路径也必须恢复，否则宿主永久挂起布局。
        try { host.ResumeLayout(true); }
        catch { /* 宿主已释放：布局状态已无意义 */ }
    }

    private string? _activeScope;

    private Control? ResolveHost(string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
            return null;
        return _bound.TryGetValue(scope, out var bound) ? bound : _resolve(scope);
    }

    private static void Unsubscribe(Tracked tracked)
    {
        try
        {
            tracked.Host.Resize -= tracked.Handler;
            tracked.Host.Move -= tracked.Handler;
        }
        catch { /* 控件已释放，退订可忽略 */ }
    }
}
