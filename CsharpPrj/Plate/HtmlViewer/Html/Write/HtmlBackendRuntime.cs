#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ContractFramework.Runtime;
using Plate.HtmlViewer;
using TConfig;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>HTML 写回方式（宿主控件声明 <c>writeback</c> 驱动；缺省 Navigate 零回归）。</summary>
public enum HtmlWriteBackMode
{
    /// <summary>整页重载（<c>NavigateToString</c>）：整文档替换，滚动/焦点/展开态随之重置。</summary>
    Navigate,

    /// <summary>内容补丁（仅替换 body/容器 <c>innerHTML</c> 并保存恢复滚动、展开与焦点态）：不重载文档，UI 位置保持。</summary>
    Patch,
}

/// <summary>
/// HTML 后端运行时——把宿主注入的单一通道 <see cref="IHtmlChannel"/>（由 htmlviewer 实现）+ 声明控件树 +
/// 函数调用端口组装为事件桥/脚本桥的执行上下文。宿主在创建 htmlviewer 后装配。
/// 所有 WinForms→HTML 传递（整页渲染 / 页内 DOM 指令 / 事件回传）都经 <see cref="IHtmlChannel"/> 单一通道，CoreWebView2
/// 访问与 UI 线程封送收敛在通道实现（HtmlViewer）内。
/// </summary>
public sealed partial class HtmlBackendRuntime : IUiRenderExecutor, IDisposable
{
    private readonly IHtmlChannel _channel;
    private readonly HtmlEventBridge.HtmlFunctionInvoker _invoker;
    private readonly HtmlEventBridge _eventBridge;
    private readonly HtmlScriptBridge _scriptBridge;
    private readonly IReadOnlyDictionary<string, ControlConfig> _controlsByName;
    /// <summary>宿主内容写回端口（DIP 剥离后的 Observe 收敛写抽象）：由连接层 FrontEndDriven 注入实现
    // （ObservedHtmlChannel 内部经 ObserveSessionManager + WebView2Transport）；null → 走纯渲染（无收敛语义）。
    private readonly HtmlWritePump? _writePump;

    /// <summary>写去重账本（唯一状态源）：宿主注入 <see cref="IWriteArbiter"/> 时由其持版本/指纹，
    /// 否则本地记账；四条写路径（host/region/tree/stream）共用同一准入与提交入口。</summary>
    private readonly WriteLedger _ledger;

    /// <summary>内容指纹单源（P3）：缺省 plate 内置 <see cref="UiFingerprint.Of"/>；宿主可注入框架指纹
    /// （<c>Strategy.Refresh.Ports.IFingerprint</c>）使领域与写落地共用同一口径。</summary>
    private readonly Func<string, string> _fingerprint;

    /// <summary>刷新追踪号工厂（必填）：唯一实现由上层注入 <c>Strategy.Refresh.Diagnostics.RefreshTraceId.New</c>，
    /// 使一次刷新贯穿 push→page→dispatch→sink 用同一来源（Plate 不持有第二个序号空间）。</summary>
    private readonly Func<string, string> _traceFactory;

    /// <summary>写回运行时开关与预算（B5-1；宿主未注入 ⇒ <see cref="UiWriteRuntimeOptions.Default"/>）。</summary>
    private readonly UiWriteRuntimeOptions _options;

    /// <summary>写回指标（B5-2；单源只读埋点，宿主导出）。</summary>
    private readonly UiWriteMetrics _metrics;

    /// <summary>上次指标上报时刻（60s 限流单源）。</summary>
    private long _lastMetricsReportMs;

    /// <summary>键控树写端口（L2 HTML 实现；经通道执行 <c>__uiReconcile.applyTree</c>）。</summary>
    private readonly HtmlTreeWriter _treeWriter;

    // 已装配的宿主 htmlviewer 消息订阅（控件名 → 订阅；幂等，重复 AttachHostMessage 先解除旧订阅）
    private readonly Dictionary<string, IDisposable> _hostSubscriptions = new(StringComparer.OrdinalIgnoreCase);

    private static string HostSlot(string name) => "host:" + name;
    private static string RegionSlot(string name) => "region:" + name;
    private static string TreeSlot(string name) => "tree:" + name;

    /// <summary>流槽（append-only 面：日志 / 过程帧 / 气泡）：与 region/tree 同属写去重命名空间，前缀隔离不串。</summary>
    private static string StreamSlot(string name) => "stream:" + name;

    /// <summary>已完成整页渲染（文档壳 + 主题 CSS 就位）的宿主控件：首次写回必须整页渲染（补丁只换 body，头/主题需先落地）。</summary>
    private readonly ConcurrentDictionary<string, byte> _navigatedHosts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>写回方式声明值（ControlConfig.Writeback）→ 补丁模式。</summary>
    private const string PatchWritebackValue = "patch";

