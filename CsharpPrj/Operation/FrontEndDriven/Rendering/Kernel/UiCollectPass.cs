#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 唯一遍历点：一次事务只遍历控件树一次，产出 <see cref="UiWorld"/>。
/// <para>WinForms 语义：<c>Controls</c> 已包含 SplitContainer.Panel1/Panel2 与 TabControl.TabPages，不另做特判；
/// 若将来需要排除，必须改本类而不是各消费者。</para>
/// <para>禁止读 <c>Control.Handle</c>（强制建句柄），ControlId 取 <c>Name</c>，无名时用类型+序号。</para>
/// </summary>
internal static class UiCollectPass
{
    private static long _revision;

    internal static UiWorld Collect(Control root)
    {
        var nodes = new List<UiNode>(256);
        Walk(root, nodes, new Dictionary<string, int>(StringComparer.Ordinal));
        var revision = Interlocked.Increment(ref _revision);
        return new UiWorld(nodes, revision);
    }

    private static void Walk(Control control, List<UiNode> nodes, Dictionary<string, int> seen)
    {
        if (control is null || control.IsDisposed)
            return;

        var id = ResolveId(control, seen);
        nodes.Add(new UiNode(
            ControlId: id,
            DeclId: string.IsNullOrEmpty(control.Name) ? null : control.Name,
            Kind: control.GetType().Name,
            Bounds: new UiRect(control.Left, control.Top, control.Width, control.Height),
            Dpi: SafeDpi(control),
            Visible: control.Visible,
            MaterialRef: null,
            Channel: ResolveChannel(control),
            SurfaceSlot: null,
            TextKey: null,
            State: UiNodeState.Normal)
        {
            Source = control
        });

        foreach (Control child in control.Controls)
            Walk(child, nodes, seen);
    }

    private static string ResolveId(Control control, Dictionary<string, int> seen)
    {
        var name = control.Name;
        if (string.IsNullOrEmpty(name))
            name = control.GetType().Name;

        if (!seen.TryGetValue(name, out var ordinal))
        {
            seen[name] = 0;
            return name;
        }

        ordinal++;
        seen[name] = ordinal;
        return name + "#" + ordinal.ToString();
    }

    private static int SafeDpi(Control control)
    {
        try
        {
            return control.DeviceDpi;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static UiChannel ResolveChannel(Control control)
        => control.GetType().Name.ToLowerInvariant() switch
        {
            "htmlviewer" => UiChannel.Html,
            "markdownviewer" => UiChannel.Html,
            _ => UiChannel.Property
        };
}
