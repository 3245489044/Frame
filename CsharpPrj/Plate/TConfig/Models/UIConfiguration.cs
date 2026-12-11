
using System.Text.Json.Serialization;

namespace TConfig;

public class UIConfiguration
{
    /// <summary>配置版本（可选）：参与布局用户态缓存指纹——版本变更 ⇒ 旧分隔比例缓存自动失效。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Version { get; set; }

    public string? Extends { get; set; }
    public FormConfig Form { get; set; } = new();
    public NavigationConfig Navigation { get; set; } = new();
    public List<ViewConfig> Views { get; set; } = [];
    public List<DataBindingConfig> DataBindings { get; set; } = [];
    public StyleConfig Styles { get; set; } = new();
    public DataLoadConfig? DataLoad { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<BootPhase>? Boot { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LifecycleHooks? Lifecycle { get; set; }

    public List<string>? InitCommands { get; set; }

    /// <summary>
    /// 结构化初始化命令（B3 / INV-2）：携带 <c>requires</c> 相位/能力前置；缺省 null = 走旧 <see cref="InitCommands"/> 字符串通道（零回归）。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<InitCommandSpec>? InitCommandSpecs { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InitCommandMode { get; set; }

    /// <summary>命名 HTML 模板集（供 HTML 后端模板引擎渲染数据片段；键=模板名，值=模板字符串）。
    /// 缺省 null = 无模板，消费方回退内嵌默认。把 HTML 外置进 JSON、C# 只产数据。
    /// <para>域样式（交互式会话页 / 数据库页）经本段 <c>theme</c> 键以「框架基础 + 应用差异」叠加，
    /// 单源且被 <c>HtmlBridgeAssembly.AttachTemplatesAndTheme</c> 消费（禁构建产物副本）。</para></summary>
    [JsonPropertyName("templates")]
    public Dictionary<string, string>? Templates { get; set; }

    /// <summary>
    /// 受控意图声明（B1）：页面交互动作的合法动词表（如 <c>view.select</c>）；由配置声明、通用框架零领域词汇。
    /// 消费方：<c>IntentCatalog.From</c>（装配期门禁/诊断）。
    /// </summary>
    [JsonPropertyName("intents")]
    public List<string>? Intents { get; set; }

    /// <summary>
    /// 页面种类声明（启动路由唯一分类载体）：<c>shell</c> / <c>content</c> / <c>selftest</c>。
    /// <para>由页面自身声明「我是谁」，框架不再按文件名识别自检页（禁领域词进框架）；
    /// 消费方 = <c>BootRoutePlanner</c>（boot 禁自检页、CLI 自检入口须声明 selftest）。缺省 null = 未声明。</para>
    /// </summary>
    [JsonPropertyName("pageKind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PageKind { get; set; }

    /// <summary>页面组件声明（M2/M6）：由 <c>HtmlDeclarationParser.ExtractHtmlPage</c> 从 htmlPage 复制，
    /// 供渲染器经 <c>HtmlUiHost.PageDeclaration</c> 读取。</summary>
    [JsonPropertyName("components")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, HtmlComponentDeclaration>? Components { get; set; }

    /// <summary>格式化器别名（M6）。</summary>
    [JsonPropertyName("formatters")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Formatters { get; set; }

    /// <summary>文案表（M6）。</summary>
    [JsonPropertyName("labels")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, Dictionary<string, string>>? Labels { get; set; }
}

public class BootPhase
{
    public string Id { get; set; } = string.Empty;

    public string Load { get; set; } = string.Empty;

    public string Scope { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    /// <summary>
    /// 相位种类声明（可选）：<c>shell</c> / <c>content</c>；<c>selftest</c> 在 boot 内一律非法。
    /// <para>缺省空 = 由页面 <see cref="UIConfiguration.PageKind"/> 推断；两处都声明且冲突 ⇒ fail-fast。</para>
    /// </summary>
    public string? Kind { get; set; }
}

public class LifecycleHooks
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? OnBeforeLoad { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? OnAfterLoad { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? OnBeforeDestroy { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? OnAfterDestroy { get; set; }
}

/// <summary>
/// 结构化初始化命令条目（B3）：exec 符号 + output 目标 + requires 相位/能力前置。
/// <para>requires 缺省 null = 无门（立即执行）；未满足 ⇒ 登记 pending，相位跃迁后幂等重放。</para>
/// </summary>
public class InitCommandSpec
{
    /// <summary>命令体（符号名或 `exec &lt;符号&gt; [k=v...]`；缺省 exec 前缀由执行器补齐）。</summary>
    public string Exec { get; set; } = string.Empty;

    /// <summary>输出写回目标控件名（等价 `output=&lt;Control&gt;`）；缺省 null = 不写回。</summary>
    public string? Output { get; set; }

    /// <summary>前置判定项（如 <c>phase&gt;=FrameworkAssembled</c> / <c>capability:agent.conversation</c>）；缺省 null = 无门。</summary>
    public List<string>? Requires { get; set; }

    /// <summary>
    /// 逐条失败策略：<c>true</c> = 可选（失败只降级、不否决加载）；<c>false</c> = 必需；
    /// 缺省 <c>null</c> = 继承 scope 的老口径（<c>InitCommandFailureIsFatal</c>）。
    /// <para>按条声明取代一处全局开关：同一条链上「装饰性预热」与「消息桥装配」不可能共用一个成败口径。</para>
    /// </summary>
    public bool? Optional { get; set; }
}

public enum ComponentType
{
    Panel,
    Button,
    TextBox,
    Label,
    ListView,
    ComboBox,
    CheckBox,
    GroupBox,
    TabControl,
    TabPage
}
