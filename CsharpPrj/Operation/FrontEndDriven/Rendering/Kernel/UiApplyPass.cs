#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 唯一 WinForms 写面（I2）：本类是 <c>Control.Bounds</c> 的唯一 Apply 入口。
/// <para>M1/M2 影子期**不得调用**（<see cref="UiTransaction"/> 默认 applyEnabled=false）；
/// M3 切主时只改事务开关，不同步开启第二个写者。</para>
/// </summary>
internal static class UiApplyPass
{
    internal static int ApplyWinForms(FramePlan plan, UiWorld world)
    {
        if (!plan.Changed || plan.Layout.Changed.Count == 0)
            return 0;

        var byId = new Dictionary<string, UiNode>(StringComparer.Ordinal);
        foreach (var node in world.Nodes)
            byId[node.ControlId] = node;

        var applied = 0;
        foreach (var entry in plan.Layout.Changed)
        {
            if (!byId.TryGetValue(entry.ControlId, out var node))
                continue;
            if (node.Source is not Control control || control.IsDisposed)
                continue;

            var target = new Rectangle(entry.Bounds.X, entry.Bounds.Y, entry.Bounds.Width, entry.Bounds.Height);
            if (control.Bounds == target)
                continue;

            control.Bounds = target;
            applied++;
        }

        return applied;
    }
}

/// <summary>唯一呈现入口（I4/I5）：无变化返回 <see cref="PresentTicket.None"/>，调用方不得自行判断。</summary>
internal static class UiPresentPass
{
    internal static PresentTicket Present(FramePlan plan, FrameFacts facts)
    {
        if (!plan.Changed)
            return PresentTicket.None;

        var sections = new List<string>(4);
        if (plan.Layout.Changed.Count > 0) sections.Add("layout");
        if (plan.Material.Changed.Count > 0) sections.Add("material");
        if (plan.Surface.Changed.Count > 0) sections.Add("surface");
        if (plan.Html.Changed.Count > 0) sections.Add("html");

        return new PresentTicket("f" + plan.Revision.ToString(), facts, sections);
    }
}
