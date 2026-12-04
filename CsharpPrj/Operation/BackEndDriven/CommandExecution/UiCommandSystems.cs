
using System.Diagnostics;
using System.Windows.Forms;
using ECS.Core;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.ContainerAbstractions;
using FrameworkAbstractions.Skinning;
using BackEndDriven.Diagnostics;
using Share.EventBindingOrchestrator.Abstractions;
using Share.EventBindingOrchestrator.Adapters;
using Modules.Parsing.Invocation;
using Strategy.SurfaceHosting;
using TConfig.ContainerAssertions;
// F3.1：删除本类内纯转发的私有 GetParamString，直接静态导入唯一权威实现。
using static BackEndDriven.CommandExecution.ValidateSystemHelpers;

namespace BackEndDriven.CommandExecution;


public class DiscoverSystem : CommandSystemBase
{
    private readonly FrameworkAbstractions.WinFormsAbstractions.IControlFinder? _controlFinder;

    public DiscoverSystem(EntityManager entityManager)
        : base(entityManager, "discover")
    {
        _controlFinder = AppServiceProvider.Resolve<FrameworkAbstractions.WinFormsAbstractions.IControlFinder>();
    }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        var target = meta.Target;
        try
        {
            if (!string.IsNullOrWhiteSpace(target))
            {
                var found = _controlFinder?.FindByName<Control>(target);
                if (found != null)
                {
                    BackEndLog.Log("Command_Discover_Found",
                        new { controlName = target, controlType = found.GetType().Name });
                    SetSuccess(entity);
                    return;
                }
                SetFailure(entity, $"discover: 未找到控件 '{target}'");
            }
            else
            {
                SetSuccess(entity);
            }
        }
        catch (Exception ex)
        {
            SetFailure(entity, $"discover 失败: {ex.Message}");
        }
    }
}


public class AssertSystem : CommandSystemBase
{
    private readonly FrameworkAbstractions.WinFormsAbstractions.IControlFinder? _controlFinder;
    private readonly FrameworkAbstractions.WinFormsAbstractions.IEcsStateAccessor? _stateAccessor;
    private ISkinInspector? _skinInspector;

    /// <summary>外观读面（惰性解析：装配顺序由宿主决定，命令构造期可能尚未注册）。</summary>
    private ISkinInspector? SkinInspector => _skinInspector ??= AppServiceProvider.Resolve<ISkinInspector>();

    public AssertSystem(EntityManager entityManager)
        : base(entityManager, "assert", "assert-gate")
    {
        _controlFinder = AppServiceProvider.Resolve<FrameworkAbstractions.WinFormsAbstractions.IControlFinder>();
        // 断言读源与 get 同口径：经状态访问器（ECS 写入值）读取——htmlviewer/markdownviewer 的内容不在 Control.Text（值契约只写 SetHtml/SetMarkdown），
        // 只读物理 Text 会把 HTML 承载控件断言成静态占位符（假红）。
        _stateAccessor = AppServiceProvider.Resolve<FrameworkAbstractions.WinFormsAbstractions.IEcsStateAccessor>();
    }

    /// <summary>断言读源：状态值优先（与 get 同口径；HTML 承载控件内容在此）→ 物理 Control.Text 兜底（无状态实体/未渲染控件）。</summary>
    private string? ReadControlValue(Control ctl, string controlName)
        => _stateAccessor?.GetValue(controlName) ?? ctl.Text;

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        // 顶层动作 assert-gate：目标即门禁脚本（可带参数），执行后按退出码判定失败即红。
        if (string.Equals(meta.Action, "assert-gate", StringComparison.OrdinalIgnoreCase))
        {
            AssertGate(entity, meta);
            return;
        }

        var subAction = meta.Target;
        if (string.IsNullOrWhiteSpace(subAction))
        {
            SetFailure(entity, "assert: 缺少断言子命令（event-bound/openforms/text-empty）");
            return;
        }

        var subToken = InvocationTokens.First(subAction) ?? string.Empty;
        var sub = subToken.StartsWith("assert-", StringComparison.OrdinalIgnoreCase)
            ? subToken["assert-".Length..].ToLowerInvariant()
            : subToken.ToLowerInvariant();

