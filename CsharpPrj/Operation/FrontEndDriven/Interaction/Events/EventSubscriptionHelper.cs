#nullable enable

using System;
using System.Windows.Forms;
using Modules.Pipeline;
using Plate.HtmlViewer;

namespace FrontEndDriven.Shared;

/// <summary>
/// 事件订阅统一分派（D6 收敛 + E1 修复；Q2-4 管线化）：事件名（大小写不敏感）→ 控件物理事件订阅的唯一实现。
/// <para>checkedchanged/selectedindexchanged/valuechanged 等跨类型事件按控件实际类型分派，
/// 消除 EventBindingSystem 与 InputCapturePort 各自 switch 的重复与实现漂移
/// （InputCapturePort 曾对 RadioButton 强制转 CheckBox 抛 InvalidCastException）。</para>
/// <para>分派机制：<c>PipelineSwitch</c>（键 = 事件名）+ <c>AsBranch</c> 分支表——**表即真源**：
/// <see cref="PhysicallySubscribableEvents"/> 由表键派生，新增可订阅事件只改表一处（分支体 = 迁移前 case 体，逐字一致）。</para>
/// </summary>
public static class EventSubscriptionHelper
{
    /// <summary>
    /// 事件名 → 物理订阅分支（**唯一真源**）：键 = 小写事件名；分支体负责订阅并把
    /// <see cref="SubscriptionContext.Subscribed"/> 置位。
    /// </summary>
    private static readonly Dictionary<string, IPipeline<SubscriptionContext, SubscriptionContext>> Branches =
        BuildBranches();

    /// <summary>
    /// 分派器（键 = 事件名；缺省分支 = 无操作 → 返回 false，与迁移前「switch 无匹配」同语义）。
    /// </summary>
    private static readonly PipelineSwitch<SubscriptionContext, string> Dispatcher = new(
        context => context.EventName,
        Branches,
        defaultBranch: Branch(_ => { }),
        name: "EventSubscriptionDispatch",
        description: "事件名 → 控件物理事件订阅（Q2-4）");

