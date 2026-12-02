#nullable enable

using System.Globalization;
using System.Text;
using Modules.Parsing.Markup;
using TConfig;

namespace UiBackend.Html;

/// <summary>
/// HTML 控件工厂——JSON type → DOM 模板的语义映射（与 WinForms ControlTypeRegistry 共用同一份 type 词表，
/// 差异仅在物理元素形态；缺省回退 div）。所有元素带 data-name（脚本 target / 参数 source 用）；
/// 标签/属性/文本一律经 <see cref="MarkupTag"/> + <see cref="MarkupAttrBatch"/>（属性名校验与编码单源）。
/// P5：listview/combobox/treeview/tabcontrol 等 WinForms 化词表为<b>兼容迁移层</b>；新样式优先原生
/// <c>&lt;span&gt;/&lt;textarea&gt;/&lt;button&gt;</c> + CSS 类（label 词表落原生 &lt;span&gt;，本工厂多数 case 已产原生元素）。
/// </summary>
public static class HtmlControlFactory
{
    /// <summary>控件发射方言：属性值编码同 HTML；空元素用 <c>&gt;</c>（与历史产物逐字一致）。</summary>
    private static readonly MarkupDialect ControlDialect = new(
        name: "html-control",
        encodeText: System.Net.WebUtility.HtmlEncode,
        encodeAttr: System.Net.WebUtility.HtmlEncode,
        boolStyle: MarkupBoolStyle.Bare,
        voidStyle: MarkupVoidStyle.Plain);

    /// <summary>是否容器类型（子控件应渲染进内部）。容器词表唯一真源 = 共享语义层 <see cref="TConfig.Controls.ControlTypeCatalog"/>。</summary>
    public static bool IsContainer(string type) => TConfig.Controls.ControlTypeCatalog.IsContainer(type);