        try
        {
            switch (sub)
            {
                case "event-bound":
                    AssertEventBound(entity, meta);
                    break;

                case "openforms":
                    AssertOpenForms(entity, meta);
                    break;

                case "text-empty":
                    AssertTextEmpty(entity, meta);
                    break;

                case "container":
                    AssertContainer(entity, meta);
                    break;

                case "text-contains":
                    AssertTextContains(entity, meta);
                    break;

                case "text-not-contains":
                    AssertTextNotContains(entity, meta);
                    break;

                case "skin-binding":
                    AssertSkinBinding(entity, meta);
                    break;

                case "skin-channel":
                    AssertSkinChannel(entity, meta);
                    break;

                case "skin-structure":
                    AssertSkinStructure(entity, meta);
                    break;

                case "skin-pixels":
                    AssertSkinPixels(entity, meta);
                    break;

                case "skin-region":
                    AssertSkinRegion(entity, meta);
                    break;

                case "pixel-region":
                    AssertPixelRegion(entity, meta);
                    break;

                case "frame-health":
                    AssertFrameHealth(entity, meta);
                    break;

                default:
                    SetFailure(entity, $"assert: 未知断言子命令 '{subAction}'（支持 event-bound/openforms/text-empty/container/text-contains/text-not-contains/skin-binding/skin-channel/skin-pixels/skin-region/pixel-region/frame-health）");
                    break;
            }
        }
        catch (Exception ex)
        {
            SetFailure(entity, $"assert '{subAction}' 失败: {ex.Message}");
        }
    }


    private void AssertEventBound(Entity entity, CommandMetaComponent meta)
    {
        // 语法：assert event-bound <controlName> [eventName]
        // 不限定控件类型：旧实现只按 Button 查找并固定查 Click，对 ComboBox/TextBox/ListView 的
        // 合法绑定会误报「未找到按钮控件」（2026-11-19 实证：llmPlantViewCombo 事件已分发，断言却判红）。
        var rest = ExtractSubTarget(meta, "event-bound") ?? "";
        var tokens = InvocationTokens.Tokenize(rest);
        var controlName = tokens.Count > 0
            ? tokens[0]
            : GetParamString(meta, "control") ?? GetParamString(meta, "button") ?? GetParamString(meta, "target") ?? "";
        var explicitEvent = tokens.Count > 1 ? tokens[1] : GetParamString(meta, "event");

        if (string.IsNullOrWhiteSpace(controlName))
        {
            SetFailure(entity, "assert-event-bound: 缺少控件名");
            return;
        }

        var control = _controlFinder?.FindByName<Control>(controlName);
        if (control == null)
        {
            SetFailure(entity, $"assert-event-bound: 未找到控件 '{controlName}'");
            return;
        }

        var eventName = string.IsNullOrWhiteSpace(explicitEvent) ? InferBoundEventName(control) : explicitEvent;
        var inspector = AppServiceProvider.Resolve<IEventSubscriptionInspector>()
            ?? new WinFormsEventSubscriptionInspector();
        var hasSub = inspector.HasSubscribers(control, eventName);
        if (hasSub == false)
        {
            SetFailure(entity, $"assert-event-bound: 控件 '{controlName}'（{control.GetType().Name}）未绑定任何 {eventName} 事件处理程序");
            return;
        }

        if (hasSub == null)
        {
            // 事件字段不可解析 ⇒ 判据不可判（⊥），不放行也不冒充「已绑定」。
            SetFailure(entity, $"assert-event-bound: 无法在控件 '{controlName}'（{control.GetType().Name}）上解析事件 '{eventName}'；请显式给出事件名");
            return;
        }

        BackEndLog.Log("Command_Assert_EventBound", new { controlName, controlType = control.GetType().Name, eventName, subscribed = true });
        SetSuccess(entity, controlName);
    }

    /// <summary>
    /// 控件类型 → 默认事件（唯一推断表）：绑定检查在未显式给事件名时按此选一个「该控件真正承载交互」的事件，
    /// 不再把所有控件都当 Button 查 Click。
    /// </summary>
    private static string InferBoundEventName(Control control) => control switch
    {
        // 子类型必须先于 ButtonBase：CheckBox/RadioButton 均派生自 ButtonBase，否则后两个 arm 不可达（CS8510）。
        CheckBox => "CheckedChanged",
        RadioButton => "CheckedChanged",
        ButtonBase => "Click",
        ComboBox => "SelectedIndexChanged",
        ListBox => "SelectedIndexChanged",
        TextBoxBase => "TextChanged",
        TreeView => "AfterSelect",
        ListView => "SelectedIndexChanged",
        NumericUpDown => "ValueChanged",
        _ => "Click",
    };

    private void AssertOpenForms(Entity entity, CommandMetaComponent meta)
    {
        var expectedStr = ExtractSubTarget(meta, "openforms")
            ?? GetParamString(meta, "count")
            ?? GetParamString(meta, "expected")
            ?? meta.Parameters?["_json"]?.ToString();
        if (!int.TryParse(expectedStr, out var expected))
        {
            SetFailure(entity, $"assert-openforms: 无效的期望窗体数 '{expectedStr}'");
            return;
        }

        var actual = Application.OpenForms.Count;
        if (actual != expected)
        {
            SetFailure(entity, $"assert-openforms: 窗体数量不匹配 — 期望 {expected}, 实际 {actual}");
            return;
        }

        BackEndLog.Log("Command_Assert_OpenForms", new { expected, actual });
        SetSuccess(entity, actual.ToString());
    }

    private void AssertTextEmpty(Entity entity, CommandMetaComponent meta)
    {
        var controlName = ExtractSubTarget(meta, "text-empty")
            ?? GetParamString(meta, "control")
            ?? GetParamString(meta, "target")
            ?? "";

        if (string.IsNullOrWhiteSpace(controlName))
        {
            SetFailure(entity, "assert-text-empty: 缺少控件名");
            return;
        }

        var ctl = _controlFinder?.FindByName<Control>(controlName);
        if (ctl == null)
        {
            SetFailure(entity, $"assert-text-empty: 未找到控件 '{controlName}'");
            return;
        }

        var actual = ReadControlValue(ctl, controlName) ?? string.Empty;
        if (!string.IsNullOrEmpty(actual))
        {
            SetFailure(entity, $"assert-text-empty: 控件 '{controlName}' 文本非空 — 实际 '{actual}'");
            return;
        }

        BackEndLog.Log("Command_Assert_TextEmpty", new { controlName });
        SetSuccess(entity, controlName);
    }

    /// <summary>
    /// 文本包含断言（业务结果自动校验）——校验某控件当前文本是否**包含**期望子串（忽略大小写）。
    /// 语法: assert text-contains &lt;controlName&gt; &lt;expectedSubstring...&gt;
    /// 解决 GUI 业务测试「命令 success 但结果不达标仍全绿」的假阳性：函数执行结果经 exec 写入控件后，
    /// 用本命令做子串断言（如 TaskPoolGetStatus → statusLabel，assert 其含 "Completed"；DbRead ur_tasks → 断言含任务 key），
    /// 失配即 SetFailure fail-fast，替代人工读输出。区别于 validate 的**精确相等**（expectedText），本命令用于含动态片段的整段文本。
    /// </summary>
    private void AssertTextContains(Entity entity, CommandMetaComponent meta)
    {
        var rest = ExtractSubTarget(meta, "text-contains") ?? "";
        var firstSpace = rest.IndexOf(' ');
        var controlName = (firstSpace < 0 ? rest : rest[..firstSpace]).Trim();
        var expected = firstSpace < 0 ? "" : rest[(firstSpace + 1)..];

        if (string.IsNullOrWhiteSpace(controlName))
        {
            SetFailure(entity, "assert-text-contains: 缺少控件名");
            return;
        }

        if (expected.Length == 0)
        {
            SetFailure(entity, "assert-text-contains: 缺少期望子串（空期望恒真，拒绝静默通过）");
            return;
        }

        var ctl = _controlFinder?.FindByName<Control>(controlName);
        if (ctl == null)
        {
            SetFailure(entity, $"assert-text-contains: 未找到控件 '{controlName}'");
            return;
        }

        var actual = ReadControlValue(ctl, controlName) ?? string.Empty;
        if (actual.IndexOf(expected, StringComparison.OrdinalIgnoreCase) < 0)
        {
            // 控件文本可能达数 KB（会话历史 HTML 含 L0 提示词）：日志/失败消息只带截断副本，判定仍用全文。
            // 断言用「头+尾」窗口——失配证据常在尾部（末条回答/错误气泡），仅留头部会截掉关键证据。
            // 附带长度：区分「空串/半截/全量」三种红灯语义（exec 未回写 → 空串，属零信息红）。
            var actualForLog = LogTextTruncation.TruncateForAssert(actual);
            BackEndLog.Log("Command_Assert_TextContains_Mismatch",
                new { controlName, expected, actual = actualForLog, len = actual.Length });
            SetFailure(entity, $"assert-text-contains: 控件 '{controlName}' 文本不包含期望子串 '{expected}' — 实际（长度 {actual.Length} 字符）'{actualForLog}'");
            return;
        }

        BackEndLog.Log("Command_Assert_TextContains", new { controlName, expected });
        SetSuccess(entity, controlName);
    }

    /// <summary>
    /// 文本**不包含**断言（结构失败面负判据）：校验某控件当前文本**不含**指定子串（忽略大小写）。
    /// 语法: assert text-not-contains &lt;controlName&gt; &lt;forbiddenSubstring...&gt;
    /// <para>用途：把"编译失败不得出现"这类否定判据变成可复算断言（否则只能靠人工读回显）。
    /// 空期望恒真 ⇒ 拒绝静默通过；控件的文本读取与截断口径与 <see cref="AssertTextContains"/> 同源。</para>
    /// </summary>
    private void AssertTextNotContains(Entity entity, CommandMetaComponent meta)
    {
        var rest = ExtractSubTarget(meta, "text-not-contains") ?? "";
        var firstSpace = rest.IndexOf(' ');
        var controlName = (firstSpace < 0 ? rest : rest[..firstSpace]).Trim();
        var forbidden = firstSpace < 0 ? "" : rest[(firstSpace + 1)..];

        if (string.IsNullOrWhiteSpace(controlName))
        {
            SetFailure(entity, "assert-text-not-contains: 缺少控件名");
            return;
        }

        if (forbidden.Length == 0)
        {
            SetFailure(entity, "assert-text-not-contains: 缺少禁止子串（空期望恒真，拒绝静默通过）");
            return;
        }

        var ctl = _controlFinder?.FindByName<Control>(controlName);
        if (ctl == null)
        {
            SetFailure(entity, $"assert-text-not-contains: 未找到控件 '{controlName}'");
            return;
        }

        var actual = ReadControlValue(ctl, controlName) ?? string.Empty;
        if (actual.IndexOf(forbidden, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            var actualForLog = LogTextTruncation.TruncateForAssert(actual);
            BackEndLog.Log("Command_Assert_TextNotContains_Mismatch",
                new { controlName, forbidden, len = actual.Length });
            SetFailure(entity, $"assert-text-not-contains: 控件 '{controlName}' 文本含有禁止子串 '{forbidden}' — 实际（长度 {actual.Length} 字符）'{actualForLog}'");
            return;
        }

        BackEndLog.Log("Command_Assert_TextNotContains", new { controlName, forbidden });
        SetSuccess(entity, controlName);
    }

    /// <summary>
    /// P7：容器归属断言——校验宿主容器的直接子控件数（「控件已挂载可见」的容器级判据）。
    /// 语法: assert container &lt;hostName&gt; count&lt;op&gt;&lt;n&gt;   （如 count&gt;0 / count==5 / count&gt;=1）
    /// 参数替代: container=&lt;host&gt; count=&lt;n&gt; op=&lt;op&gt;
    /// S3：语义移交 ContainerAssertionService（唯一断言权威），命令层仅做薄语法适配。
    /// </summary>
    /// <summary>
    /// 外观绑定断言（L1，必要不充分）：读 <see cref="ISkinInspector"/> 的装配结构事实。
    /// 语法：<c>assert skin-binding enabled=true profile=glass_dark carrier=winforms catalog>=1 layers>=1 unresolvedTokens=0</c>
    /// </summary>
    private void AssertSkinBinding(Entity entity, CommandMetaComponent meta)
    {
        var rest = InvocationTokens.TailAfter(meta.Target, "skin-binding") ?? string.Empty;
        var conditions = InvocationTokens.Tokenize(rest);
        if (conditions.Count == 0)
        {
            SetFailure(entity, "assert-skin-binding: 缺少条件（如 enabled=true unresolvedTokens=0）");
            return;
        }

        var inspector = SkinInspector;
        if (inspector is null)
        {
            SetFailure(entity, "assert-skin-binding: ISkinInspector 未注册（FrontEndDriven 皮肤服务未装配）");
            return;
        }

        var failures = new List<string>();
        foreach (var condition in conditions)
        {
            if (!TrySplitCondition(condition, out var key, out var op, out var expected))
            {
                failures.Add($"无法解析条件 '{condition}'（应为 key<op>value）");
                continue;
            }

            if (!inspector.TryGetBinding(key, out var actual))
            {
                failures.Add($"未知条件键 '{key}'");
                continue;
            }

            if (!Satisfies(actual, op, expected)) failures.Add($"{key}{op}{expected} 不成立（实际 {actual}）");
        }

        var state = inspector.DescribeBinding();
        if (failures.Count > 0)
        {
            var unresolved = inspector.DescribeUnresolved();
            SetFailure(entity, "assert-skin-binding: " + string.Join("; ", failures)
                               + " | " + state
                               + (unresolved.Length > 0 ? " " + unresolved : string.Empty));
            return;
        }

        BackEndLog.Log("Command_Assert_SkinBinding", new { conditions = rest, state });
        SetSuccess(entity, state);
    }

    /// <summary>
    /// 帧健康断言（micro，管线交付事实）：读 <see cref="SurfaceFrameHealth.Snapshot"/> 的唯一健康快照。
    /// <para>为什么需要：帧合成失败 / 合成过却一帧未上屏，此前只落 WARNING（"已按可见降级继续"），
    /// 既不进命令失败也不进管线失败 ⇒ 用例可以在 <c>composeCalls&gt;0、deliveredFrames=0</c> 的假绿下拿 Pass。
    /// 本断言把该事实变成可判定条件。</para>
    /// <para>语法：<c>assert frame-health composeCalls&gt;=1 deliveredFrames&gt;=1</c>。
    /// 条件键 = 快照键（含载体明细，见 <c>SurfaceRefreshHost.HealthDeclarations</c>）；未知键判红（禁静默通过）。
    /// 本断言只回答"有没有上过屏"，不回答"上的是不是正确的那一帧"（像素正确性走 skin-pixels / skin-region）。</para>
    /// <para>判据选择：<c>deliveredFrames</c> 的唯一写点 = present 段产出出口（<c>SurfacePresentHost.EnsureComposite</c>），
    /// 新合成与同代复用都算「已有可上屏合成图」；<c>freshDeliveredFrames</c> 只数新合成；
    /// <c>deliveryState</c> 只回答「历史上是否上过屏」，会被迁移前的旧交付永远满足 ⇒ 不得单独作判据。</para>
    /// </summary>
    private void AssertFrameHealth(Entity entity, CommandMetaComponent meta)
    {
        var rest = InvocationTokens.TailAfter(meta.Target, "frame-health") ?? string.Empty;
        var conditions = InvocationTokens.Tokenize(rest);
        if (conditions.Count == 0)
        {
            SetFailure(entity, "assert-frame-health: 缺少条件（如 composeCalls>=1）");
            return;
        }

        var snapshot = SurfaceFrameHealth.Snapshot();
        var failures = new List<string>();
        foreach (var condition in conditions)
        {
            if (!TrySplitCondition(condition, out var key, out var op, out var expected))
            {
                failures.Add($"无法解析条件 '{condition}'（应为 key<op>value）");
                continue;
            }

            var pair = snapshot.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (pair.Key is null)
            {
                failures.Add($"未知条件键 '{key}'（快照键：{string.Join("/", snapshot.Keys)}）");
                continue;
            }

            var actual = FormatHealthValue(pair.Value);
            if (!Satisfies(actual, op, expected)) failures.Add($"{key}{op}{expected} 不成立（实际 {actual}）");
        }

        var state = DescribeFrameHealth(snapshot);
        if (failures.Count > 0)
        {
            SetFailure(entity, "assert-frame-health: " + string.Join("; ", failures) + " | " + state);
            return;
        }

        BackEndLog.Log("Command_Assert_FrameHealth", new { conditions = rest, state });
        SetSuccess(entity, state);
    }

    /// <summary>健康快照值 → 断言可比较的字符串（bool 按 JSON 口径小写；数值不变文化）。</summary>
    private static string FormatHealthValue(object? value) => value switch
    {
        null => string.Empty,
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>失败/通过证据：只带可判定的关键读面，不倒整份快照。</summary>
    private static string DescribeFrameHealth(IReadOnlyDictionary<string, object?> snapshot)
    {
        static string Read(IReadOnlyDictionary<string, object?> source, string key)
            => source.TryGetValue(key, out var value) ? FormatHealthValue(value) : "absent";

        return $"state=composeCalls={Read(snapshot, "composeCalls")}"
               + $", deliveredFrames={Read(snapshot, "deliveredFrames")}"
               + $", freshDeliveredFrames={Read(snapshot, "freshDeliveredFrames")}"
               + $", deliveryState={Read(snapshot, "deliveryState")}"
               + $", lastCycleOutcome={Read(snapshot, "lastCycleOutcome")}"
               + $", lastCycleDelivered={Read(snapshot, "lastCycleDelivered")}"
               + $", lastCycleFailure={Read(snapshot, "lastCycleFailure")}"
               + $", presentModel={Read(snapshot, "presentModel")}";
    }

    /// <summary>
    /// 通道断言（micro，结构判据）：该控件在其换肤通道下是否达成（属性通道已接管 / owner-draw 已挂材质）。
    /// <para>本动作只断言 <b>owner-draw 像素通道</b>；属性通道（<c>StructuralOnly</c>）不属于本判据的适用范围，
    /// 失败文案必须指明「断言选错」，而不是「通道未通过」——后者会把结构事实误报成像素红。</para>
    /// <para>语法：<c>assert skin-channel tierGroup</c>。结构判据见 <c>skin-structure</c>，像素判据见 <c>skin-pixels</c>。</para>
    /// </summary>
    private void AssertSkinChannel(Entity entity, CommandMetaComponent meta)
    {
        var rest = InvocationTokens.TailAfter(meta.Target, "skin-channel") ?? string.Empty;
        var controlName = InvocationTokens.First(rest) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(controlName))
        {
            SetFailure(entity, "assert-skin-channel: 缺少目标控件名");
            return;
        }

        var inspector = SkinInspector;
        if (inspector is null)
        {
            SetFailure(entity, "assert-skin-channel: ISkinInspector 未注册（FrontEndDriven 皮肤服务未装配）");
            return;
        }

        var verdict = inspector.TryInspectChannel(controlName, out var evidence);
        switch (verdict)
        {
            // Pass = owner-draw 已挂材质（有像素证据）。
            case SkinChannelVerdict.Pass:
                BackEndLog.Log("Command_Assert_SkinChannel", new { controlName, verdict = verdict.ToString(), evidence });
                SetSuccess(entity, evidence);
                return;

            // StructuralOnly = 属性通道已接管：该控件不适用像素通道判据（不是通道失败）。
            // 命令面只有通过/失败二态，无法表达「不适用」；因此这里必须把原因说成「断言选错」，
            // 并指向正确的动作，避免读者把结构事实当成像素未通过（E7）。
            case SkinChannelVerdict.StructuralOnly:
                SetFailure(
                    entity,
                    $"assert-skin-channel: 断言选错——控件 '{controlName}' 是属性通道（结构已接管），"
                    + "本动作只断言 owner-draw 像素通道；结构判据请用 skin-structure，像素判据请用 skin-pixels / skin-region — "
                    + evidence);
                return;

            default:
                SetFailure(entity, $"assert-skin-channel: 控件 '{controlName}' 通道判据未通过 — {evidence}");
                return;
        }
    }

    /// <summary>
    /// 显式结构判据：只接受「属性通道已接管（StructuralOnly）」，用于像素探针没有标的的属性通道控件。
    /// <para>与 <c>skin-channel</c> 分离：skin-channel 只认 owner-draw 像素通道；结构事实不得冒充像素通过，
    /// 也不能因为控件的通道类型天然是属性通道就自动算通过——必须显式声明「这是结构判据」。</para>
    /// <para>语法：<c>assert skin-structure &lt;controlName&gt;</c>。</para>
    /// </summary>
    private void AssertSkinStructure(Entity entity, CommandMetaComponent meta)
    {
        var rest = InvocationTokens.TailAfter(meta.Target, "skin-structure") ?? string.Empty;
        var controlName = InvocationTokens.First(rest) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(controlName))
        {
            SetFailure(entity, "assert-skin-structure: 缺少目标控件名");
            return;
        }

        var inspector = SkinInspector;
        if (inspector is null)
        {
            SetFailure(entity, "assert-skin-structure: ISkinInspector 未注册（FrontEndDriven 皮肤服务未装配）");
            return;
        }

        var verdict = inspector.TryInspectChannel(controlName, out var evidence);
        switch (verdict)
        {
            case SkinChannelVerdict.StructuralOnly:
                BackEndLog.Log("Command_Assert_SkinStructure", new { controlName, verdict = verdict.ToString(), evidence });
                SetSuccess(entity, "structural-only " + evidence);
                return;

            case SkinChannelVerdict.Pass:
                SetFailure(
                    entity,
                    $"assert-skin-structure: 控件 '{controlName}' 是 owner-draw 通道（有像素证据），"
                    + "结构判据不适用；请改用 skin-channel / skin-pixels — " + evidence);
                return;

            default:
                SetFailure(entity, $"assert-skin-structure: 控件 '{controlName}' 属性通道未接管 — {evidence}");
                return;
        }
    }

    /// <summary>
    /// 顶层门禁动作：真实执行 PowerShell 门禁脚本（<c>-Check</c>），退出码非 0 / 超时 / 缺脚本 ⇒ 命令失败。
    /// <para>为什么必须走真实进程：门禁的价值在「能红」；把门禁结果内联成注释或常量等于假绿，
    /// 也不能证明它此刻真的能拦住违规。</para>
    /// <para>语法：<c>assert-gate Check-GlassContract.ps1 [timeout=秒] [其他参数...]</c>；
    /// 脚本名按「仓库根相对路径 → Gate 目录唯一文件名」解析。允许 <c>Check-*.ps1</c> 与 <c>Test-*.ps1</c> 两类门禁。</para>
    /// </summary>
    private void AssertGate(Entity entity, CommandMetaComponent meta)
    {
        var raw = (meta.Target ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            SetFailure(entity, "assert-gate: 缺少门禁脚本名（如 assert-gate Check-GlassContract.ps1）");
            return;
        }

        var tokens = InvocationTokens.Tokenize(raw);
        if (tokens.Count == 0)
        {
            SetFailure(entity, "assert-gate: 缺少门禁脚本名");
            return;
        }

        var scriptName = tokens[0];
        var arguments = new List<string>();
        var timeoutMs = 120_000;
        for (var i = 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.StartsWith("timeout=", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(token["timeout=".Length..], out var seconds)
                && seconds > 0)
            {
                timeoutMs = Math.Min(seconds * 1000, 600_000);
                continue;
            }

            arguments.Add(token);
        }

        string? scriptPath;
        try
        {
            scriptPath = ResolveGateScript(scriptName);
        }
        catch (Exception ex)
        {
            SetFailure(entity, "assert-gate: " + ex.Message);
            return;
        }

        if (scriptPath is null)
        {
            SetFailure(entity, $"assert-gate: 未找到门禁脚本 '{scriptName}'");
            return;
        }

        // 门禁命名约定有两类：Check-*（检查）与 Test-*（三层一致性等测试门禁）。
        // 只认 Check-* 会把 Test-GlassLayerConsistency 这类最关键的门禁挡在用例之外（E5）。
        var gateFileName = Path.GetFileName(scriptPath);
        if (!gateFileName.StartsWith("Check-", StringComparison.OrdinalIgnoreCase)
            && !gateFileName.StartsWith("Test-", StringComparison.OrdinalIgnoreCase))
        {
            SetFailure(entity, $"assert-gate: 只允许执行 Check-*.ps1 / Test-*.ps1 门禁脚本（实际 '{gateFileName}'）");
            return;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = "pwsh",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? Directory.GetCurrentDirectory(),
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-Check");
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                SetFailure(entity, $"assert-gate {scriptName}: 进程未启动");
                return;
            }

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* 已退出竞态 */ }
                SetFailure(entity, $"assert-gate {scriptName}: 超时 {timeoutMs}ms");
                return;
            }

            // 有界读取：Task.WaitAll 超时后直接读 .Result 会无限阻塞（子进程继承管道时尤其明显）。
            // 这里逐任务带超时取值，超时即视为空输出，绝不把命令卡死（E4）。
            var output = (WaitText(stdout, 10_000) + Environment.NewLine + WaitText(stderr, 10_000)).Trim();
            if (process.ExitCode != 0)
            {
                SetFailure(entity, $"assert-gate {scriptName}: exit={process.ExitCode} {TailOf(output)}");
                return;
            }

            SetSuccess(entity, $"assert-gate {scriptName}: exit=0 {TailOf(output)}");
        }
        catch (Exception ex)
        {
            SetFailure(entity, $"assert-gate {scriptName}: {ex.Message}");
        }
    }

    private static string? ResolveGateScript(string script)
    {
        if (Path.IsPathRooted(script)) return File.Exists(script) ? script : null;

        foreach (var root in GateSearchRoots())
        {
            var direct = Path.Combine(root, script);
            if (File.Exists(direct)) return direct;

            var gateRoot = Path.Combine(root, "Environment", "CentralTest", "Tools", "Gate");
            if (!Directory.Exists(gateRoot)) continue;

            var name = Path.GetFileName(script);
            var matches = Directory.EnumerateFiles(gateRoot, name, SearchOption.AllDirectories).ToArray();
            if (matches.Length == 1) return matches[0];
            if (matches.Length > 1)
            {
                throw new InvalidOperationException(
                    $"脚本名不唯一 '{name}'（{matches.Length} 处），请写 Gate 目录内相对路径");
            }
        }

        return null;
    }

    private static IEnumerable<string> GateSearchRoots()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            yield return directory.FullName;
        }

        yield return Directory.GetCurrentDirectory();
    }

    private static string TailOf(string text, int max = 1200)
        => text.Length <= max ? text : text[^max..];

    /// <summary>
    /// 有界取读流文本：<see cref="Task.Wait(int)"/> 超时返回 false（不抛），失败返回空串。
    /// <para>禁止在等待超时后直接读 <c>.Result</c>：管道句柄未关时会永久阻塞（E4）。</para>
    /// </summary>
    private static string WaitText(Task<string> task, int timeoutMs)
    {
        try
        {
            return task.Wait(timeoutMs) ? task.Result : string.Empty;
        }
        catch (AggregateException)
        {
            return string.Empty;
        }
    }

    /// <summary>条件切分（运算符按长度降序匹配，避免 "&gt;=1" 被 "&gt;" 抢断）。</summary>
    private static bool TrySplitCondition(string condition, out string key, out string op, out string value)
    {
        string[] operators = ["!=", ">=", "<=", ">", "<", "="];
        foreach (var candidate in operators)
        {
            var at = condition.IndexOf(candidate, StringComparison.Ordinal);
            if (at <= 0) continue;
            key = condition[..at].Trim().ToLowerInvariant();
            op = candidate;
            value = condition[(at + candidate.Length)..].Trim();
            return key.Length > 0;
        }

        key = string.Empty;
        op = string.Empty;
        value = string.Empty;
        return false;
    }

    /// <summary>条件求值（数值键走数值比较，其余走序数忽略大小写比较）。</summary>
    private static bool Satisfies(string actual, string op, string expected)
    {
        if (double.TryParse(actual, out var actualNumber) && double.TryParse(expected, out var expectedNumber))
        {
            return op switch
            {
                "=" => Math.Abs(actualNumber - expectedNumber) < 1e-9,
                "!=" => Math.Abs(actualNumber - expectedNumber) >= 1e-9,
                ">=" => actualNumber >= expectedNumber,
                "<=" => actualNumber <= expectedNumber,
                ">" => actualNumber > expectedNumber,
                "<" => actualNumber < expectedNumber,
                _ => false,
            };
        }

        var equal = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        return op switch
        {
            "=" => equal,
            "!=" => !equal,
            _ => false,
        };
    }

    /// <summary>
    /// 像素断言（L2，macro）：控件真实绘制结果 vs 未换肤基线 / 已捕获快照。
    /// 语法：
    /// <list type="bullet">
    /// <item><c>assert skin-pixels glassCard minDelta=6 maxDelta=40 grid=9</c> —— 区域上下界（网格统计）。</item>
    /// <item><c>assert skin-pixels glassCard baseline=true epsilon=2</c> —— 等于基线（±ε）模式。</item>
    /// <item><c>assert skin-pixels glassCard capture=before grid=9</c> —— 捕获当前帧到进程内快照。</item>
    /// <item><c>assert skin-pixels glassCard against=before grid=9 minDelta=.. maxDelta=..</c> —— 与快照逐点比差。</item>
    /// </list>
    /// 红因分离：材质未挂载 / 非白名单 / 材质未落像素（token 未换值）/ 色值与解析材质不符 / 偏移超上界 /
    /// 未回到基线 / 相对快照变化不足或超界。失败证据含逐点明细（不只是一句不匹配）。
    /// </summary>
    private void AssertSkinPixels(Entity entity, CommandMetaComponent meta)
    {
        var rest = InvocationTokens.TailAfter(meta.Target, "skin-pixels") ?? string.Empty;
        var tokens = InvocationTokens.Tokenize(rest);
        if (tokens.Count == 0)
        {
            SetFailure(entity, "assert-skin-pixels: 缺少目标控件名");
            return;
        }

        var controlName = tokens[0];
        var minDelta = 6.0;
        var maxDelta = double.PositiveInfinity;
        var expectBaseline = false;
        var epsilon = 2.0;
        var grid = 0;
        string? capture = null;
        string? against = null;
        for (var i = 1; i < tokens.Count; i++)
        {
            if (!TrySplitCondition(tokens[i], out var key, out _, out var value)) continue;
            switch (key)
            {
                case "mindelta" when double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedMin):
                    minDelta = parsedMin;
                    break;
                case "maxdelta" when double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedMax):
                    maxDelta = parsedMax;
                    break;
                case "baseline":
                    expectBaseline = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(value, "1", StringComparison.Ordinal);
                    break;
                case "epsilon" when double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedEpsilon):
                    epsilon = parsedEpsilon;
                    break;
                case "grid" when int.TryParse(value, out var parsedGrid):
                    grid = parsedGrid;
                    break;
                case "capture":
                    capture = value;
                    break;
                case "against":
                    against = value;
                    break;
                // tolerance 保留兼容：探针路径不再产出“实现自绘期望”，该参数无判定作用。
            }
        }

        if (capture is not null && against is not null)
        {
            SetFailure(entity, "assert-skin-pixels: capture 与 against 不能同时使用");
            return;
        }

        if (against is not null && expectBaseline)
        {
            SetFailure(entity, "assert-skin-pixels: against 与 baseline=true 语义冲突（前者对比快照，后者对比未换肤基线）");
            return;
        }

        // 交换链宿主在 DrawToBitmap 下只得到未绘制底色：像素判据没有执行体，必须显式判红而不是空过。
        if (RejectNonWindowPixelTarget(entity, controlName, "assert-skin-pixels")) return;

        var inspector = SkinInspector;
        if (inspector is null)
        {
            SetFailure(entity, "assert-skin-pixels: ISkinInspector 未注册（FrontEndDriven 皮肤服务未装配）");
            return;
        }

        var criteria = new SkinPixelCriteria(minDelta, maxDelta, expectBaseline, epsilon, grid);

        if (capture is not null)
        {
            if (inspector.TryCapturePixels(controlName, grid, capture, out var captureEvidence))
            {
                BackEndLog.Log("Command_Assert_SkinPixels", new { controlName, capture, captureEvidence });
                SetSuccess(entity, captureEvidence);
                return;
            }

            SetFailure(entity, $"assert-skin-pixels: 控件 '{controlName}' 捕获失败 — {captureEvidence}");
            return;
        }

        if (against is not null)
        {
            if (inspector.TryComparePixels(controlName, grid, against, criteria, out var compareEvidence))
            {
                BackEndLog.Log("Command_Assert_SkinPixels", new { controlName, against, compareEvidence });
                SetSuccess(entity, compareEvidence);
                return;
            }

            SetFailure(entity, $"assert-skin-pixels: 控件 '{controlName}' 与快照 '{against}' 比对未通过 — {compareEvidence}");
            return;
        }

        if (inspector.TryInspectPixels(controlName, criteria, out var evidence))
        {
            BackEndLog.Log("Command_Assert_SkinPixels", new { controlName, evidence });
            SetSuccess(entity, evidence);
            return;
        }

        SetFailure(entity, $"assert-skin-pixels: 控件 '{controlName}' 未通过 — {evidence}");
    }

    /// <summary>
    /// 区域像素判据（L2 macro，**文件级**）：在导出的视口位图上按区域网格采样，与调用方声明的期望色比较。
    /// <para>为什么需要它：<c>skin-pixels</c> / <c>skin-region</c> 的实测像素来自 <c>Control.DrawToBitmap</c>，
    /// 而交换链内容不进 WM_PRINT —— 3D 视口「渲染对不对」根本没有样本。真实像素只能来自
    /// <c>exec Engine_CaptureFrame</c> 导出的后缓冲位图。</para>
    /// <para>语法：<c>assert pixel-region &lt;bmpPath&gt; rect=x,y,w,h expect=#RRGGBB tolerance=&lt;n&gt; [grid=9]</c>。</para>
    /// <para><c>expect</c> 与 <c>tolerance</c> 均为必填：判据内**不内置任何阈值/期望常量**，
    /// 阈值必须由调用方声明，否则「阈值从哪来」不可复核。</para>
    /// <para>结论四态：只有 Pass 算通过；Fail（测到但超差）、NotApplicable（源无像素）、Unknown（测不了）
    /// 全部判红且原因码不同 —— 任何一态都不允许落成"静默通过"。</para>
    /// </summary>
    private void AssertPixelRegion(Entity entity, CommandMetaComponent meta)
    {
        var rest = InvocationTokens.TailAfter(meta.Target, "pixel-region") ?? string.Empty;
        var tokens = InvocationTokens.Tokenize(rest);
        if (tokens.Count == 0)
        {
            SetFailure(entity, "assert-pixel-region: 缺少取样位图路径（应先 exec Engine_CaptureFrame path=...）");
            return;
        }

        var path = tokens[0];
        var x = 0;
        var y = 0;
        var w = 0;
        var h = 0;
        var grid = PixelRegionCriterion.DefaultGrid;
        PixelColor? expect = null;
        double? tolerance = null;

        for (var i = 1; i < tokens.Count; i++)
        {
            if (!TrySplitCondition(tokens[i], out var key, out _, out var value)) continue;
            switch (key)
            {
                case "path":
                    path = value;
                    break;
                case "rect" when TryParseRect(value, out var rect):
                    x = rect.X; y = rect.Y; w = rect.Width; h = rect.Height;
                    break;
                case "x" when int.TryParse(value, out var parsedX):
                    x = parsedX;
                    break;
                case "y" when int.TryParse(value, out var parsedY):
                    y = parsedY;
                    break;
                case "w" or "width" when int.TryParse(value, out var parsedW):
                    w = parsedW;
                    break;
                case "h" or "height" when int.TryParse(value, out var parsedH):
                    h = parsedH;
                    break;
                case "grid" when int.TryParse(value, out var parsedGrid):
                    grid = parsedGrid;
                    break;
                case "expect" or "color" when PixelColor.TryParse(value, out var parsedColor):
                    expect = parsedColor;
                    break;
                case "tolerance" when double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedTolerance):
                    tolerance = parsedTolerance;
                    break;
            }
        }

        // 判据参数缺失 = 声明不成立，直接红在「命令层」而不是让判据带缺省值跑出一个看似有效的结论。
        if (string.IsNullOrWhiteSpace(path))
        {
            SetFailure(entity, "assert-pixel-region: 缺少取样位图路径（应先 exec Engine_CaptureFrame path=...）");
            return;
        }

        if (expect is null)
        {
            SetFailure(entity, "assert-pixel-region: 缺少期望色 expect=#RRGGBB（判据不内置期望色）");
            return;
        }

        if (tolerance is null)
        {
            SetFailure(entity, "assert-pixel-region: 缺少容差 tolerance=<n>（阈值由调用方声明，判据内无缺省值）");
            return;
        }

        if (x < 0 || y < 0 || w <= 0 || h <= 0)
        {
            SetFailure(entity, $"assert-pixel-region: 区域无效（rect={x},{y},{w},{h}；必须 w>0 且 h>0，不接受隐含全图）");
            return;
        }

        var report = PixelRegionCriterion.Evaluate(path, new PixelRect(x, y, w, h), expect.Value, tolerance.Value, grid);
        BackEndLog.Log("Command_Assert_PixelRegion", new
        {
            path,
            region = $"{x},{y},{w},{h}",
            grid,
            expect = expect.Value.ToHex(),
            tolerance = tolerance.Value,
            verdict = report.Verdict.ToString(),
            code = report.Code,
            maxDelta = report.MaxDelta,
            meanDelta = report.MeanDelta,
        });

        if (report.Passed)
        {
            SetSuccess(entity, report.Describe());
            return;
        }

        // Fail / NotApplicable / Unknown 都是红，但文案保留验证式原因码：三者混为一谈会让「没取证」冒充「取证不通过」。
        SetFailure(entity, $"assert-pixel-region: {report.Verdict} — {report.Describe()}");
    }

    /// <summary>
    /// 无窗口像素门禁（**声明了像素判据却没有执行体 ⇒ 显式失败**）。
    /// <para>登记表 = <see cref="PixelCriterionCapability"/>（由持有交换链的控件在句柄创建时登记）。
    /// 未登记 ⇒ 返回 false（照旧走原判据），因此不改变其它控件的既有语义。</para>
    /// </summary>
    /// <returns>true = 已判红并给出替代出口（调用方必须立即 return）。</returns>
    private bool RejectNonWindowPixelTarget(Entity entity, string controlName, string command)
    {
        var control = _controlFinder?.FindByName<Control>(controlName);
        if (control is null) return false; // 控件不存在交给下游给出「未找到控件」，不在这里抢根因
        if (!PixelCriterionCapability.TryDescribe(control, out var reason, out var exportCommand)) return false;

        var message = $"{command}: 控件 '{controlName}' 没有可经窗口打印取得的像素（{reason}）"
                      + " —— 该像素判据在本架构下没有执行体，不判通过。"
                      + $"像素取证改用 `exec {exportCommand} path=...` 导出位图，再 `assert pixel-region <位图> rect=x,y,w,h expect=#RRGGBB tolerance=<n>`；"
                      + "结构判据用 assert skin-channel";
        BackEndLog.Log("Command_Assert_NoWindowPixels", new { command, controlName, reason, exportCommand });
        SetFailure(entity, message);
        return true;
    }

    /// <summary>
    /// 区域像素断言（L2 macro，窗口级）：在宿主（窗体/页面容器）客户区的矩形内网格采样，
    /// 排除卡片/阴影带/装饰区域，判定「页面级光照是否真的落像素」。
    /// <para>为什么不能用 <c>skin-pixels</c>：页面级环境光/径向光只画在页面承载面（PageField）上，
    /// 而可单点探针的控件都是不透明卡片 face —— 控件级探针对页面级光照结构性失明。</para>
    /// <para>语法：<c>assert skin-region &lt;host&gt; [rect=x,y,w,h | x= y= w= h=] [grid=9]
    /// [exclude=card1,card2] [excludeRect=x,y,w,h] [margin=6]
    /// [minDelta=] [maxDelta=] [baseline=true] [epsilon=] [capture=id] [against=id]</c>。</para>
    /// <para>坐标口径：全部为宿主客户区**物理像素**；排除控件按「控件客户区 → 宿主客户区」换算后外扩 <c>margin</c>。</para>
    /// </summary>
    private void AssertSkinRegion(Entity entity, CommandMetaComponent meta)
    {
        var rest = InvocationTokens.TailAfter(meta.Target, "skin-region") ?? string.Empty;
        var tokens = InvocationTokens.Tokenize(rest);
        if (tokens.Count == 0)
        {
            SetFailure(entity, "assert-skin-region: 缺少宿主控件名");
            return;
        }

        var hostName = tokens[0];
        var x = 0;
        var y = 0;
        var w = 0;
        var h = 0;
        var minDelta = 6.0;
        var maxDelta = double.PositiveInfinity;
        var expectBaseline = false;
        var epsilon = 2.0;
        var grid = 9;
        var margin = 0;
        string? capture = null;
        string? against = null;
        var excludeControls = new List<string>();
        var excludeRects = new List<SkinRect>();

        for (var i = 1; i < tokens.Count; i++)
        {
            if (!TrySplitCondition(tokens[i], out var key, out _, out var value)) continue;
            switch (key)
            {
                case "rect" when TryParseRect(value, out var rect):
                    x = rect.X; y = rect.Y; w = rect.Width; h = rect.Height;
                    break;
                case "x" when int.TryParse(value, out var parsedX):
                    x = parsedX;
                    break;
                case "y" when int.TryParse(value, out var parsedY):
                    y = parsedY;
                    break;
                case "w" or "width" when int.TryParse(value, out var parsedW):
                    w = parsedW;
                    break;
                case "h" or "height" when int.TryParse(value, out var parsedH):
                    h = parsedH;
                    break;
                case "grid" when int.TryParse(value, out var parsedGrid):
                    grid = parsedGrid;
                    break;
                case "margin" when int.TryParse(value, out var parsedMargin):
                    margin = parsedMargin;
                    break;
                case "exclude":
                    excludeControls.AddRange(value
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                case "excluderect" when TryParseRect(value, out var excludeRect):
                    excludeRects.Add(excludeRect);
                    break;
                case "mindelta" when double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedMin):
                    minDelta = parsedMin;
                    break;
                case "maxdelta" when double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedMax):
                    maxDelta = parsedMax;
                    break;
                case "baseline":
                    expectBaseline = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(value, "1", StringComparison.Ordinal);
                    break;
                case "epsilon" when double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedEpsilon):
                    epsilon = parsedEpsilon;
                    break;
                case "capture":
                    capture = value;
                    break;
                case "against":
                    against = value;
                    break;
            }
        }

        if (capture is not null && against is not null)
        {
            SetFailure(entity, "assert-skin-region: capture 与 against 不能同时使用");
            return;
        }

        if (against is not null && expectBaseline)
        {
            SetFailure(entity, "assert-skin-region: against 与 baseline=true 语义冲突（前者对比快照，后者对比宿主 BackColor）");
            return;
        }

        if (x < 0 || y < 0 || w < 0 || h < 0)
        {
            SetFailure(entity, $"assert-skin-region: 区域参数不能为负（x={x} y={y} w={w} h={h}）");
            return;
        }

        // 宿主本身是交换链宿主时同理：宿主位图不含后缓冲像素，区域统计会拿到底色冒充实测。
        if (RejectNonWindowPixelTarget(entity, hostName, "assert-skin-region")) return;

        var inspector = SkinInspector;
        if (inspector is null)
        {
            SetFailure(entity, "assert-skin-region: ISkinInspector 未注册（FrontEndDriven 皮肤服务未装配）");
            return;
        }

        var region = new SkinRegionSpec(x, y, w, h, excludeControls, excludeRects, margin);
        var criteria = new SkinPixelCriteria(minDelta, maxDelta, expectBaseline, epsilon, grid);

        if (capture is not null)
        {
            if (inspector.TryCaptureRegion(hostName, region, criteria, capture, out var captureEvidence))
            {
                BackEndLog.Log("Command_Assert_SkinRegion", new { hostName, mode = "capture", evidence = captureEvidence });
                SetSuccess(entity, captureEvidence);
                return;
            }

            SetFailure(entity, $"assert-skin-region: 宿主 '{hostName}' 捕获失败 — {captureEvidence}");
            return;
        }

        if (against is not null)
        {
            if (inspector.TryCompareRegion(hostName, region, criteria, against, out var compareEvidence))
            {
                BackEndLog.Log("Command_Assert_SkinRegion", new { hostName, mode = "against:" + against, evidence = compareEvidence });
                SetSuccess(entity, compareEvidence);
                return;
            }

            SetFailure(entity, $"assert-skin-region: 宿主 '{hostName}' 与快照 '{against}' 比对未通过 — {compareEvidence}");
            return;
        }

        if (inspector.TryInspectRegion(hostName, region, criteria, out var evidence))
        {
            BackEndLog.Log("Command_Assert_SkinRegion", new { hostName, mode = "inspect", evidence });
            SetSuccess(entity, evidence);
            return;
        }

        SetFailure(entity, $"assert-skin-region: 宿主 '{hostName}' 未通过 — {evidence}");
    }

    /// <summary>解析 <c>x,y,w,h</c> 矩形（不合法 ⇒ false，不静默取半截）。</summary>
    private static bool TryParseRect(string value, out SkinRect rect)
    {
        rect = default;
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4) return false;
        if (!int.TryParse(parts[0], out var x) || !int.TryParse(parts[1], out var y)
            || !int.TryParse(parts[2], out var w) || !int.TryParse(parts[3], out var h)) return false;
        rect = new SkinRect(x, y, w, h);
        return true;
    }

    private void AssertContainer(Entity entity, CommandMetaComponent meta)
    {
        // 非容器可寻址空间：名字属于这些空间却按容器断言 ⇒ NotAContainer（类别可读，不再误报 HostNotResolved）。
        NameSpaceId[] s_nonContainerSpaces = [NameSpaceId.Scope, NameSpaceId.ConfigFile, NameSpaceId.Form];
        // 目标串切分唯一实现（InvocationTokens）：命令层不再手写 Split(' ')/IndexOf(' ')。
        var rest = InvocationTokens.TailAfter(meta.Target, "container") ?? "";
        var tokens = InvocationTokens.Tokenize(rest);

        string hostName;
        string countExpr;
        if (tokens.Count >= 2)
        {
            hostName = tokens[0];
            countExpr = tokens[1];
        }
        else
        {
            hostName = GetParamString(meta, "container") ?? GetParamString(meta, "host") ?? "";
            var countParam = GetParamString(meta, "count");
            var opParam = GetParamString(meta, "op") ?? ">=";
            countExpr = countParam != null ? $"{opParam}{countParam}" : "";
        }

        if (string.IsNullOrWhiteSpace(hostName) || string.IsNullOrWhiteSpace(countExpr))
        {
            SetFailure(entity, "assert-container: 语法应为 'assert container <hostName> count<op><n>'（如 'count>0'）");
            return;
        }

        var service = AppServiceProvider.Resolve<ContainerAssertionService>();
        if (service == null)
        {
            SetFailure(entity, "assert-container: ContainerAssertionService 未注册");
            return;
        }

        // 判定语义与失败文案全部由断言内核产出（类别机读、文案单一源），命令层只做语法适配。
        var diagnosis = service.AssertContainer(hostName, countExpr);

        // E2：名字存在但不是容器 ⇒ 报 NotAContainer（只在「名字属于非容器可寻址空间」时改写；
        // 面板容器（Panel/GroupBox）由断言内核的第二段寻址直接判定，不再走这里）。
        if (!diagnosis.IsSuccess && diagnosis.Kind == ContainerFailureKind.HostNotResolved)
        {
            foreach (var space in s_nonContainerSpaces)
            {
                if (!NameSpaceRegistry.Resolve(space, hostName).Found) continue;
                diagnosis = ContainerDiagnosis.Of(
                    ContainerFailureKind.NotAContainer,
                    subject: hostName, host: hostName, expected: countExpr);
                break;
            }
        }

        if (!diagnosis.IsSuccess)
        {
            SetFailure(entity, AssertionDiagnosisLog.Report("assert-container", diagnosis));
            return;
        }

        BackEndLog.Log("Command_Assert_Container", new { hostName, expected = countExpr, actual = diagnosis.Actual });
        SetSuccess(entity, hostName);
    }


    private static string? ExtractSubTarget(CommandMetaComponent meta, string subName)
        => InvocationTokens.TailAfter(meta.Target, subName);

}


