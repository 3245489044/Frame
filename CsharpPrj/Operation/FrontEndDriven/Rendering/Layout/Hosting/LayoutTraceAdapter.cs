#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using Modules.Frameworks.LayoutKernel.Abstractions;

namespace FrontEndDriven.ControlRender.Layout.Hosting;

/// <summary>
/// 内核追踪 → FED 日志门面：中性键映射回既有事件名（逐字不变），并补齐只有宿主才知道的字段
/// （控件类型/客户区/窗体状态/父面板客户区）。内核侧不出现业务事件名，也不承载控件事实。
/// </summary>
internal sealed class LayoutTraceAdapter : ILayoutTrace
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["runtime.scope_untracked"] = "LayoutSubsystem_untracked",
        ["runtime.geometry_probe"] = "LayoutFirstShow_geometry",
        ["runtime.geometry_unchanged"] = "LayoutSubsystem_geometry_unchanged",
        ["runtime.geometry_suppressed"] = "LayoutSubsystem_geometry_suppressed_in_project",
        ["runtime.reflow_probe"] = "LayoutFirstShow_reflow",
        ["runtime.convergence_blocked"] = "LayoutSubsystem_convergence_blocked",
        ["runtime.convergence_retrying"] = "LayoutSubsystem_convergence_retrying",
        ["runtime.reflow_unconverged"] = "LayoutSubsystem_reflow_unconverged",
        ["runtime.round_deferred"] = "LayoutSubsystem_geometry_deferred_next_round",
        ["runtime.first_reflow_geometry"] = "LayoutSubsystem_first_reflow_geometry",
        ["runtime.geometry_refired"] = "LayoutSubsystem_geometry_refired_after_project",
        ["runtime.basis_drift"] = "LayoutSubsystem_basis_drift_in_reflow",
        ["runtime.reflow_converged"] = "LayoutSubsystem_reflow_converged",
        ["runtime.reflow_done"] = "LayoutSubsystem_reflow",
        ["runtime.geometry_drained"] = "LayoutSubsystem_geometry_deferred_drained",
        ["runtime.convergence_revived"] = "LayoutSubsystem_convergence_revived",
        ["runtime.zero_yield"] = "LayoutSubsystem_zero_yield_projection",
        ["runtime.convergence_abandoned"] = "LayoutSubsystem_convergence_abandoned",
    };

    private readonly Func<string, Control?> _resolve;

    internal LayoutTraceAdapter(Func<string, Control?> resolve)
        => _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));

    public void Log(string key, IReadOnlyDictionary<string, object?> fields)
    {
        var name = Names.TryGetValue(key, out var legacy) ? legacy : key;

        object payload = name switch
        {
            "LayoutSubsystem_first_reflow_geometry" => EnrichFirstReflow(fields),
            "LayoutSubsystem_convergence_abandoned" => EnrichAbandon(fields),
            "LayoutFirstShow_reflow" when !fields.ContainsKey("hostClient") => WithHostClient(fields),
            _ => fields,
        };

        FrontEndDrivenLog.Log(name, payload);
    }

    private Control? ResolveHost(IReadOnlyDictionary<string, object?> fields)
        => fields.TryGetValue("scope", out var scope) && scope is string s ? _resolve(s) : null;

    private Dictionary<string, object?> WithHostClient(IReadOnlyDictionary<string, object?> fields)
    {
        var host = ResolveHost(fields);
        var copy = new Dictionary<string, object?>(fields)
        {
            ["hostClient"] = host == null ? "null" : $"{host.ClientSize.Width}x{host.ClientSize.Height}",
        };
        return copy;
    }

    private Dictionary<string, object?> EnrichFirstReflow(IReadOnlyDictionary<string, object?> fields)
    {
        var host = ResolveHost(fields);
        var form = host?.FindForm();
        var copy = new Dictionary<string, object?>(fields)
        {
            ["hostType"] = host?.GetType().Name ?? "<null>",
            ["hostClient"] = host == null ? "null" : $"{host.ClientSize.Width}x{host.ClientSize.Height}",
            ["hostBounds"] = host == null ? "null" : $"{host.Left},{host.Top}",
            ["hostVisible"] = host?.Visible ?? false,
            ["formClient"] = form == null ? "null" : $"{form.ClientSize.Width}x{form.ClientSize.Height}",
            ["formState"] = form?.WindowState.ToString(),
        };
        return copy;
    }

    private Dictionary<string, object?> EnrichAbandon(IReadOnlyDictionary<string, object?> fields)
    {
        var host = ResolveHost(fields);
        var parent = host?.Parent;
        var copy = new Dictionary<string, object?>(fields)
        {
            ["host"] = host?.Name ?? "<null>",
            ["hostClient"] = host == null ? "<null>" : $"{host.ClientSize.Width}x{host.ClientSize.Height}",
            ["parentClient"] = parent == null ? "<null>" : $"{parent.ClientSize.Width}x{parent.ClientSize.Height}",
        };
        return copy;
    }
}