    /// <summary>
    /// 渲染单元素 HTML（含子控件递归，<paramref name="childrenHtml"/> 为已投影好的子元素 HTML）。
    /// <paramref name="styleCss"/> 为布局投影产出的定位样式（position:absolute;left..px;...）。
    /// </summary>
    /// <param name="tabLabelFormat">tab 无文本时的回退文案格式（<c>{0}</c> = 序号；默认「页 {0}」）。</param>
    public static string RenderElement(
        ControlConfig config,
        string styleCss,
        string childrenHtml = "",
        string tabLabelFormat = "页 {0}")
    {
        var text = MarkupTag.Text(config.Text);
        var type = (config.Type ?? "div").ToLowerInvariant();
        var clickCmd = HasClickEvent(config) ? "event:click" : null;

        switch (type)
        {
            case "label":
                return MarkupTag.Element("span", WithStyle(BaseAttrs(config), styleCss), UiMarkup.Trusted(text), ControlDialect);

            case "textbox":
                return config.Multiline == true
                    ? MarkupTag.Element(
                        "textarea",
                        WithStyle(TextAttrs(config), styleCss).AddIfAny("placeholder", config.Placeholder),
                        UiMarkup.Trusted(text),
                        ControlDialect)
                    : MarkupTag.Void(
                        "input",
                        WithStyle(TextAttrs(config, "text"), styleCss)
                            .AddIfAny("placeholder", config.Placeholder)
                            .Add("value", config.Text ?? string.Empty),
                        ControlDialect);

            case "richtextbox":
            {
                // 标记开关关闭 ⇒ 保持旧行为（普通容器 div，不产部件键）。
                if (SurfacePartsOf(type, config) is null)
                {
                    return MarkupTag.Element(
                        "div",
                        WithStyle(BaseAttrs(config).Class("container", "container"), styleCss),
                        UiMarkup.Trusted(childrenHtml),
                        ControlDialect);
                }

                // RichTextBox 显式映射为可编辑富文本宿主：不得静默落成不可编辑 div。
                return MarkupTag.Element(
                    "div",
                    WithStyle(TextAttrs(config).Add("contenteditable", "true"), styleCss),
                    UiMarkup.Trusted(text),
                    ControlDialect);
            }

            case "button":
                return MarkupTag.Element(
                    "button",
                    WithStyle(BaseAttrs(config, "button").AddIfAny("data-cmd", clickCmd), styleCss),
                    UiMarkup.Trusted(text),
                    ControlDialect);

            case "listview":
                return MarkupTag.Element(
                    "ul",
                    WithStyle(BaseAttrs(config).Class("list", "list"), styleCss),
                    UiMarkup.Trusted(RenderItems(config.Items)),
                    ControlDialect);

            case "combobox":
                return MarkupTag.Element(
                    "select",
                    WithStyle(BaseAttrs(config), styleCss),
                    UiMarkup.Trusted(RenderOptions(config.Items, config.SelectedIndex)),
                    ControlDialect);

            case "treeview":
                return MarkupTag.Element(
                    "ul",
                    WithStyle(BaseAttrs(config).Class("tree", "tree"), styleCss),
                    UiMarkup.Trusted(RenderItems(config.Items)),
                    ControlDialect);

            case "checkbox":
            case "radiobutton":
            {
                var input = WithStyle(
                                 new MarkupAttrBatch(ControlDialect)
                                     .Add("type", type == "checkbox" ? "checkbox" : "radio")
                                     .Name(config.Name),
                                 styleCss: null)
                             .AddIfAny("data-cmd", clickCmd)
                             .Bool("checked", config.Checked == true);
                var labelAttrs = new MarkupAttrBatch(ControlDialect)
                    .AddIfAny("data-surface-part", SurfacePartOf(type))
                    .Add("style", styleCss);
                AddPartAttrs(labelAttrs, type, config);
                var label = MarkupTag.Element(
                    "label",
                    labelAttrs,
                    UiMarkup.Trusted(MarkupTag.Void("input", WithLayout(input, config), ControlDialect) + text),
                    ControlDialect);
                return label;
            }

            case "numericupdown":
                return MarkupTag.Void(
                    "input",
                    WithStyle(TextAttrs(config, "number"), styleCss)
                        .AddIfAny("placeholder", config.Placeholder)
                        .Add("value", config.Value.ToString()),
                    ControlDialect);

            case "htmlviewer":
            case "markdownviewer":
            {
                // 富文本宿主：初始文本 encode 入内，运行期内容经 DOM 桥 set（innerHTML）注入；
                // 路线 A：声明 backend:"web" 时输出 data-backend，供页面 JS/CSS 走原生布局。
                var attrs = BaseAttrs(config)
                    .AddIfAny("data-backend", config.Backend)
                    .Class("host", "host");
                return MarkupTag.Element("div", WithStyle(attrs, styleCss), UiMarkup.Trusted(text), ControlDialect);
            }

            case "tabcontrol":
                return RenderTabControl(config, styleCss, childrenHtml, tabLabelFormat);

            default: // panel/groupbox/form/container/未知 → 容器或未知回退
                return MarkupTag.Element(
                    "div",
                    WithStyle(BaseAttrs(config).Class("container", "container"), styleCss),
                    UiMarkup.Trusted(childrenHtml),
                    ControlDialect);
        }
    }

    private static MarkupAttrBatch BaseAttrs(ControlConfig config, string? type = null)
    {
        var attrs = new MarkupAttrBatch(ControlDialect);
        if (type is not null) attrs.Add("type", type);
        attrs.Name(config.Name);
        var controlType = (config.Type ?? "div").ToLowerInvariant();
        attrs.AddIfAny("data-surface-part", SurfacePartOf(controlType));
        AddPartAttrs(attrs, controlType, config);
        return WithLayout(attrs, config);
    }

    /// <summary>元素可承载的部件词（DOM 能表达的那些；平台弹层部件不落标记）。</summary>
    private static readonly string[] TextElementParts =
        { "face", "value", "placeholder", "caret", "selection", "scroll" };