public class ValidateSystem : CommandSystemBase
{
    private readonly ContainerAssertionService? _assertionService;

    public ValidateSystem(EntityManager entityManager)
        : base(entityManager, "validate")
    {
        _assertionService = AppServiceProvider.Resolve<ContainerAssertionService>();
    }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        var target = meta.Target;
        if (string.IsNullOrWhiteSpace(target))
        {
            SetFailure(entity, "validate: 缺少目标控件名");
            return;
        }

        try
        {
            // 定位统一经断言内核（唯一寻址口径）：控件不存在 / 未挂载（孤儿）由诊断类别区分，
            // 不再在此手写「未找到控件（作用域 X 内）」与「孤儿控件」两套文案。
            var scopeOrHost = GetScopeParameter(meta);
            var lookup = _assertionService?.Locate(target, scopeOrHost);
            if (lookup == null)
            {
                SetFailure(entity, "validate: ContainerAssertionService 未注册");
                return;
            }

            if (!lookup.IsFound)
            {
                SetFailure(entity, AssertionDiagnosisLog.Report("validate", lookup.ToDiagnosis()));
                return;
            }

            var foundControl = lookup.Control!;

            // P7：文本断言——expectedText 参数存在即参与比对（含空串：合法"期望空文本"断言，如 commandTextBox 初始为空）。
            // 模板 ExpectedText 缺失展开为 expectedText=（空串）时同样参与比对：非空控件必然失配 → fail-fast，杜绝静默降级为存在性检查。
            if (meta.Parameters != null && meta.Parameters.TryGetValue("expectedText", out var expectedTextObj))
            {
                var expectedText = expectedTextObj?.ToString() ?? "";
                var actualText = foundControl.Text ?? "";
                if (!string.Equals(actualText, expectedText, StringComparison.Ordinal))
                {
                    SetFailure(entity, $"validate: 控件 '{target}' 文本不匹配 — 期望 '{expectedText}', 实际 '{actualText}'");
                    return;
                }
                BackEndLog.Log("Command_Validate_TextMatch",
                    new { target, expected = expectedText, actual = actualText });
            }

            if (meta.Parameters != null
                && (meta.Parameters.TryGetValue("expectedX", out var xObj)
                    || meta.Parameters.TryGetValue("x", out xObj))
                && (meta.Parameters.TryGetValue("expectedY", out var yObj)
                    || meta.Parameters.TryGetValue("y", out yObj)))
            {
                var expectedX = ConvertToInt(xObj);
                var expectedY = ConvertToInt(yObj);
                if (expectedX.HasValue && expectedY.HasValue)
                {
                    var actualLocation = foundControl.Location;
                    if (actualLocation.X != expectedX.Value || actualLocation.Y != expectedY.Value)
                    {
                        SetFailure(entity,
                            $"validate: 控件 '{target}' 位置不匹配 — 期望 ({expectedX.Value},{expectedY.Value}), 实际 ({actualLocation.X},{actualLocation.Y})");
                        return;
                    }
                    BackEndLog.Log("Command_Validate_PositionMatch",
                        new { target, expectedX = expectedX.Value, expectedY = expectedY.Value, actualX = actualLocation.X, actualY = actualLocation.Y });
                }
            }

            BackEndLog.Log("Command_Validate_Success", new { target });
            SetSuccess(entity, target);
        }
        catch (Exception ex)
        {
            SetFailure(entity, $"validate '{target}' 失败: {ex.Message}");
        }
    }

    private static int? ConvertToInt(object? value)
    {
        if (value == null) return null;
        if (value is int i) return i;
        if (value is string s && int.TryParse(s, out var parsed)) return parsed;
        if (value is long l) return (int)l;
        if (value is double d) return (int)d;
        return null;
    }


    private static string? GetScopeParameter(CommandMetaComponent meta)
    {
        if (meta.Parameters != null && meta.Parameters.TryGetValue("scope", out var scopeObj) && scopeObj != null)
            return scopeObj.ToString();
        return null;
    }

}

