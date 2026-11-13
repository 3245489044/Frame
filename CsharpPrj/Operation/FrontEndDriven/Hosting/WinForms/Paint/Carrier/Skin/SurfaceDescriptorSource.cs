#nullable enable

using System;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Kernel;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// A2：把 <see cref="SplitterPanel"/> 从“被实体查询过滤”补回描述符树。
/// <para>只绑定物理 HWND（Panel1/Panel2）到父 <see cref="SplitContainer"/> 的材质，不改布局/报告查询。</para>
/// <para>面板描述符由调用方（Applier，持有 <c>ControlDescriptor</c>）经工厂构造，Paint 侧只依赖
/// <see cref="ISurfaceDescriptor"/> —— 避免 Paint 反向引用 Applier 的具体 DTO。</para>
/// </summary>
public static class SurfaceDescriptorSource
{
    /// <summary>为两个 SplitterPanel 绑定父级表面（幂等）。</summary>
    /// <param name="split">目标 SplitContainer。</param>
    /// <param name="panelDescriptorFactory">面板描述符工厂（继承父级 SkinRefs/Issues 由调用方负责）。</param>
    /// <returns>是否至少绑定了一个面板。</returns>
    public static bool BindInheritedPanels(
        SplitContainer split,
        Func<SplitterPanel, ISurfaceDescriptor> panelDescriptorFactory)
    {
        var bound = false;
        bound |= Bind(split.Panel1, panelDescriptorFactory);
        bound |= Bind(split.Panel2, panelDescriptorFactory);
        if (!bound)
        {
            FrontEndDrivenLog.Log("SurfaceDescriptorSource_unbound", new
            {
                type = split.GetType().Name,
                name = split.Name,
                reason = "splitter-panel-missing",
            });
        }

        return bound;
    }

    private static bool Bind(SplitterPanel panel, Func<SplitterPanel, ISurfaceDescriptor> panelDescriptorFactory)
    {
        if (panel is null) return false;
        SkinDecorator.Attach(panel, panelDescriptorFactory(panel));
        return true;
    }
}
