
#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using FrontEndDriven.Abstractions;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.Protocol;
using FrontEndDriven.Validation;
using Modules.LayoutAnalysis.UIInspector;

namespace FrontEndDriven.Shared.Utils;

public static class PropertyApplier
{
    public static void ApplyProperties(
        Control control,
        Dictionary<string, object?> properties,
        ISplitterAdapter adapter,
        Point? ecsParentOrigin = null)
    {
        if (control == null) throw new ArgumentNullException(nameof(control));
        if (properties == null || properties.Count == 0) return;

        bool hasLeft = TryGetInt(properties, UIProtocol.Prop_Left, out var left);
        bool hasTop = TryGetInt(properties, UIProtocol.Prop_Top, out var top);
        bool hasWidth = TryGetInt(properties, UIProtocol.Prop_Width, out var width);
        bool hasHeight = TryGetInt(properties, UIProtocol.Prop_Height, out var height);

        if (hasLeft || hasTop || hasWidth || hasHeight)
        {
            int curLeft = hasLeft ? left : control.Left;
            int curTop = hasTop ? top : control.Top;
            int curWidth = hasWidth ? width : control.Width;
            int curHeight = hasHeight ? height : control.Height;

            // F5·写路径 ECS 单一权威：优先用 ECS 父原点（纯 ECS）换算父相对 = 全局 form 坐标 − ECS 父原点，
            // 替代物理父链 ToParentRelative 换算——统一坐标写源，消除「物理父链未就位 → 把 ECS 全局坐标当父相对」漂移。
            // 无 ECS 上下文（测试态/装配期）回退物理父链换算，保持既有语义（契约不变）。
            var rel = ResolveParentRelative(control, curLeft, curTop, ecsParentOrigin);
            ApplyBounds(control, rel.X, rel.Y, curWidth, curHeight, adapter);
        }

        if (properties.TryGetValue(UIProtocol.Prop_Name, out var name) && name != null)
            control.Name = name.ToString();
        if (properties.TryGetValue(UIProtocol.Prop_Text, out var text) && text != null)
            adapter.SetText(control, text.ToString());
        if (properties.ContainsKey(UIProtocol.Prop_Enabled))
            adapter.SetEnabled(control, GetBool(properties, UIProtocol.Prop_Enabled));
        if (properties.ContainsKey(UIProtocol.Prop_Visible))
            adapter.SetVisible(control, GetBool(properties, UIProtocol.Prop_Visible));

        if (properties.TryGetValue(UIProtocol.Prop_FontFamily, out var ff) && ff != null)
            ApplyFontProperties(control, properties, ff.ToString(), adapter);
        else if (properties.ContainsKey(UIProtocol.Prop_FontSize) ||
                 properties.ContainsKey(UIProtocol.Prop_FontBold) ||
                 properties.ContainsKey(UIProtocol.Prop_FontItalic) ||
                 properties.ContainsKey(UIProtocol.Prop_FontUnderline))
        {
            var currentFontName = control.Font.FontFamily.Name;
            ApplyFontProperties(control, properties, currentFontName, adapter);
        }

        if (properties.TryGetValue(UIProtocol.Prop_ForeColor, out var fc) && fc != null)
            adapter.SetForeColor(control, fc.ToString());
        if (properties.TryGetValue(UIProtocol.Prop_BackColor, out var bc) && bc != null)
            adapter.SetBackColor(control, bc.ToString());

        // M2·布局意图化：原生 Dock/Anchor 接管（优先于像素 Bounds；dock/anchor 实体不产出 Left/Top/Width/Height）
        if (properties.TryGetValue(UIProtocol.Prop_Dock, out var dock))
        {
            if (dock is string dockStr && !string.IsNullOrWhiteSpace(dockStr))
            {
                if (Enum.TryParse<DockStyle>(dockStr, true, out var dockStyle))
                {
                    control.Dock = dockStyle;
                    FrontEndDrivenLog.Log("PropertyApplier_Dock_applied",
                        new { controlName = control.Name, dock = dockStyle.ToString() });
                }
                else
                {
                    FrontEndDrivenLog.Log("PropertyApplier_Dock_parse_failed",
                        new { controlName = control.Name, dockRaw = dockStr });
                }
            }
            else if (dock is null || (dock is string emptyDock && string.IsNullOrWhiteSpace(emptyDock)))
            {
                // 目标删除 dock 键（差异集值为 null）⇒ 回退默认 None，否则旧 Dock 永久残留。
                control.Dock = DockStyle.None;
            }
        }

        if (properties.TryGetValue(UIProtocol.Prop_Anchor, out var anchor))
        {
            if (anchor is string anchorStr && !string.IsNullOrWhiteSpace(anchorStr))
            {
                control.Anchor = ParseAnchor(anchorStr);
            }
            else if (anchor is null || (anchor is string emptyAnchor && string.IsNullOrWhiteSpace(emptyAnchor)))
            {
                // 目标删除 anchor 键 ⇒ 回退 WinForms 默认锚定（Top|Left），否则旧锚定永久残留。
                control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            }
        }

        if (TryGetInt(properties, UIProtocol.Prop_BorderWidth, out var borderWidth)
            && borderWidth > 0)
        {
            string borderColor = "Black";
            if (properties.TryGetValue(UIProtocol.Prop_BorderColor, out var bclr) && bclr != null)
                borderColor = bclr.ToString()!;
            adapter.SetBorderStyle(control, borderWidth, borderColor);
        }

        if (TryGetInt(properties, UIProtocol.Prop_SplitterDistance, out var dist))
            adapter.SetSplitterDistance(control, dist);
    }