    /// <summary>
    /// 可物理订阅事件名集合（E5 单一真源）——**由 <see cref="Branches"/> 键集派生**（禁再手抄一份：
    /// 迁移前本集合与 switch 分派双处维护，漂移即校验器误报/漏报）。
    /// 与 <see cref="EventHelper.StandardEventTypes"/>（标准事件名词典，约 50 个，另用于 PascalCase 映射）区分：
    /// 后者含大量标准 WinForms 事件但本分派器未实现物理挂接。校验器（EventBindingValidator）据本集合对
    /// "标准词表有、能力集无"的事件发出明确告警。
    /// </summary>
    public static readonly HashSet<string> PhysicallySubscribableEvents = new(
        Branches.Keys, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 按事件名订阅控件物理事件（<paramref name="onRaised"/> 为事件触发回调，无负载——存量入口零回归）。
    /// 返回 true=已成功订阅；false=事件名不支持/控件类型不匹配/消息通道被 plate 桥占用（由调用方决定记录/跳过语义）。
    /// </summary>
    public static bool TrySubscribe(Control control, string eventName, Action onRaised)
        => TrySubscribe(control, eventName, _ => onRaised());

    /// <summary>
    /// 带负载订阅（通用能力）：回调收到物理 <c>EventArgs</c>，调用方可提取事件上下文（如 TreeEventArgs.Node.Tag）。
    /// 旧 <see cref="Action"/> 重载内部包装为忽略负载，行为与迁移前逐字一致（零回归）。
    /// </summary>
    public static bool TrySubscribe(Control control, string eventName, Action<object?> onRaised)
        => TrySubscribeDetailed(control, eventName, onRaised) == SubscriptionOutcome.Subscribed;

    /// <summary>三态订阅（无负载）——兼容存量调用点。</summary>
    public static SubscriptionOutcome TrySubscribeDetailed(Control control, string eventName, Action onRaised)
        => TrySubscribeDetailed(control, eventName, _ => onRaised());

    /// <summary>
    /// 三态订阅（E-18 + 负载透传）：「事件不支持/控件类型不匹配」与「消息通道已被 plate 桥占用」不得混为一谈——
    /// 后者是合法路由仲裁（plate 桥为 htmlviewer message 权威入口），ECS 绑定不应因此被丢弃或报“不支持”。
    /// </summary>
    public static SubscriptionOutcome TrySubscribeDetailed(Control control, string eventName, Action<object?> onRaised)
    {
        if (control == null || string.IsNullOrWhiteSpace(eventName) || onRaised == null)
            return SubscriptionOutcome.Unsupported;

        var context = new SubscriptionContext(control, eventName.ToLowerInvariant(), onRaised);
        Dispatcher.Execute(context);
        if (context.Subscribed) return SubscriptionOutcome.Subscribed;
        if (context.ChannelOccupied) return SubscriptionOutcome.ChannelOccupied;
        return SubscriptionOutcome.Unsupported;
    }

    /// <summary>分支包装（机制单源 = 框架 <c>AsBranch</c>）。</summary>
    private static IPipeline<SubscriptionContext, SubscriptionContext> Branch(Action<SubscriptionContext> body)
        => body.AsBranch("SubscribeBranch");

    /// <summary>订阅分派上下文：控件 + 事件名（已小写）+ 回调 + 订阅结果位。</summary>
    private sealed class SubscriptionContext(Control control, string eventName, Action<object?> onRaised)
    {
        internal Control Control { get; } = control;

        internal string EventName { get; } = eventName;

        internal Action<object?> OnRaised { get; } = onRaised;

        /// <summary>是否已完成物理订阅（分支置位；false = 事件不支持 / 控件类型不匹配 / 通道被占用）。</summary>
        internal bool Subscribed { get; set; }

        /// <summary>消息通道已被 plate 桥占用（合法仲裁结果，非“不支持”）。</summary>
        internal bool ChannelOccupied { get; set; }
    }

    /// <summary>分支表（事件名 → 订阅动作；分支体 = 迁移前 <c>case</c> 体，逐字一致）。</summary>
    private static Dictionary<string, IPipeline<SubscriptionContext, SubscriptionContext>> BuildBranches()
        => new(StringComparer.Ordinal)
        {
            ["click"] = Branch(context =>
            {
                context.Control.Click += (_, e) => context.OnRaised(e);
                context.Subscribed = true;
            }),

            ["doubleclick"] = Branch(context =>
            {
                context.Control.DoubleClick += (_, e) => context.OnRaised(e);
                context.Subscribed = true;
            }),

            ["textchanged"] = Branch(context =>
            {
                context.Control.TextChanged += (_, e) => context.OnRaised(e);
                context.Subscribed = true;
            }),

            ["checkedchanged"] = Branch(context =>
            {
                // CheckBox / RadioButton 共享 CheckedChanged 事件名（RadioButton 非 CheckBox 派生，须分别匹配）
                switch (context.Control)
                {
                    case CheckBox checkBox:
                        checkBox.CheckedChanged += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                        return;
                    case RadioButton radioButton:
                        radioButton.CheckedChanged += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                        return;
                }
            }),

            ["selectedindexchanged"] = Branch(context =>
            {
                // CheckedListBox 继承 ListBox，须先子类后基类
                switch (context.Control)
                {
                    case ListView listView:
                        listView.SelectedIndexChanged += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                        return;
                    case ComboBox comboBox:
                        comboBox.SelectedIndexChanged += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                        return;
                    case CheckedListBox checkedListBox:
                        checkedListBox.SelectedIndexChanged += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                        return;
                    case ListBox listBox:
                        listBox.SelectedIndexChanged += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                        return;
                }
            }),

            ["visiblechanged"] = Branch(context =>
            {
                // 只在「变为可见」时触发（离开不算）：页面/面板级「进入即启动」的唯一挂接点。
                // TabPage 的子控件随页签切换改变有效可见性，故本事件即「切到该页」。
                context.Control.VisibleChanged += (_, e) =>
                {
                    if (context.Control.Visible) context.OnRaised(e);
                };
                context.Subscribed = true;
            }),

            ["valuechanged"] = Branch(context =>
            {
                switch (context.Control)
                {
                    case NumericUpDown numericUpDown:
                        numericUpDown.ValueChanged += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                        return;
                    case TrackBar trackBar:
                        trackBar.ValueChanged += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                        return;
                    case DateTimePicker dateTimePicker:
                        dateTimePicker.ValueChanged += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                        return;
                }
            }),

            ["afterselect"] = Branch(context =>
            {
                if (context.Control is TreeView treeView)
                {
                    treeView.AfterSelect += (_, e) => context.OnRaised(e);
                    context.Subscribed = true;
                }
            }),

            // treeview 懒加载挂接点：事件负载 = TreeViewEventArgs/CancelEventArgs，函数侧用 property=Node.Tag 取节点 id。
            ["beforeexpand"] = Branch(context =>
            {
                if (context.Control is TreeView treeView)
                {
                    treeView.BeforeExpand += (_, e) => context.OnRaised(e);
                    context.Subscribed = true;
                }
            }),

            ["afterexpand"] = Branch(context =>
            {
                if (context.Control is TreeView treeView)
                {
                    treeView.AfterExpand += (_, e) => context.OnRaised(e);
                    context.Subscribed = true;
                }
            }),

            ["beforecollapse"] = Branch(context =>
            {
                if (context.Control is TreeView treeView)
                {
                    treeView.BeforeCollapse += (_, e) => context.OnRaised(e);
                    context.Subscribed = true;
                }
            }),

            ["aftercollapse"] = Branch(context =>
            {
                if (context.Control is TreeView treeView)
                {
                    treeView.AfterCollapse += (_, e) => context.OnRaised(e);
                    context.Subscribed = true;
                }
            }),

            ["nodeclick"] = Branch(context =>
            {
                if (context.Control is TreeView treeView)
                {
                    treeView.NodeMouseClick += (_, e) => context.OnRaised(e);
                    context.Subscribed = true;
                }
            }),

            ["selectionchanged"] = Branch(context =>
            {
                if (context.Control is DataGridView dataGridView)
                {
                    dataGridView.SelectionChanged += (_, e) => context.OnRaised(e);
                    context.Subscribed = true;
                }
            }),

            ["message"] = Branch(context =>
            {
                // htmlviewer：HTML 侧 [data-cmd] 元素点击 → postMessage → MessageReceived（负载存于 LastMessagePayloadJson，参数绑定经 eventPayload 源读取）。
                // D3 单入口（仲裁式，去时机布尔）：plate 消息桥（HtmlBackendRuntime.AttachHostMessage）为 htmlviewer message 的权威路由；
                // ECS 仅在无 plate 桥占用该控件时回退订阅——抢占式仲裁使「先订阅/后订阅」等价，消除同一 postMessage 双路调用与双写。
                if (context.Control is HtmlViewer htmlViewer)
                {
                    if (string.IsNullOrWhiteSpace(htmlViewer.Name))
                    {
                        // 未命名控件（测试桩/非常规宿主）：无 plate 桥可占用该控件，回退直接订阅以保能力集契约。
                        htmlViewer.MessageReceived += (_, e) => context.OnRaised(e);
                        context.Subscribed = true;
                    }
                    else
                    {
                        // 命名控件：抢占式仲裁——plate 桥已占用时不重复订阅（消除双路调用/双写）。
                        var token = htmlViewer.TryAcquireMessageChannelIfIdle(
                            htmlViewer.Name, (_, e) => context.OnRaised(e));
                        if (token is not null)
                            context.Subscribed = true;
                        else
                            context.ChannelOccupied = true; // plate 桥已占用：路由仍有效，仅 ECS 不重复订阅
                    }
                }
            }),
        };
}

/// <summary>事件订阅三态结果（E-18）：成功 / 通道被 plate 桥合法占用 / 事件或控件不受支持。</summary>
public enum SubscriptionOutcome
{
    Unsupported,
    Subscribed,
    ChannelOccupied
}
