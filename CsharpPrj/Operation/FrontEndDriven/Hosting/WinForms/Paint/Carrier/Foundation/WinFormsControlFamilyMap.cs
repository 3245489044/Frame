#nullable enable

using System;
using System.Windows.Forms;
using FrontEndDriven.InputSurface;
using Share.Conversation.Rendering.Surface;

namespace FrontEndDriven.WinForms.Paint.Carrier.Foundation;

/// <summary>
/// WinForms 控件类型 → 表面族键（唯一映射点）。
/// <para>族声明/注册表在 Share.Conversation.Rendering.Surface（载体无关）；此处只做运行时类型识别。</para>
/// </summary>
public static class WinFormsControlFamilyMap
{
    /// <summary>未登记控件类型的显式族键（禁隐式把类型名当族键）。</summary>
    public const string UnsupportedTypeKey = "unsupported";

    /// <summary>按控件与描述符类型解析族（描述符键优先，运行时类型兜底）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="typeKey">描述符类型键（可空）。</param>
    public static SurfaceControlFamilySpec? Resolve(Control? control, string? typeKey)
    {
        var byDescriptor = SurfaceControlFamilyRegistry.For(typeKey);
        if (byDescriptor is not null) return byDescriptor;
        return control is null ? null : SurfaceControlFamilyRegistry.For(RuntimeKey(control));
    }

    /// <summary>
    /// 输入面兑现入口（shadow）：运行时类型识别 → 语义 profile → 逐部件有效出口。
    /// <para>控件类型只在本方法（识别边界）读取一次；解析器不读控件实例，也不写任何控件属性。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="typeKey">描述符类型键（可空；优先于运行时识别）。</param>
    /// <param name="hostFace">宿主 face 事实。</param>
    public static InputSurfacePlan InputSurfacePlanOf(
        Control control, string? typeKey, InputHostFace hostFace)
    {
        ArgumentNullException.ThrowIfNull(control);

        var facts = InputFactsOf(control, typeKey);
        return InputSurfacePolicy.PlanForControl(
            facts.TypeKey, facts.Multiline, facts.Editable, InputSurfaceCarrierKind.WinForms, hostFace);
    }

    /// <summary>
    /// 一次类型识别产出的输入事实（TypeKey/Multiline/Editable）。
    /// <para>供本类与皮肤输入路径共用的只读投影；不读取或写入控件值，也不改变 descriptor 优先规则。
    /// <see cref="TextInputPathBinding"/> 是否采用由该文件负责，避免与并行修改重叠。</para>
    /// </summary>
    public static WinFormsInputControlFacts InputFactsOf(Control control, string? typeKey)
    {
        ArgumentNullException.ThrowIfNull(control);

        // RichTextBox 与 TextBox 共享 TextBoxBase 族键；输入 profile 必须显式区分富文本。
        var type = string.IsNullOrWhiteSpace(typeKey)
            ? control is RichTextBox ? "richtextbox" : RuntimeKey(control)
            : typeKey!.Trim().ToLowerInvariant();
        var multiline = control is TextBoxBase { Multiline: true };
        var editable = control is ComboBox combo
            ? combo.DropDownStyle != ComboBoxStyle.DropDownList
            : (bool?)null;
        return new WinFormsInputControlFacts(type, multiline, editable);
    }

    /// <summary>
    /// 运行时类型 → 族键。
    /// <para>未登记类型 ⇒ <see cref="UnsupportedTypeKey"/>（显式事实）；禁再按 <c>ToLowerInvariant()</c>
    /// 生成"碰巧存在"的族键（未知载体不得被静默当普通节点，分析 11.17 E13/X10）。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    public static string RuntimeKey(Control control)
        => control switch
        {
            SplitterPanel => "splitterpanel",
            SplitContainer => "splitcontainer",
            CheckBox => "checkbox",
            ButtonBase => "button",
            TextBoxBase => "textbox",
            ListView => "listview",
            ListBox => "listbox",
            ComboBox => "combobox",
            TreeView => "treeview",
            GroupBox => "groupbox",
            Label => "label",
            TableLayoutPanel => "tablelayoutpanel",
            FlowLayoutPanel => "flowlayoutpanel",
            UserControl => "usercontrol",
            Panel => "panel",
            StatusStrip => "statusstrip",
            MenuStrip => "menustrip",
            ToolStrip => "toolstrip",
            ProgressBar => "progressbar",
            TrackBar => "trackbar",
            NumericUpDown => "numericupdown",
            DateTimePicker => "datetimepicker",
            _ => UnsupportedTypeKey,
        };
}

/// <summary>输入策略所需的最小控件事实集（不含控件实例，策略层不得再自行解释类型）。</summary>
public readonly record struct WinFormsInputControlFacts(string TypeKey, bool Multiline, bool? Editable);