/// <summary>
/// 命令层语法辅助（ValidateSystem/AssertSystem/ValidateMountSystem 复用）。
/// 挂载/归属/计数判定不再在此实现——单一权威已收敛到 FrameworkAbstractions.ContainerAssertionService。
/// </summary>
internal static class ValidateSystemHelpers
{
    /// <summary>从命令参数取值。</summary>
    public static string? GetParamString(CommandMetaComponent meta, string key)
    {
        if (meta.Parameters != null && meta.Parameters.TryGetValue(key, out var val) && val != null)
            return val.ToString();
        return null;
    }

    // 计数表达式解析（CountOp/TryParseCountExpr/CompareCount 的历史副本）已移除——
    // 单一实现收敛到 ContainerAssertionService（唯一权威），命令层仅做 token 切分，不再重复解析/比较。
}

/// <summary>
/// P7：挂载断言命令——校验控件已挂载到指定宿主（「控件存在 ≠ 挂载可见」的直接判据）。
/// 语法: validate-mount &lt;control&gt; parent=&lt;hostName&gt; [visible]
/// S3：语义移交 ContainerAssertionService（唯一断言权威），命令层仅做薄语法适配。
/// </summary>
public class ValidateMountSystem : CommandSystemBase
{
    private readonly FrameworkAbstractions.WinFormsAbstractions.IControlFinder? _controlFinder;