    public HtmlBackendRuntime(
        IHtmlChannel channel,
        IReadOnlyDictionary<string, ControlConfig> declaration,
        HtmlEventBridge.HtmlFunctionInvoker invoker,
        HtmlWritePump? writePump = null,
        IWriteArbiter? writeArbiter = null,
        Func<string, string>? fingerprint = null,
        Func<string, string>? traceFactory = null,
        UiWriteRuntimeOptions? options = null,
        UiWriteMetrics? metrics = null)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _invoker = invoker ?? throw new ArgumentNullException(nameof(invoker));
        _controlsByName = declaration ?? throw new ArgumentNullException(nameof(declaration));
        _writePump = writePump;
        _ledger = new WriteLedger(writeArbiter);
        _fingerprint = fingerprint ?? UiFingerprint.Of;
        _traceFactory = traceFactory ?? throw new ArgumentNullException(nameof(traceFactory));
        _options = options ?? UiWriteRuntimeOptions.Default;
        _metrics = metrics ?? new UiWriteMetrics();
        _lastMetricsReportMs = Environment.TickCount64;
        _treeWriter = new HtmlTreeWriter(channel, enforceKeyConflict: _options.KeyConflictMode == KeyConflictPolicy.Enforce)
            { Diagnostics = Report };
        Readiness = new HtmlRuntimeReadinessReport();
        _eventBridge = new HtmlEventBridge(declaration, channel, invoker);
        // P0：事件桥的计划产物（RenderOutput.Plan）经本运行时（写协调器）单点落地——领域侧只产产物、不触通道。
        _eventBridge.RenderExecutor = this;
        // B2/R3：页面回投 uiState 的落点（装配期按 htmlPage.state 初始化）。
        _eventBridge.PageState = PageState;
        // R2：区域写端口自注册（事件总线按元素归属解析拥有者；Dispose 注销）。
        PageRegionWriterRegistry.Register(this);
        // 脚本桥与事件桥共享同一通道；exec 端口取文本叙述（计划产物不适用脚本 exec，单一实例避免重复 new）。
        _scriptBridge = new HtmlScriptBridge(channel,
            async (name, parameters) => (await invoker(name, parameters).ConfigureAwait(false)).Text ?? string.Empty);
        // 聚合事件桥链路诊断到本运行时统一出口（宿主接线到日志门面）。
        _eventBridge.Diagnostics += Report;
    }

    public IHtmlChannel Channel => _channel;

    /// <summary>页面受控态仓库（B2/R3）：装配期按 htmlPage.state 初始化；回投/参数读取唯一来源。</summary>
    public UiPageStateStore PageState { get; } = new();

    /// <summary>接线框架入口（透传到事件桥；null = 旧直调路径）。</summary>
    public IUiWireIngress? WireIngress
    {
        get => _eventBridge.WireIngress;
        set => _eventBridge.WireIngress = value;
    }

    /// <summary>Primary = 投递成功后不再直调；false = Shadow。</summary>
    public bool WireIngressPrimary
    {
        get => _eventBridge.WireIngressPrimary;
        set => _eventBridge.WireIngressPrimary = value;
    }

    /// <summary>宿主消息直调（接线 handler 复用；不经接线入口）。</summary>
    public Task<string> DispatchHostMessageDirectAsync(
        string hostControlName, string messagePayload, CancellationToken ct = default)
        => _eventBridge.DispatchHostMessageDirectAsync(hostControlName, messagePayload, ct);

    /// <summary>页面事件直调（接线 handler 复用；不经接线入口）。</summary>
    public Task<string> DispatchPageEventDirectAsync(
        string? controlName, string eventName, string? eventPayload, CancellationToken ct = default)
        => _eventBridge.DispatchPageEventDirectAsync(controlName, eventName, eventPayload, ct);

    /// <summary>交互总线端口（A2）：转发到事件桥；null = 只用旧直调路径。</summary>
    public IHtmlInteractionPort? InteractionPort
    {
        get => _eventBridge.InteractionPort;
        set => _eventBridge.InteractionPort = value;
    }

    /// <summary>交互路由（A2 灰度开关）。</summary>
    public HtmlInteractionRoute InteractionRoute
    {
        get => _eventBridge.InteractionRoute;
        set => _eventBridge.InteractionRoute = value;
    }

    /// <summary>
    /// 消息调度器（F1，可选）：装配后页面消息只在 UI 线程入队（O(1)），
    /// 取数/渲染在 worker 串行执行；DOM 落地仍经 <see cref="IHtmlChannel"/> 单点封送。
    /// null ⇒ 维持「UI 线程直接执行」旧路径（零回归）。
    /// </summary>
    public IWebMessageScheduler? MessageScheduler { get; set; }

    /// <summary>写回运行时开关/预算（宿主只读视图）。</summary>
    public UiWriteRuntimeOptions Options => _options;

    /// <summary>写回指标（单源只读；宿主可导出为日志/面板）。</summary>
    public UiWriteMetrics Metrics => _metrics;

    /// <summary>IUiRenderExecutor：执行写回计划（单一 DOM 写落地入口）。事件桥/业务侧产出的
    /// <see cref="RenderOutput.Plan"/> 一律经此落地（P0 单写者）。<paramref name="source"/> 为写回来源（必填）：
    /// 与 <see cref="UiWritePlan.Source"/> 不一致时显式记异常（来源漂移可见化，不静默）。</summary>
    public Task<UiWriteResult> ExecuteAsync(UiWritePlan plan, UiWriteSource source, string? traceId = null, CancellationToken ct = default)
    {
        if (plan is not null && plan.Source != source && source != UiWriteSource.Mount)
        {
            Report("EventBridge_writeback",
                $"来源漂移 plan.Source={plan.Source} 调用方 source={source} kind={plan.Kind}（按调用方来源落地）");
        }

        // 调用方来源是唯一裁决面：不得回落 plan.Source（否则 Refresh/Interactive 被计划自述覆盖）。
        return WriteAsync(plan, source, traceId, ct);
    }

    /// <summary>装配就绪报告：静态项由组合根填充，消息订阅项由 <see cref="AttachHostMessage"/> 更新。</summary>
    public HtmlRuntimeReadinessReport Readiness { get; }

    private readonly DiagnosticPort _diagnostics = new();

    /// <summary>消息桥链统一诊断出口（category, message；宿主接线到日志门面，未接线为空操作）。
    /// 汇总通道（<see cref="IHtmlChannel"/>）webmessage 埋点 + 事件桥链路（route/invoke/writeback）埋点。</summary>
    public Action<string, string>? Diagnostics { get => _diagnostics.Sink; set => _diagnostics.Sink = value; }

    private void Report(string category, string message) => _diagnostics.Report(category, message);

    // F1 单飞合并：每控件至多一个在飞写；在飞期间的重入/并发写按来源优先级合并（latest-wins），
    // 使「写回↔消息桥成环」在结构上无法累积深度/并发。
    private readonly ControlSerialQueue _writeQueue = new();

    /// <summary>目标级连续失败计数（熔断判据：达 <see cref="UiWriteRuntimeOptions.ConsecutiveFailureLimit"/> 即降级）。</summary>
    private readonly ConcurrentDictionary<string, int> _consecutiveWriteFailures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>目标级降级退避到点时刻（Environment.TickCount64；缺键 = 未降级）。窗口内不再发起写回。</summary>
    private readonly ConcurrentDictionary<string, long> _writeBackoffUntilMs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>一次写回核心的结局（单条结果行的唯一数据源；核心本身不出声，避免入口/核心各打一条）。</summary>
    /// <param name="ContentKey">本次写回内容的内容键（指纹）——drain 靠它判「同一内容被反复重写」的重入自环。</param>
    private readonly record struct HostWriteOutcome(
        string Result,
        bool Written,
        TimeSpan? Window = null,
        string? Ack = null,
        string? FailureType = null,
        string? FailureMessage = null,
        string? ContentKey = null);

    /// <summary>写回请求计数（按控件，含被在飞合并的请求）：长跑 drain 的「写回请求率」事实源。</summary>
    private readonly ConcurrentDictionary<string, long> _writeRequestCounts = new(StringComparer.OrdinalIgnoreCase);

    private long RequestCount(string hostControlName)
        => _writeRequestCounts.TryGetValue(hostControlName, out var count) ? count : 0;

    /// <summary>脚本桥命令协议 set/get/click/exec/sleep 落到 HTML 原生元素——运行时唯一实例。</summary>
    public HtmlScriptBridge ScriptBridge => _scriptBridge;

    /// <summary>注册函数调用端口（事件桥/脚本桥共用）。</summary>
    public HtmlEventBridge.HtmlFunctionInvoker Invoker => _invoker;

    public Task<string> HandleEventAsync(string payload, CancellationToken ct = default)
        => _eventBridge.HandleAsync(payload, ct);

    /// <summary>消息路由执行体（F1 worker / 旧路径共用）：异常统一诊断，不向页面回抛。</summary>
    private async Task HandleMessageAsync(string hostControlName, string json, CancellationToken ct)
    {
        try
        {
            // 单协议路由中枢：data-cmd="event:{name}" 已由点击桥翻译回事件负载（含 event+name）→ 页内声明事件 HandleAsync；
            // 否则（cmd 消息桥 selectTask/selectType 等）→ 宿主 events.message 路由。
            var (eventName, controlName, _) = HtmlEventBridge.ParsePayload(json);
            var handled = !string.IsNullOrWhiteSpace(eventName) && !string.IsNullOrWhiteSpace(controlName)
                ? await _eventBridge.HandleAsync(json, ct).ConfigureAwait(false)
                : await _eventBridge.HandleHostMessageAsync(hostControlName, json, ct).ConfigureAwait(false);

            // 事件桥以文本回执表达「未找到控件 / 未声明事件绑定 / 未分发」——此前直接丢弃 ⇒ 点击无效且零日志。
            if (IsUnhandledResult(handled))
            {
                Report("HtmlChannel_event_unhandled",
                    $"event={eventName}, name={controlName ?? hostControlName}, result={TextUtil.Truncate(handled)}");
            }
            else if (!string.IsNullOrEmpty(handled))
            {
                // 成功回执同样保留（Debug 级）：点击链路端到端可追溯，而不只在失败时可见。
                Report("HtmlChannel_event_result",
                    $"event={eventName}, name={controlName ?? hostControlName}, result={TextUtil.Truncate(handled)}");
            }
        }
        catch (Exception ex)
        {
            // 收敛静默 catch：记录错误分类 + 上下文（仍不向页面回抛，但必须有诊断出口）。
            Report("HtmlChannel_webmessage_error", $"消息路由异常: {ex.GetType().Name}: {ex.Message}, 负载={TextUtil.Truncate(json)}");
        }
    }

    /// <summary>事件桥回执是否为「未处理」失败（成功产物的叙述文本不算失败）。</summary>
    private static bool IsUnhandledResult(string? result)
        => !string.IsNullOrEmpty(result) &&
           (result.StartsWith("未找到控件", StringComparison.Ordinal)
            || result.StartsWith("未声明事件绑定", StringComparison.Ordinal)
            || result.StartsWith("事件未分发", StringComparison.Ordinal)
            || result.StartsWith("事件缺少", StringComparison.Ordinal)
            || result.StartsWith("交互未分发", StringComparison.Ordinal));

    /// <summary>
    /// 按宿主控件声明 events["message"] 自动绑定 MessageReceived（声明驱动：函数名/参数映射/output 全部来自声明，不在硬编码）。
    /// 幂等：重复 attach 同一控件先解除旧订阅；声明未含 message 事件则不订阅（声明即开关）。
    /// 注册宿主内容写回端口（output 双通道：output=宿主控件名 → RenderHtmlAsync；contentSink 为写回副作用，如同步状态供命令 get 读回）。
    /// 不再静默 return——返回 null=绑定成功；返回非空字符串=失败原因（已记入 <see cref="Readiness"/> 并置 MessageSubscribed/HostWriterRegistered）。
    /// </summary>
    public string? AttachHostMessage(IHtmlChannel channel, string hostControlName, Action<string>? contentSink = null)
    {
        if (channel is null) throw new ArgumentNullException(nameof(channel));
        if (string.IsNullOrWhiteSpace(hostControlName))
        {
            Readiness.AddProblem("AttachHostMessage: hostControlName 为空，未绑定消息桥");
            return "hostControlName 为空，未绑定消息桥";
        }

        if (_hostSubscriptions.Remove(hostControlName, out var old))
            old.Dispose();

        // 域隔离解析（单一入口）：宿主控件 = host 域偏好（裸名 → host:）。
        if (!HtmlDeclarationParser.TryResolveControl(_controlsByName, hostControlName,
                HtmlDeclarationParser.ControlDomain.Host, out var control))
        {
            Readiness.AddProblem($"AttachHostMessage: 索引未命中控件 {hostControlName}（声明未含该控件，消息桥不会订阅）");
            return $"索引未命中控件 {hostControlName}";
        }
        if (!HasMessageEvent(control))
        {
            Readiness.AddProblem($"AttachHostMessage: 控件 {hostControlName} 未声明 events.message（声明即开关，消息桥未订阅）");
            return $"控件 {hostControlName} 未声明 events.message";
        }

        // output 双通道：宿主内容写回（output=宿主控件名 → 按声明写回方式：整页渲染 或 内容补丁）。
        // S1 统一写回：Navigate 经注入的 HtmlWritePump（连接层 Observe 收敛实现，保留 Converged/Degraded 语义）投递并等待「可观测」收敛，
        // 取代裸 RenderHtmlAsync fire-and-forget——消除「写回已应用但 DOM 未就绪 → 后续交互命中旧 DOM」窗口（通用状态同步框架 I1–I4）。
        // Patch（声明 writeback=patch）经 DOM 补丁替换内容：不重载文档，滚动/展开/焦点态保持（刷新不重置 UI 位置），
        // 补丁失败（桥未就绪/元素缺失）自动回退整页渲染，绝不静默丢刷新。
        // 未注入 pump（无 Observe 消费的宿主）→ 回退纯渲染（channel.RenderHtmlAsync），plate 仍不感知 Observe 类型。
        var writeMode = ResolveWriteBackMode(hostControlName);
        // C2 单一写回入口：宿主写回闭包仅转发到 WriteHostContentAsync（哨兵/去重/补丁/收敛写/回退集中一处）。
        // 来源由事件桥显式给出（页面消息 = Interactive），禁止在此做 Mount 缺省。
        _eventBridge.RegisterHostWriter(hostControlName,
            (html, source) => WriteHostContentAsync(hostControlName, writeMode, contentSink, html, source));
        // D2 单写者：值契约（ECS 输出等）的 DOM 落地统一委托本协调器；未挂接时控件回退整页渲染。
        if (channel is HtmlViewer hostViewer)
        {
            hostViewer.HostContentWriter = (html, source, ct) =>
                WriteHostContentAsync(hostControlName, writeMode, contentSink, html, source, ct);
            // B3 单写落地：携带写回计划的产物（ECS 等部门）经此计划执行器落地，替代对 ToString 的静默丢弃。
            hostViewer.RenderPlanExecutor = plan => ExecuteAsync(plan, plan.Source, plan.TraceId);
        }

        var handler = new EventHandler<HtmlMessageReceivedEventArgs>((_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e?.Json))
                return;
            var json = e.Json;
            Report("HtmlChannel_webmessage", $"收到 postMessage: {TextUtil.Truncate(json)}");

            // F1：UI 线程只投递（O(1)）；执行体在 RefreshWorker 内串行运行。
            // 未装配 scheduler / 循环探针等必须同步返回的消息 ⇒ 沿用旧直接路径（但必须可见化，禁静默）。
            if (MessageScheduler is not null)
            {
                if (MessageScheduler.TrySchedule(json, ct => HandleMessageAsync(hostControlName, json, ct)))
                    return;
                Report("HtmlChannel_webmessage",
                    $"调度器未接管（同步回投/关闭中）⇒ UI 线程就地执行: {TextUtil.Truncate(json)}");
            }
            else
            {
                Report("HtmlChannel_webmessage",
                    $"未装配 MessageScheduler ⇒ UI 线程就地执行（可能阻塞）: {TextUtil.Truncate(json)}");
            }

            _ = HandleMessageAsync(hostControlName, json, CancellationToken.None);
        });
        // D3 单入口（仲裁式，可撤销）：抢占 hostControlName 的消息订阅权——撤销他方旧 owner，顺序无关，
        // 消除「plate 桥 + ECS 事件绑定」对同一 MessageReceived 的双路调用（重复副作用与双写根因）。
        if (channel is HtmlViewer subscribedViewer)
        {
            _hostSubscriptions[hostControlName] = subscribedViewer.AcquireMessageChannel(hostControlName, handler);
        }
        else
        {
            channel.MessageReceived += handler;
            _hostSubscriptions[hostControlName] = new Subscription(channel, handler);
        }

        Readiness.HostWriterRegistered = true;
        Readiness.MessageSubscribed = true;
        return null;
    }

    /// <summary>解装配（B1 幂等装配 + 订阅所有权）：解订阅全部宿主消息——旧运行时被覆盖后其 handler 不得成孤儿仍触发。</summary>
    public void Dispose()
    {
        foreach (var kv in _hostSubscriptions)
            kv.Value.Dispose();
        _hostSubscriptions.Clear();
        PageRegionWriterRegistry.Unregister(this);
        (MessageScheduler as IDisposable)?.Dispose();
        MessageScheduler = null;
    }

    /// <summary>
    /// 宿主内容写回入口（F1 单飞合并）：空结果跳过；同控件在飞期间的重入/并发写**合并为最新一次**
    /// （按来源优先级，不递归）——使「写回↔消息桥成环」在结构上无法累积深度/并发。
    /// <para>去重只在唯一账本（<see cref="WriteLedger"/>）判定一次；入口不再持有第二套"上次内容"。</para>
    /// <para>P4 单行结果：入口**不单独出声**——合并数经队列计数器并入本次 drain 的
    /// <c>EventBridge_writeback.result</c>；否则一次写回会产生「合并 + 收敛」成对两条（实测 651 对/97s）。</para>
    /// </summary>
    private Task WriteHostContentAsync(
        string hostControlName, HtmlWriteBackMode writeMode, Action<string>? contentSink, string html,
        UiWriteSource source = UiWriteSource.Mount, CancellationToken ct = default)
    {
        // L2 类型化：空结果 = 无内容写回（取代 NoWrite 哨兵串；调用方已按区域直接写回即返回空串）。
        if (string.IsNullOrEmpty(html))
        {
            Report("EventBridge_writeback.empty", $"写回 {hostControlName} 跳过（空结果 = 无写回内容）");
            return Task.CompletedTask;
        }

        // 请求率事实源：每个请求都记（含随后被在飞合并的）；长跑 drain 的 requests/reqDelta 由它复算。
        _writeRequestCounts.AddOrUpdate(hostControlName, 1, static (_, current) => current + 1);

        // P5 熔断：目标级降级退避窗口内不再发起写回（判据：1s 内尝试次数 ≤ ConsecutiveFailureLimit）。
        if (TryGetBackoffRemainingMs(hostControlName, out var backoffRemaining))
        {
            Report("EventBridge_writeback.degraded",
                $"写回 {hostControlName} 降级退避中（剩余 {backoffRemaining}ms，source={source}）：不再发起");
            return Task.CompletedTask;
        }

        if (!_writeQueue.TryBegin(hostControlName, html, source, out var first))
        {
            // F1 单飞合并：在飞期间的重入/并发写 → 合入待写槽（按来源优先级，不递归、不触 DOM）。
            // 计数留在队列内，由本次 drain 的末行一并复算（merged/dropped），此处不另发一条。
            _metrics.OnCoalesced();
            return Task.CompletedTask;
        }
        return DrainHostWriteAsync(hostControlName, writeMode, contentSink, first, source, ct);
    }

    /// <summary>F1 单飞 drain：串行执行该控件写；执行期间到达的写请求被合并，末态以最新一并落盘。
    /// <para>解耦（值写入 / 整页写回）：drain **不在调用方的栈上起跑**——先让出当前回合，整页写回由后续回合承接；
    /// 值 setter 的那次 UI 封送到此只完成「登记 + 排队」（<see cref="ControlSerialQueue.TryBegin"/>）即返回。</para>
    /// <para>分片节奏：一片最多 <see cref="UiWriteRuntimeOptions.MaxWritesPerDrainSlice"/> 笔或
    /// <see cref="UiWriteRuntimeOptions.DrainSliceBudgetMs"/> 毫秒，片间再让出一回合——长跑 drain 不得把 UI 线程压成纯 CPU 自环。</para>
    /// <para>P4：一次 drain 只产一条 <c>EventBridge_writeback.result</c>（无事可写时不出声）；
    /// 分片/长跑/中止另立 msgId，正常单笔写回不新增噪声。P5：连续失败达阈值即停止本次 drain 并进入目标级退避。</para></summary>
    private async Task DrainHostWriteAsync(
        string hostControlName, HtmlWriteBackMode writeMode, Action<string>? contentSink,
        string firstHtml, UiWriteSource firstSource, CancellationToken ct)
    {
        var html = firstHtml;
        var source = firstSource;
        var drained = false;
        HostWriteOutcome? lastWritten = null;

        var drainStartMs = Environment.TickCount64;
        var lastHeartbeatMs = drainStartMs;
        var requestsAtStart = RequestCount(hostControlName);
        var totalItems = 0;
        var maxContentLength = html.Length;
        string? previousContentKey = null;
        var repeatStreak = 0;

        // 解耦点（根因：一次值写入把整条写回链压进同一次 UI 封送同步执行）：
        // 先让出当前回合再落地整页写回——调用方的封送到此为止，写回按自己的节奏在后续回合推进。
        await Task.Yield();

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                // 熔断只在 drain 内检查：长跑 drain 期间入口不会被再调用，闸门必须落在循环里。
                if (TryGetBackoffRemainingMs(hostControlName, out var backoffRemaining))
                {
                    var counters = _writeQueue.TakeCounters(hostControlName);
                    var dropped = _writeQueue.ForceExit(hostControlName);
                    drained = true;
                    Report("EventBridge_writeback.degraded",
                        $"写回 {hostControlName} drain 中止（连续失败达阈值，退避剩余 {backoffRemaining}ms）：" +
                        $"merged={counters.Coalesced}, dropped={counters.Dropped}" +
                        (dropped is not null ? $", droppedPreview={dropped}" : string.Empty));
                    break;
                }

                var sliceStartMs = Environment.TickCount64;
                var sliceItems = 0;
                while (true)
                {
                    var outcome = await WriteHostContentCoreAsync(hostControlName, writeMode, contentSink, html, source, ct).ConfigureAwait(false);
                    totalItems++;
                    sliceItems++;
                    if (html.Length > maxContentLength) maxContentLength = html.Length;
                    if (outcome.Written) lastWritten = outcome;

                    // 重入自环证据：同一内容键在同一 drain 内连续出现 ⇒ 写出去的产物又把写请求打了回来。
                    if (outcome.ContentKey is { } contentKey)
                    {
                        repeatStreak = string.Equals(previousContentKey, contentKey, StringComparison.Ordinal)
                            ? repeatStreak + 1
                            : 0;
                        previousContentKey = contentKey;
                    }

                    UpdateWriteHealth(hostControlName, outcome);
                    if (!_writeQueue.TryDequeue(hostControlName, out var next, out var nextSource))
                    {
                        drained = true;
                        break;
                    }
                    html = next;
                    source = nextSource;

                    if (sliceItems >= _options.MaxWritesPerDrainSlice
                        || Environment.TickCount64 - sliceStartMs >= _options.DrainSliceBudgetMs)
                        break;
                }

                if (drained) break;

                // 分片继续 = 本次 drain 未结束：逐片留可判事实（请求率 / 片耗时 / 同内容重写连击）。
                var nowMs = Environment.TickCount64;
                var requests = RequestCount(hostControlName);
                Report("EventBridge_writeback.drain_slice",
                    $"写回 {hostControlName} 分片: items={sliceItems}, total={totalItems}, " +
                    $"sliceMs={nowMs - sliceStartMs}, totalMs={nowMs - drainStartMs}, " +
                    $"requests={requests}, reqDelta={requests - requestsAtStart}, " +
                    $"nextLen={html.Length}, maxLen={maxContentLength}, repeatStreak={repeatStreak}, source={source}");

                if (nowMs - lastHeartbeatMs >= _options.DrainHeartbeatMs)
                {
                    lastHeartbeatMs = nowMs;
                    var elapsedMs = nowMs - drainStartMs;
                    var itemsPerSec = elapsedMs > 0 ? totalItems * 1000.0 / elapsedMs : 0;
                    // kind 是判据而非描述：单笔巨量 = 一个内容撑满整个 drain；重入自环 = 多笔反复回灌。
                    Report("EventBridge_writeback.drain_long",
                        $"写回 {hostControlName} drain 长跑: kind={(totalItems <= 1 ? "single-large" : "reentrant-loop")}, " +
                        $"items={totalItems}, elapsedMs={elapsedMs}, itemsPerSec={itemsPerSec:F1}, " +
                        $"requests={requests}, reqDelta={requests - requestsAtStart}, " +
                        $"maxLen={maxContentLength}, repeatStreak={repeatStreak}");
                }

                // 硬上限：把「自环挂死」转成可见失败（待写内容不静默丢：ForceExit 留预览，交下一笔写回重启）。
                if (totalItems >= _options.MaxWritesPerDrain || nowMs - drainStartMs >= _options.MaxDrainDurationMs)
                {
                    var counters = _writeQueue.TakeCounters(hostControlName);
                    var dropped = _writeQueue.ForceExit(hostControlName);
                    drained = true;
                    Report("EventBridge_writeback.drain_aborted",
                        $"写回 {hostControlName} drain 中止（达上限 items={totalItems}, elapsedMs={nowMs - drainStartMs}, " +
                        $"repeatStreak={repeatStreak}, merged={counters.Coalesced}, dropped={counters.Dropped}" +
                        (dropped is not null ? $", droppedPreview={dropped}" : string.Empty) +
                        "）：交下一笔写回重启");
                    break;
                }

                // 片间让出 UI 回合：drain 长跑期间消息循环必须能处理输入/重绘（不得压成纯 CPU 占用）。
                await Task.Yield();
            }
        }
        finally
        {
            // 正常 drain 已由 TryDequeue 释放；异常/取消路径兜底释放，且**不静默丢**待写内容。
            if (!drained)
            {
                var counters = _writeQueue.TakeCounters(hostControlName);
                var droppedPreview = _writeQueue.ForceExit(hostControlName);
                if (counters.Dropped > 0 || droppedPreview is not null)
                    Report("EventBridge_writeback.exception_exit",
                        $"写回 {hostControlName} 异常退出丢弃待写（replaced={counters.Dropped}, preview={droppedPreview ?? counters.DroppedPreview ?? "-"}）");
            }
        }

        if (lastWritten is { } written)
        {
            var counters = _writeQueue.TakeCounters(hostControlName);
            Report("EventBridge_writeback.result", FormatResultLine(hostControlName, written, counters.Coalesced, counters.Dropped));
        }
    }

    /// <summary>单条结果行（P4 唯一形状）：结局 + 来源 + 合并/丢弃 + 窗口 + 失败归因。</summary>
    private static string FormatResultLine(string hostControlName, in HostWriteOutcome outcome, long merged, long dropped)
    {
        var line = $"写回 {hostControlName}: result={outcome.Result}, merged={merged}, dropped={dropped}";
        if (outcome.Ack is not null) line += $", ack={outcome.Ack}";
        if (outcome.Window is not null) line += $", window={outcome.Window.Value.TotalMilliseconds:F0}ms";
        if (outcome.FailureType is not null) line += $", failureType={outcome.FailureType}";
        if (outcome.FailureMessage is not null) line += $", failureMessage={TextUtil.Truncate(outcome.FailureMessage)}";
        return line;
    }

    /// <summary>
    /// P5 失败熔断（机制在 Frame，阈值在 <see cref="UiWriteRuntimeOptions"/>）：
    /// 连续 Failed 达阈值 ⇒ 该目标降级退避，并把裁决交 <see cref="JudgmentHub"/>（账本/ halt 由 IJudgmentSink 映射）。
    /// </summary>
    private void UpdateWriteHealth(string hostControlName, in HostWriteOutcome outcome)
    {
        if (outcome.Result != nameof(HtmlWriteBackStatus.Failed))
        {
            if (outcome.Result == nameof(HtmlWriteBackStatus.Committed))
                _consecutiveWriteFailures.TryRemove(hostControlName, out _);
            return;
        }

        var failures = _consecutiveWriteFailures.AddOrUpdate(hostControlName, 1, static (_, current) => current + 1);
        if (failures < _options.ConsecutiveFailureLimit) return;

        // 进入降级：计数归零，下一次「满 N 次」即下一个降级周期（每个周期只判一次，不逐次刷裁决）。
        _consecutiveWriteFailures[hostControlName] = 0;
        _writeBackoffUntilMs[hostControlName] = Environment.TickCount64 + _options.FailureBackoffMs;

        JudgmentHub.Publish(JudgmentFact.Fail(
            "writeback",
            hostControlName,
            "writeback-target-degraded",
            $"连续 {failures} 次写回失败（failureType={outcome.FailureType ?? "-"}），目标降级退避 {_options.FailureBackoffMs}ms",
            JudgmentCounts.Of(("consecutiveFailures", failures), ("backoffMs", _options.FailureBackoffMs))));
    }

    /// <summary>是否处于目标级退避窗口（到点即清除并视为可写）。</summary>
    private bool TryGetBackoffRemainingMs(string hostControlName, out long remainingMs)
    {
        remainingMs = 0;
        if (!_writeBackoffUntilMs.TryGetValue(hostControlName, out var until)) return false;
        remainingMs = until - Environment.TickCount64;
        if (remainingMs > 0) return true;
        _writeBackoffUntilMs.TryRemove(hostControlName, out _);
        return false;
    }

    /// <summary>写回核心（单点执行，仅经 drain 串行调用）：去重 → 补丁/收敛写/纯渲染 → 记录去重。
    /// <para>不出结果行：结局由 drain 统一落 <c>EventBridge_writeback.result</c>（一次写回一条）。</para></summary>
    private async Task<HostWriteOutcome> WriteHostContentCoreAsync(
        string hostControlName, HtmlWriteBackMode writeMode, Action<string>? contentSink,
        string html, UiWriteSource source, CancellationToken ct)
    {
        // F3 不变量断言（非抛出）：核心只应由 drain 在其控件在飞时调用——单飞即守卫。
        if (!_writeQueue.IsInFlight(hostControlName))
            Report("EventBridge_invariant", $"写回核心被直接调用（inFlight=false, site={hostControlName}）：单飞不变量被破坏");
        // L2 类型化：空结果 = 无内容写回（drain 已短路，此处兜底）。
        if (string.IsNullOrEmpty(html))
            return new HostWriteOutcome("Skipped", false);
        var slotKey = HostSlot(hostControlName);
        var dedupKey = _fingerprint(html);
        if (!_ledger.TryAdmit(slotKey, dedupKey, out var version))
        {
            // 仲裁跳过不是「一次写回」：独立 msgId，不与结果行混装。
            Report("EventBridge_writeback.admitted_skip", $"写回 {hostControlName} 跳过（仲裁：未变/过期；mode={writeMode}）");
            return new HostWriteOutcome("Skipped", false, ContentKey: dedupKey);
        }
        contentSink?.Invoke(html);
        if (writeMode == HtmlWriteBackMode.Patch && _navigatedHosts.ContainsKey(hostControlName))
        {
            var status = await ExecuteDomTypedAsync(DomOps.Reconcile, null, html, ct).ConfigureAwait(false);
            if (status == DomOpStatus.Ok)
            {
                _ledger.Commit(slotKey, version, dedupKey);
                return new HostWriteOutcome("PatchApplied", true, ContentKey: dedupKey);
            }
            _ledger.MarkFailure(slotKey, dedupKey);
            // 断整页回退链：**已挂载**宿主补丁未生效 ⇒ 不整页重载（避免 document 重建丢展开/滚动/焦点），
            // 仅记诊断并保留现有 DOM；下一拍重试（reconcile 自愈会在后续调用补注入）。整页仅用于首挂载。
            return new HostWriteOutcome("PatchNotApplied", true, FailureType: status.ToString(), ContentKey: dedupKey);
        }
        if (_writePump is not null)
        {
            var result = await _writePump(html, source, ct).ConfigureAwait(false);
            // D5：仅 Committed 记成功参与去重——Degraded（未收敛）不得被"确认"，否则下次同内容被误跳过。
            if (result.Status == HtmlWriteBackStatus.Committed) _ledger.Commit(slotKey, version, dedupKey);
            else _ledger.MarkFailure(slotKey, dedupKey);
            if (result.Status != HtmlWriteBackStatus.Failed)
                _navigatedHosts.TryAdd(hostControlName, 0);
            return result.Status switch
            {
                HtmlWriteBackStatus.Committed => new HostWriteOutcome("Committed", true, result.Window, result.Detail, ContentKey: dedupKey),
                HtmlWriteBackStatus.Degraded => new HostWriteOutcome("Degraded", true, result.Window, result.Detail, ContentKey: dedupKey),
                _ => new HostWriteOutcome("Failed", true, result.Window, result.Detail, result.FailureType, result.FailureMessage, dedupKey),
            };
        }

        await _channel.RenderHtmlAsync(html, ct).ConfigureAwait(false);
        _ledger.Commit(slotKey, version, dedupKey);
        _navigatedHosts.TryAdd(hostControlName, 0);
        return new HostWriteOutcome("Rendered", true, ContentKey: dedupKey);
    }

    /// <summary>执行受控 DOM 指令并回串为类型化状态（单点：消除 <c>UnwrapString + Parse</c> 组合的多处重复）。</summary>
    private async Task<DomOpStatus> ExecuteDomTypedAsync(string op, string? name, string? value, CancellationToken ct)
        => DomOps.Parse(HtmlElementNode.UnwrapString(
            await _channel.ExecuteAsync(op, name, value, ct).ConfigureAwait(false)));

    /// <summary>按区域写回（I5 区域化写回，P2）：patch 具名区域容器（不重载文档）。
    /// 返回 true = 已落地成功；false = 未命中/未生效/内容未变（未触 DOM，调用方不得据此推断"内容已更新"）。</summary>
    public async Task<bool> WriteRegionAsync(string regionName, string html, CancellationToken ct = default)
    {
        var (status, admitted) = await WriteRegionCoreStatusAsync(regionName, html, ct).ConfigureAwait(false);
        return admitted && status == DomOpStatus.Ok;
    }


    /// <summary>写回方式解析（声明驱动，单一真源）：宿主控件声明 <c>writeback="patch"</c> → 内容补丁；缺省 navigate（整页重载，零回归）。
    /// 域隔离同事件桥：先裸名、再 host: 域键。</summary>
    private HtmlWriteBackMode ResolveWriteBackMode(string hostControlName)
    {
        if (HtmlDeclarationParser.TryResolveControl(_controlsByName, hostControlName,
                HtmlDeclarationParser.ControlDomain.Host, out var cfg))
        {
            if (string.Equals(cfg!.Writeback?.Trim(), PatchWritebackValue, StringComparison.OrdinalIgnoreCase))
                return HtmlWriteBackMode.Patch;
        }
        return HtmlWriteBackMode.Navigate;
    }

    private static bool HasMessageEvent(ControlConfig control)
    {
        if (control.Events?.EventsDictionary is not { Count: > 0 })
            return false;
        foreach (var key in control.Events.EventsDictionary.Keys)
            if (string.Equals(key, "message", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private sealed class Subscription : IDisposable
    {
        private readonly IHtmlChannel _channel;
        private readonly EventHandler<HtmlMessageReceivedEventArgs> _handler;

        public Subscription(IHtmlChannel channel, EventHandler<HtmlMessageReceivedEventArgs> handler)
        {
            _channel = channel;
            _handler = handler;
        }

        public void Dispose() => _channel.MessageReceived -= _handler;
    }
}