    private static readonly string[] ChoiceElementParts = { "face", "value" };

    private static readonly string[] ButtonElementParts = { "face", "label" };

    /// <summary>把共享计划的适用部件收敛成当前元素的可标记子集（无部件 ⇒ 不产属性）。</summary>
    private static void AddPartAttrs(MarkupAttrBatch attrs, string controlType, ControlConfig config)
    {
        var parts = SurfacePartsOf(controlType, config);
        if (parts is { Count: > 0 }) attrs.Add("data-part", string.Join(" ", parts));
    }

    /// <summary>
    /// 读数映射（唯一来源 = Operation 注入的 <see cref="HtmlSurfacePartResolver"/>）：
    /// 未注入/未登记/开关关闭 ⇒ null，不产 <c>data-part</c>。
    /// </summary>
    private static IReadOnlyList<string>? SurfacePartsOf(string controlType, ControlConfig config)
    {
        var editable = controlType switch
        {
            "combobox" => false, // 本工厂的 combobox 固定渲染为 <select>，不可编辑
            "textbox" or "richtextbox" => config.ReadOnly != true,
            _ => (bool?)null,
        };

        var declared = HtmlSurfacePartResolver.PartsOf(controlType, config.Multiline == true, editable);
        if (declared is null) return null;

        var allowed = controlType switch
        {
            "textbox" or "richtextbox" => TextElementParts,
            "combobox" => ChoiceElementParts,
            "button" or "checkbox" or "radiobutton" => ButtonElementParts,
            _ => System.Array.Empty<string>(),
        };

        var parts = new System.Collections.Generic.List<string>(declared.Count);
        foreach (var part in declared)
        {
            if (System.Array.IndexOf(allowed, part) >= 0) parts.Add(part);
        }

        return parts;
    }