    public ValidateMountSystem(EntityManager entityManager)
        : base(entityManager, "validate-mount", "mount")
    {
        _controlFinder = AppServiceProvider.Resolve<FrameworkAbstractions.WinFormsAbstractions.IControlFinder>();
    }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        var target = meta.Target;
        if (string.IsNullOrWhiteSpace(target))
        {
            SetFailure(entity, "validate-mount: 缺少目标控件名");
            return;
        }

        try
        {
            var parent = ValidateSystemHelpers.GetParamString(meta, "parent");
            var requireVisible = meta.Parameters != null && meta.Parameters.ContainsKey("visible");

            var service = AppServiceProvider.Resolve<ContainerAssertionService>();
            if (service == null)
            {
                SetFailure(entity, "validate-mount: ContainerAssertionService 未注册");
                return;
            }

            // 一次调用走完「定位 + 挂载 + 可见」：避免先前挂载/可见两段各出一套文案（validate-mount / validate 前缀漂移）。
            var diagnosis = service.AssertMounted(target, hostKey: parent, requireVisible: requireVisible);
            if (!diagnosis.IsSuccess)
            {
                SetFailure(entity, AssertionDiagnosisLog.Report("validate-mount", diagnosis));
                return;
            }

            BackEndLog.Log("Command_Validate_Mount_Success", new { target, parent = parent ?? "(form)", visible = requireVisible });
            SetSuccess(entity, target);
        }
        catch (Exception ex)
        {
            SetFailure(entity, $"validate-mount '{target}' 失败: {ex.Message}");
        }
    }
}
