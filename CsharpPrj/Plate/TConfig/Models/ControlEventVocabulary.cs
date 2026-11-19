namespace TConfig;

/// <summary>
/// 控件事件词表（唯一来源）：小写事件名 → WinForms 事件名。
/// 配置校验（FrontEndDriven.Shared.EventHelper）与运行期别名注册（Modules.Composition.MetaCommand.WinFormsControlService）
/// 共用本表，避免两套词表各自漂移（此前 52 条 vs 14 条）。
/// 注意：本表只是词表；「事件→命令动作」的映射由 EventTypeMapper 负责，二者不合并。
/// </summary>
public static class ControlEventVocabulary
{
    /// <summary>标准事件条目（小写名，事件属性名）。</summary>
    public static readonly (string LowerName, string PascalName)[] Entries =
    {
        ("click", "Click"),
        ("doubleclick", "DoubleClick"),
        ("textchanged", "TextChanged"),
        ("selectedindexchanged", "SelectedIndexChanged"),
        ("selectedvaluechanged", "SelectedValueChanged"),
        ("checkedchanged", "CheckedChanged"),
        ("valuechanged", "ValueChanged"),
        ("enter", "Enter"),
        ("leave", "Leave"),
        ("gotfocus", "GotFocus"),
        ("lostfocus", "LostFocus"),
        ("keydown", "KeyDown"),
        ("keypress", "KeyPress"),
        ("keyup", "KeyUp"),
        ("mousedown", "MouseDown"),
        ("mouseenter", "MouseEnter"),
        ("mouseleave", "MouseLeave"),
        ("mousemove", "MouseMove"),
        ("mouseup", "MouseUp"),
        ("mouseclick", "MouseClick"),
        ("mousedoubleclick", "MouseDoubleClick"),
        ("mousehover", "MouseHover"),
        ("mousewheel", "MouseWheel"),
        ("resize", "Resize"),
        ("sizechanged", "SizeChanged"),
        ("paint", "Paint"),
        ("visiblechanged", "VisibleChanged"),
        ("enabledchanged", "EnabledChanged"),
        ("dragdrop", "DragDrop"),
        ("dragenter", "DragEnter"),
        ("dragleave", "DragLeave"),
        ("dragover", "DragOver"),
        ("scroll", "Scroll"),
        ("validating", "Validating"),
        ("validated", "Validated"),
        ("itemclick", "ItemClick"),
        ("itemselectionchanged", "ItemSelectionChanged"),
        ("afterselect", "AfterSelect"),
        ("beforeexpand", "BeforeExpand"),
        ("afterexpand", "AfterExpand"),
        ("beforecollapse", "BeforeCollapse"),
        ("aftercollapse", "AfterCollapse"),
        ("nodeclick", "NodeMouseClick"),
        ("selectionchanged", "SelectionChanged"),
        ("message", "MessageReceived"),
        ("cellclick", "CellClick"),
        ("cellcontentclick", "CellContentClick"),
        ("rowenter", "RowEnter"),
        ("rowleave", "RowLeave"),
        ("splittermoved", "SplitterMoved"),
        ("formclosing", "FormClosing"),
        ("formclosed", "FormClosed"),
        ("load", "Load"),
        ("shown", "Shown"),
        ("activated", "Activated"),
        ("deactivate", "Deactivate"),
        ("helprequested", "HelpRequested"),
    };

    private static readonly HashSet<string> LowerNames = new(
        Entries.Select(e => e.LowerName),
        StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> PascalMap = new(
        Entries.ToDictionary(e => e.LowerName, e => e.PascalName),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>全部标准事件的小写名（大小写不敏感）。</summary>
    public static IReadOnlyCollection<string> StandardEventNames => LowerNames;

    /// <summary>是否属于标准事件词表（大小写不敏感）。</summary>
    public static bool IsKnown(string? eventName)
        => !string.IsNullOrEmpty(eventName) && LowerNames.Contains(eventName);

    /// <summary>小写事件名转事件属性名；未登记时退化为首字母大写。</summary>
    public static string ToPascalCase(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        return PascalMap.TryGetValue(name, out var mapped) ? mapped : char.ToUpper(name[0]) + name[1..];
    }
}