    private static MarkupAttrBatch WithLayout(MarkupAttrBatch attrs, ControlConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.Layout?.Intent))
            attrs.Add("data-layout", config.Layout!.Intent);
        return attrs;
    }

    /// <summary>输入面属性：统一类 = 样式单源 components.json 的 inputFace（玻璃容器内透明）。</summary>
    private static MarkupAttrBatch TextAttrs(ControlConfig config, string? type = null)
        => BaseAttrs(config, type).Class("input", "input");

    /// <summary>
    /// HTML 语义类型 → 共享组件 id（§2 <c>SurfaceBinding.ComponentId</c>）。
    /// <para>唯一来源 = <see cref="HtmlSurfacePartResolver"/>（由 Operation 侧注入
    /// <c>SurfaceContractCatalog</c>）；本类不持有第二份控件→部件表。未登记类型不产部件键，
    /// 对应的 CSS 部件规则自然不命中（缺面必须可见，禁靠类名兜底冒充）。</para>
    /// </summary>
    private static string? SurfacePartOf(string type)
    {
        // radiobutton 在 HTML 词表里复用 checkbox 族的按键语义（同一 SurfaceControlFamily 绑定）。
        var familyType = string.Equals(type, "radiobutton", StringComparison.Ordinal) ? "checkbox" : type;
        return HtmlSurfacePartResolver.Resolve(familyType);
    }

    private static MarkupAttrBatch WithStyle(MarkupAttrBatch attrs, string? styleCss)
        => styleCss is null ? attrs : attrs.Add("style", styleCss);

    private static string RenderTabControl(
        ControlConfig config, string styleCss, string childrenHtml, string tabLabelFormat)
    {
        var sb = new StringBuilder();
        sb.Append(MarkupTag.Open(
            "div",
            WithStyle(BaseAttrs(config).Class("tabcontrol", "tabcontrol"), styleCss),
            ControlDialect));
        sb.Append(MarkupTag.Open("div", new MarkupAttrBatch(ControlDialect).Class("tabbar", "tabbar"), ControlDialect));
        if (config.Controls is { Count: > 0 })
        {
            for (var i = 0; i < config.Controls.Count; i++)
            {
                var tab = config.Controls[i];
                var label = tab.Text ?? tab.Name ?? string.Format(CultureInfo.InvariantCulture, tabLabelFormat, i);
                var attrs = new MarkupAttrBatch(ControlDialect)
                    .Add("type", "button")
                    .Add("class", i == 0 ? "tab active" : "tab")
                    .Add("data-tab", i.ToString(CultureInfo.InvariantCulture));
                sb.Append(MarkupTag.Element("button", attrs, UiMarkup.Trusted(MarkupTag.Text(label)), ControlDialect));
            }
        }

        // childrenHtml 内每个 tab 页已隔离为独立 <div class="pane" data-pane={i}>（见 HtmlControlRenderer.RenderChildren）。
        sb.Append(MarkupTag.Close("div", ControlDialect));
        sb.Append(MarkupTag.Open("div", new MarkupAttrBatch(ControlDialect).Class("panes", "panes"), ControlDialect));
        sb.Append(childrenHtml);
        sb.Append(MarkupTag.Close("div", ControlDialect));
        sb.Append('\n');
        sb.Append(MarkupTag.Element(
            "script", null, UiMarkup.Trusted(HtmlAssetRegistry.GetScript(HtmlAssetKeys.TabSwapScript)), ControlDialect));
        sb.Append('\n');
        sb.Append(MarkupTag.Close("div", ControlDialect));
        return sb.ToString();
    }

    private static string RenderItems(IEnumerable<string>? items)
    {
        if (items is null) return string.Empty;
        var sb = new StringBuilder();
        foreach (var item in items)
            sb.Append(MarkupTag.Element("li", null, UiMarkup.Trusted(MarkupTag.Text(item)), ControlDialect));
        return sb.ToString();
    }

    private static string RenderOptions(IEnumerable<string>? items, int? selectedIndex)
    {
        if (items is null) return string.Empty;
        var sb = new StringBuilder();
        var i = 0;
        foreach (var item in items)
        {
            var attrs = new MarkupAttrBatch(ControlDialect)
                .Add("value", item)
                .Bool("selected", i == (selectedIndex ?? -1));
            sb.Append(MarkupTag.Element("option", attrs, UiMarkup.Trusted(MarkupTag.Text(item)), ControlDialect));
            i++;
        }

        return sb.ToString();
    }

    private static bool HasClickEvent(ControlConfig config)
        => config.Events?.EventsDictionary is { Count: > 0 } dict
           && dict.Keys.Any(k => string.Equals(k, "click", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// 部件键解析端口：Plate 层不依赖 Share/Surface 声明目录，由 Operation 装配时注入
/// <c>SurfaceContractCatalog</c> 的按类型查绑定委托，保证 DOM 的 <c>data-surface-part</c>
/// 与 CSS 部件规则读同一份目录。
/// </summary>
public static class HtmlSurfacePartResolver
{
    private static Func<string, string?>? _resolve;
    private static Func<string, bool, bool?, IReadOnlyList<string>?>? _resolveParts;

    /// <summary>注入解析器（null ⇒ 卸载；只允许一个来源）。</summary>
    public static void Configure(Func<string, string?>? resolve) => _resolve = resolve;

    /// <summary>注入部件词解析器（null ⇒ 卸载；关闭标记时返回 null）。</summary>
    public static void ConfigureParts(Func<string, bool, bool?, IReadOnlyList<string>?>? resolveParts)
        => _resolveParts = resolveParts;

    /// <summary>按控件族类型键解析共享组件 id；未注入/未登记返回 null（不产部件键）。</summary>
    public static string? Resolve(string type) => _resolve?.Invoke(type);

    /// <summary>按控件类型解析元素可承载的部件词；未注入 ⇒ null（不产 <c>data-part</c>）。</summary>
    public static IReadOnlyList<string>? PartsOf(string type, bool multiline, bool? editable)
        => _resolveParts?.Invoke(type, multiline, editable);
}