    /// <summary>
    /// 布局写入内核（Bounds 单一权威）：所有语义层 Bounds 写入都必须经过此处——
    /// 像素属性路径（<see cref="ApplyProperties"/>）与比例投影路径（LayoutProjector）共用同一适配逻辑。
    /// 按控件能力适配后再落到物理适配器，使「声明尺寸被原生能力静默改写」不会因路径不同而漏修（B3 根因）。
    /// </summary>
    public static void ApplyBounds(
        Control control, int left, int top, int width, int height, ISplitterAdapter adapter)
    {
        if (control == null) throw new ArgumentNullException(nameof(control));
        if (adapter == null) throw new ArgumentNullException(nameof(adapter));

        // S3·布局应用类型感知：SetBounds 前按控件类型适配，保证「同一布局意图 → 同一物理结果」（StateSnapshot 确定性）。
        // D3：适配判据不再在本方法手写第二份——统一读 ControlSizeCapability 能力表（含 multiline 例外），
        // 使「声明期校验说会被忽略」与「写入期实际怎么适配」同源，不再一份表一份 if。
        var sizeRule = ControlSizeCapability.Resolve(
            control.GetType().Name,
            control is TextBoxBase { Multiline: true });
        switch (sizeRule.Adaptation)
        {
            case SizeAdaptation.LayoutKernelAutoSizeOff when control is TextBoxBase textBoxBase:
                // TextBoxBase：AutoSize=true 会把 SetBounds 高度回缩为单行高（outputTextBox 412x21、node3DStatus 32px 根因），
                // 应用前强制关闭，布局高度统一由 ECS 驱动——适配只存在于内核，投影路径不再各自为政。
                textBoxBase.AutoSize = false;
                break;
        }

        adapter.SetBounds(control, left, top, width, height);
    }

    private static void ApplyFontProperties(
        Control control,
        Dictionary<string, object?> properties,
        string fontFamily,
        IControlAdapter adapter)
    {
        // 未指定 FontSize 时传 0，交由适配器兜底保留控件当前字号（原 9f 默认掩盖"未指定"状态）
        float fontSize = 0;
        if (properties.TryGetValue(UIProtocol.Prop_FontSize, out var fs) && fs != null)
            float.TryParse(fs.ToString(), out fontSize);
        bool bold = GetBool(properties, UIProtocol.Prop_FontBold);
        bool italic = GetBool(properties, UIProtocol.Prop_FontItalic);
        bool underline = GetBool(properties, UIProtocol.Prop_FontUnderline);
        adapter.SetFont(control, fontFamily, fontSize, bold, italic, underline);
    }

    /// <summary>解析 Anchor 组合字符串（如 "Left,Right,Top,Bottom"）为 AnchorStyles 位组合。</summary>
    private static AnchorStyles ParseAnchor(string value)
    {
        var result = AnchorStyles.None;
        foreach (var part in value.Split(',',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<AnchorStyles>(part, true, out var style))
                result |= style;
        }

        return result;
    }

    /// <summary>父相对解析：ECS 父原点优先（纯 ECS 单一权威）；无 ECS 上下文时物理父链 ToParentRelative 兜底。</summary>
    private static Point ResolveParentRelative(Control control, int left, int top, Point? ecsParentOrigin)
    {
        if (ecsParentOrigin.HasValue)
            return new Point(left - ecsParentOrigin.Value.X, top - ecsParentOrigin.Value.Y);
        return LayoutCoordinateResolver.ToParentRelative(control, left, top);
    }

    public static bool TryGetInt(Dictionary<string, object?> dict, string key, out int value)
    {
        value = 0;
        if (dict.TryGetValue(key, out var obj) && obj != null)
        {
            if (obj is int i) { value = i; return true; }
            return int.TryParse(obj.ToString(), out value);
        }
        return false;
    }

    public static string? GetString(Dictionary<string, object?> dict, string key)
    {
        if (dict.TryGetValue(key, out var value) && value != null)
            return value.ToString() ?? string.Empty;
        return string.Empty;
    }

    public static bool GetBool(Dictionary<string, object?> dict, string key)
    {
        if (dict.TryGetValue(key, out var value) && value != null)
        {
            if (value is bool b) return b;
            if (bool.TryParse(value.ToString(), out var parsed)) return parsed;
        }
        return false;
    }
}