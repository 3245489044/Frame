#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FrameworkAbstractions.ComponentRegistry;
using Modules.Threading;
using Plate.HtmlViewer;
using TConfig;
using UiBackend.Abstractions;
using UiBackend.Html;

namespace FrontEndDriven.HtmlHosting;

/// <summary>
/// HTML 宿主装配协调器（通用件，唯一实现）—— 把「身份化幂等判据 / 陈旧运行时解装配 / 完整装配过程 /
/// 回流探针自愈 / 失败可见化去重 / 附加宿主接线」从桥函数库中分离：桥函数库、宿主启动流程、自动化入口
/// 复用同一份装配时序，不再各自复制（复制即两套装配语义，控件实例更换后必现「执行器留在旧实例」）。
/// </summary>
public sealed class HtmlAttachmentCoordinator
{
    private readonly IHtmlBackendAttachment _backend;
    private readonly HtmlUiHostSlot _host;
    private readonly string _hostControl;
    private readonly string _pageName;
    private readonly HtmlHostingLabels _labels;
    private readonly Func<ITrConfigRegistry?> _registryProvider;
    private readonly HtmlInteractionRoutePolicy _interactionPolicy;

    /// <summary>最近一次装配失败签名（同因重复失败不重复发诊断，避免逐轮轮询刷屏）。</summary>
    private string? _lastAttachFailure;

    /// <summary>最近一次装配降级签名（降级不是失败：页面可用、交互缺口；同样去重防刷屏）。</summary>
    private string? _lastAttachDegraded;

    /// <summary>
    /// 单飞闸：并发 / 重入装配**只跑一次**，其余调用共享同一份结论。
    /// <para>病灶：initCommands 自愈装配与宿主 OnLoad 装配同时命中时，两次完整装配会各自
    /// <c>AttachHostMessage</c> 订阅一次 ⇒ 同一条消息被处理两遍（双触发）、探针耗时翻倍。
    /// 锁只保护「取/建任务」与少量集合，不覆盖装配过程本身。</para>
    /// </summary>
    private readonly object _attachGate = new();
    private Task<HtmlAttachReport>? _inflightAttach;

    /// <summary>已接线附加宿主控件（幂等登记：重复接线 = 双订阅消息桥）。随解装配一起清空。</summary>
    private readonly HashSet<string> _extraHosts = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="backend">宿主装配态只读端口（实时读取）。</param>
    /// <param name="host">目标宿主槽实例（装配写回点）。</param>
    /// <param name="hostControl">承载页面内部声明的宿主控件名。</param>
    /// <param name="pageName">页面内部声明名（htmlPage.name）。</param>
    /// <param name="labels">诊断文案标签（缺省通用中性文案）。</param>
    /// <param name="registryProvider">函数注册库提供者（装配期解析；null ⇒ 视为未装配）。</param>
    /// <param name="interactionPolicy">交互端口/路由策略（缺省组合根 + 环境变量策略）。</param>
    public HtmlAttachmentCoordinator(
        IHtmlBackendAttachment backend,
        HtmlUiHostSlot host,
        string hostControl,
        string pageName,
        HtmlHostingLabels? labels = null,
        Func<ITrConfigRegistry?>? registryProvider = null,
        HtmlInteractionRoutePolicy? interactionPolicy = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _hostControl = hostControl ?? throw new ArgumentNullException(nameof(hostControl));
        _pageName = pageName ?? throw new ArgumentNullException(nameof(pageName));
        _labels = labels ?? new HtmlHostingLabels();
        _registryProvider = registryProvider ?? (static () => null);
        _interactionPolicy = interactionPolicy ?? HtmlInteractionRoutePolicy.Default;
    }

    /// <summary>最近一次装配失败签名（诊断/测试可读）。</summary>
    public string? LastAttachFailure => _lastAttachFailure;

    /// <summary>
    /// 装配身份判据（结构事实）：已装配 ∧ 运行时绑定的通道 == 当前解析到的控件实例。
    /// 载体 = 实例引用（<see cref="HtmlBackendRuntime.Channel"/> ↔ <see cref="IHtmlBackendAttachment.HtmlViewerResolver"/>），
    /// 不是「HasHtmlUi 布尔」——后者无法区分「同一控件」与「控件已重建」。
    /// </summary>
    public bool IsAttachedToCurrentViewer()
    {
        if (!_backend.HasHtmlUi) return false;
        var runtime = _backend.HtmlUi;
        if (runtime is null) return false;
        var current = _backend.HtmlViewerResolver?.Invoke(_hostControl);
        if (current is null || !ReferenceEquals(runtime.Channel, current)) return false;
        // 装配完整性：runtime 已挂但消息桥/计划执行器未挂到当前控件 = 部分装配（装配中途失败），
        // 必须视为「未装配」触发重挂，否则会被幂等判据永久跳过（表现为交互写回计划无法落地）。
        return current.RenderPlanExecutor is not null;
    }

    /// <summary>
    /// 解装配陈旧运行时（控件实例已变更）：先清槽位、再释放旧订阅，防孤儿 handler 与新运行时双触发；
    /// 随后由调用方重新 Attach（新实例重新获得 HostContentWriter / RenderPlanExecutor）。
    /// </summary>
    public void DetachStaleRuntime()
    {
        var previous = _backend.HtmlUi;
        if (previous is null) return;
        _host.DetachHtmlUi();
        previous.Dispose();
        // 新 runtime 无任何附加宿主接线 ⇒ 登记表必须一起清空，否则重挂后被幂等闸跳过（数据库页消息桥静默失效）。
        lock (_attachGate) _extraHosts.Clear();
        _backend.DiagnosticsSink?.Invoke("HtmlChannel_attach",
            "HTML 后端绑定控件实例已变更（配置重载/作用域重建）→ 解装配旧运行时并重新装配（消除『已装配但执行器在旧实例』的落地断链）。");
    }

    /// <summary>装配失败统一出口：诊断可见（宿主控件名/注册库/配置路径错配不再静默）。
    /// <para>同因失败只发一次（如面板尚未 sideload 时的逐轮轮询）：重复同签名失败静默，避免刷屏；
    /// 原因变化或装配成功后重置。</para></summary>
    public string ReportFailure(string message) => ReportFailureReport(message).Text;

    private HtmlAttachReport ReportFailureReport(string message, string? cause = null)
    {
        if (!string.Equals(_lastAttachFailure, message, StringComparison.Ordinal))
        {
            _lastAttachFailure = message;
            _backend.DiagnosticsSink?.Invoke("HtmlChannel_attach_failed", message);
            Diagnostics.FrontEndDrivenLog.Log("HtmlChannel_attach_failed", new { error = cause ?? message });
        }

        return HtmlAttachReport.Failed(message, cause);
    }

    /// <summary>装配降级统一出口（页面可用但交互缺口）：诊断可见 + 去重，不产生 <see cref="HtmlAttachReport.IsFailure"/>。</summary>
    private void ReportDegraded(string message, string? cause = null)
    {
        if (string.Equals(_lastAttachDegraded, message, StringComparison.Ordinal)) return;
        _lastAttachDegraded = message;
        _lastAttachFailure = null;
        _backend.DiagnosticsSink?.Invoke("HtmlChannel_attach_degraded", message);
        Diagnostics.FrontEndDrivenLog.Log("HtmlChannel_attach_degraded", new { error = cause ?? message });
    }

    /// <summary>
    /// 装配 HTML 后端运行时（DOM 桥 + 页面声明 + 模板 + 主题 + 消息桥订阅 + 回流探针）：页面 sideload 后调用。
    /// 取控件经 <see cref="IHtmlBackendAttachment.HtmlViewerResolver"/>，注册库取提供者，配置路径取
    /// <see cref="IHtmlBackendAttachment.ConfigPath"/> —— 消除「完整装配生产无调用点」缺口。
    /// </summary>
    public async Task<string> AttachAsync() => (await AttachReportAsync().ConfigureAwait(false)).Text;

    /// <summary>
    /// 装配的**可判别结果**（单飞入口）：并发/重入调用共享同一次装配，不再各装一遍。
    /// <para><b>取消语义</b>：装配过程自身有界（句柄强制 ≤ <see cref="UiTimeouts.HandleCreate"/>、
    /// 回流探针 ≤ 3×<see cref="UiTimeouts.LoopbackProbe"/>），且结论被多个调用方共享，
    /// 因此**不让某个调用方的令牌中途拆掉共享装配**；<paramref name="ct"/> 只约束该调用方的等待
    /// （取消即抛 <see cref="OperationCanceledException"/>，装配仍在后台跑完并让后来者命中幂等闸）。</para>
    /// </summary>
    public Task<HtmlAttachReport> AttachReportAsync(CancellationToken ct = default)
    {
        Task<HtmlAttachReport> flight;
        lock (_attachGate)
        {
            // 已完成的旧任务不再复用：装配身份可能已被控件重建改掉，必须重新判据。
            flight = _inflightAttach is { IsCompleted: false } pending
                ? pending
                : (_inflightAttach = AttachCoreAsync());
        }

        return ct.CanBeCanceled ? flight.WaitAsync(ct) : flight;
    }

    /// <summary>装配唯一执行体（只由 <see cref="AttachReportAsync"/> 在单飞闸内调用）。</summary>
    private async Task<HtmlAttachReport> AttachCoreAsync()
    {
        // B1 幂等装配（**身份化**）：仅当「已装配 ∧ 运行时绑定的通道仍是当前解析到的控件实例」才跳过重复装配。
        // 只看 HasHtmlUi 会把「控件已被配置重载/作用域重建换掉」误判为「已装配」——旧运行时把
        // HostContentWriter / RenderPlanExecutor 写在旧实例上，新实例无执行器 ⇒ ECS 计划产物无法落地（面板空）。
        if (IsAttachedToCurrentViewer())
        {
            _lastAttachFailure = null;
            return HtmlAttachReport.AlreadyAttached(
                $"（HTML 后端已装配且绑定当前控件，幂等跳过重复装配；hostControl={_hostControl}）");
        }
        DetachStaleRuntime();
        HtmlViewer? viewer = null;
        try
        {
            // 两种情况语义完全不同：解析器未注入 = 真装配缺失；解析器返回 null = 控件尚未创建（时序状态）。
            var resolver = _backend.HtmlViewerResolver;
            if (resolver is null)
                return ReportFailureReport(_labels.ViewerUnresolved);
            viewer = resolver(_hostControl);
            if (viewer is null)
                return ReportFailureReport(_labels.HostControlNotFound(_hostControl));
            // 已释放控件永远不会再创建句柄：继续进入封送只会在等待上限处超时（现场：10s 后 handleCreated=False）。
            if (viewer.IsDisposed)
                return ReportFailureReport(
                    $"{_labels.HostControlNotFound(_hostControl)}（宿主控件已释放，句柄不会再创建；{DescribeViewer(viewer)}）");
            // 句柄就绪强制（治「handleCreated=False 空等 10s」）：装配等待只订阅 HandleCreated，
            // 而不可见页签/未显示 Form 上的控件句柄**永不自动创建** ⇒ 必须先在控件所属 UI 线程强制创建。
            // 失败即带结构原因立即失败（父链为空 / Form 已释放 / UI 线程未接管），不再把 10s 空等当结论。
            if (!viewer.IsHandleCreated)
            {
                var ensure = await TryEnsureHandleAsync(viewer).ConfigureAwait(false);
                if (!ensure.Ok)
                    return ReportFailureReport(
                        $"{_labels.HostControlNotFound(_hostControl)}（宿主控件句柄无法创建：{ensure.Reason}；{DescribeViewer(viewer)}）");
            }

            var registry = _registryProvider();
            if (registry is null)
                return ReportFailureReport(_labels.RegistryNotAttached);
            var configPath = _backend.ConfigPath;
            if (string.IsNullOrWhiteSpace(configPath) || !System.IO.File.Exists(configPath))
                return ReportFailureReport(_labels.ConfigPathNotReady(configPath));
            var uiConfig = HtmlBridgeAssembly.Load(configPath);
            if (uiConfig is null)
                return ReportFailureReport($"（配置加载失败）configPath={configPath}");
            var report = HtmlBridgeAssembly.Attach(viewer, uiConfig, registry, _host, _hostControl, _pageName,
                _interactionPolicy.ResolvePort(), _interactionPolicy.ResolveRoute());
            var runtime = _backend.HtmlUi;

            // 声明驱动：按宿主控件声明 events.message + bindings 自动绑定 MessageReceived。
            // 函数名 / 参数映射(sourceType=eventPayload) / output 写回(双通道: 宿主→SetHtmlAsync) 全部来自配置声明，
            // 不在 C# 硬编码函数名 / 手动订阅（消除「手动点击 data-cmd 无效」断链与声明架空）。
            if (runtime is not null)
            {
                var attachError = runtime.AttachHostMessage(viewer, _hostControl, _backend.HtmlContentSink);
                if (attachError is not null)
                    report.AddProblem(attachError);
            }

            // P0 回流探针：真实 WebView2 下确认「DOM postMessage → C# 消息桥入口」闭环（不依赖可选 sink）。
            // 自愈重试（最多 3 次，短暂间隔）：装配时序/导航竞态会让首次探针在 WebView2 初始化/导航未稳时瞬时失败，
            // 而失败若被当作「非必需」忽略，正是「桥就绪=True 但消息桥从未生效 → 点击静默无效」的掩盖根因。
            // 故此处 ① 重试自愈；② 仍失败即计入 Problems → 就绪契约强制「装配不完整」（不再返回「已装配」掩盖回流断裂）。
            if (runtime is not null && report.MessageSubscribed && report.HostWriterRegistered)
            {
                const int ProbeAttempts = 3;
                report.TransportLoopbackOk = false;
                for (var attempt = 1; attempt <= ProbeAttempts && !report.TransportLoopbackOk; attempt++)
                {
                    report.TransportLoopbackOk = await runtime.Channel.LoopbackProbeAsync(CancellationToken.None).ConfigureAwait(false);
                    if (!report.TransportLoopbackOk && attempt < ProbeAttempts)
                        await Task.Delay(200).ConfigureAwait(false);
                }
                _backend.DiagnosticsSink?.Invoke("HtmlChannel_loopback",
                    report.TransportLoopbackOk
                        ? "回流链路自检通过（postMessage → C# 消息桥入口闭环）"
                        : $"回流链路自检失败（postMessage 未达 C# 消息桥；疑似未订阅/实例错配/传输断裂；重试 {ProbeAttempts} 次均失败）");
                if (!report.TransportLoopbackOk)
                    report.AddProblem("回流链路自检失败（DOM postMessage 未达 C# 消息桥入口；回流断裂，交互将静默无效）");
            }

            // INV-4 失败域隔离：传输面不可用 ⇒ 页面整体不可用（Failed）；传输可用但绑定缺口 ⇒ 页面可用但交互降级（Degraded），
            // 不得把「一处绑定声明缺口」放大成「整个 HTML 运行时装配失败」（原实现 !IsFullyReady 一律 Failed）。
            if (!report.TransportReady)
            {
                var transportProblems = report.Problems.Count > 0
                    ? string.Join("; ", report.Problems)
                    : report.Summary();
                return ReportFailureReport($"HTML 传输面未就绪（页面不可用）: {transportProblems}", report.Summary());
            }

            if (!report.IsFullyReady)
            {
                var problems = report.Problems.Count > 0
                    ? string.Join("; ", report.Problems)
                    : report.Summary();
                var text = $"HTML 装配降级（页面可渲染，交互缺口）: {problems}";
                ReportDegraded(text, report.Summary());
                return HtmlAttachReport.Degraded(text, problems);
            }

            _lastAttachFailure = null;
            _lastAttachDegraded = null;
            return HtmlAttachReport.Attached(_labels.AttachedSummary(
                report.Summary(),
                _backend.Templates is not null,
                _backend.PageDeclaration is not null));
        }
        catch (Exception ex)
        {
            // 装配异常必须成为一等可观测状态：异常类型 + 消息都进诊断通道，并由返回值携带，
            // 调用方据此拒绝在旧 runtime 上继续分发（旧实现只返回文本，调用方丢弃后即静默）。
            var cause = $"{ex.GetType().FullName}: {ex.Message}；{DescribeViewer(viewer)}";
            return ReportFailureReport($"HTML 装配失败[{ex.GetType().Name}]: {ex.Message}", cause);
        }
    }

    /// <summary>
    /// 自愈装配：未装配 HTML 后端时执行一次完整装配（DOM 桥 + 消息桥订阅 + 回流探针）；已装配直接返回。
    /// 生产宿主 OnLoad 中 resolver/控件晚于 sideload 就绪，此处由「页面首次渲染 / 消息桥消费前」触发，
    /// 保证消息桥在任何交互前已订阅（消除生产无调用点缺口）。
    /// <para>返回装配结论文本（成功摘要或失败原因）：失败不得静默——否则「宿主控件名写错」会表现为
    /// 点击无效/整页重建而无任何日志证据（NoSilentOutlet）。</para>
    /// </summary>
    public async Task<string> EnsureAttachedAsync(CancellationToken ct = default)
        => (await EnsureAttachedReportAsync(ct).ConfigureAwait(false)).Text;

    /// <summary>宿主控件现场（装配失败时进入 Cause，回答「句柄为什么不会创建」）。</summary>
    private static string DescribeViewer(HtmlViewer? viewer)
    {
        if (viewer is null)
            return "viewer=absent";

        return $"viewer={viewer.Name}#{viewer.InstanceId} disposed={viewer.IsDisposed}"
             + $" handleCreated={viewer.IsHandleCreated}"
             + $" parent={viewer.Parent?.Name ?? "<null>"}"
             + $" form={viewer.FindForm()?.Name ?? "<null>"}";
    }

    /// <summary>
    /// 在控件所属 UI 线程强制创建句柄（不可见页签同样生效）。
    /// <para>判据载体 = <see cref="HtmlViewer.IsHandleCreated"/>：`Control.Handle` 取值会强制 `CreateHandle()`
    /// （`CreateControl()` 对**不可见**控件不生效，故不能作为本处的实现）。</para>
    /// <para>有界等待（<see cref="UiTimeouts.HandleCreate"/>）：UI 线程被长任务占用时以结构原因失败，
    /// 不把封送等待上限（10s）当结论。等待经 <c>Control.InvokeAsync</c> 完成，
    /// **不再 `Thread.Sleep(20)` 轮询**——轮询既占线程又让「UI 泵被占用」与「句柄不该创建」混成同一个超时。</para>
    /// </summary>
    private static async Task<(bool Ok, string Reason)> TryEnsureHandleAsync(HtmlViewer viewer)
    {
        if (viewer.IsHandleCreated) return (true, string.Empty);
        if (viewer.IsDisposed) return (false, "控件已释放");

        var form = viewer.FindForm();
        if (form is null) return (false, "父链为空（控件未挂到 Form）⇒ 句柄不会被创建");
        if (form.IsDisposed) return (false, "宿主 Form 已释放");

        void Force()
        {
            if (viewer.IsDisposed || viewer.IsHandleCreated) return;
            _ = viewer.Handle;
        }

        try
        {
            if (form.InvokeRequired)
            {
                // .NET 9+：封送到 UI 线程并异步等待其完成；超时由本处有界窗口裁决。
                await form.InvokeAsync(Force).WaitAsync(UiTimeouts.HandleCreate).ConfigureAwait(false);
            }
            else
            {
                Force();
            }
        }
        catch (TimeoutException)
        {
            return (false, $"UI 线程封送超过 {UiTimeouts.HandleCreate.TotalMilliseconds:F0}ms（UI 泵被长任务占用）");
        }
        catch (Exception ex)
        {
            return (false, $"UI 线程强制创建句柄失败：{ex.GetType().Name}: {ex.Message}");
        }

        if (viewer.IsHandleCreated) return (true, string.Empty);
        return (false, "UI 线程强制创建后句柄仍不存在（控件未挂到可创建父链）");
    }

    /// <summary>自愈装配的可判别结果（同 <see cref="AttachReportAsync"/>：失败必须被调用方显式处理）。
    /// <paramref name="ct"/> 只约束**本次调用方的等待**（装配自身有界且结论共享，不因单个等待方取消而拆掉装配）。</summary>
    public async Task<HtmlAttachReport> EnsureAttachedReportAsync(CancellationToken ct = default)
    {
        // 身份化判据（A）：控件实例被配置重载/作用域重建换掉后，旧运行时的执行器留在旧实例 ⇒ 必须重挂。
        if (IsAttachedToCurrentViewer())
        {
            _lastAttachFailure = null;
            return HtmlAttachReport.AlreadyAttached(
                $"（HTML 后端已装配且绑定当前控件，hostControl={_hostControl}）");
        }

        return await AttachReportAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// **附加宿主控件接线**（数据库页 R2）：把额外 htmlviewer 控件登记到**同一** runtime 的消息桥
    /// （hostWriter + <c>events.message</c> 订阅），**不重建 runtime**。
    /// 返回 <c>null</c>=成功；非空字符串=失败原因（可见化，不抛）。
    /// </summary>
    /// <param name="extraHostControl">附加宿主控件名（须为声明内 htmlviewer 控件且声明 events.message）。</param>
    public string? AttachExtraHost(string extraHostControl)
    {
        if (string.IsNullOrWhiteSpace(extraHostControl)) return "extraHostControl 为空";
        if (!IsAttachedToCurrentViewer())
            return $"HTML 后端未绑定当前控件（{_hostControl}）⇒ 须先重新装配";
        var runtime = _backend.HtmlUi;
        if (runtime is null) return _labels.NotAttached;
        var viewer = _backend.HtmlViewerResolver?.Invoke(extraHostControl);
        if (viewer is null) return $"未找到宿主控件 {extraHostControl}（未 sideload 或 resolver 未注入）";

        // 幂等登记：同一控件重复接线会二次订阅 events.message（一条消息处理两遍）。
        lock (_attachGate)
        {
            if (!_extraHosts.Add(extraHostControl)) return null;
        }

        var error = runtime.AttachHostMessage(viewer, extraHostControl, _backend.HtmlContentSink);
        if (error is not null)
        {
            // 接线失败必须撤销登记，否则下一次重试会被幂等闸当成「已接线」而静默跳过。
            lock (_attachGate) _extraHosts.Remove(extraHostControl);
        }

        return error;
    }

}

/// <summary>HTML 装配结论的四态（成功 / 幂等跳过 / 降级 / 失败）。</summary>
public enum HtmlAttachStatus
{
    Attached,
    AlreadyAttached,
    Degraded,
    Failed,
}

/// <summary>
/// HTML 装配结论——失败是一等状态而非「一段可丢弃的文本」。
/// <para>引用类型（而非 struct）刻意让 <c>null</c> 成为唯一非法表示：不存在「默认值恰好是失败/成功」的歧义；
/// 调用方必须读取 <see cref="IsFailure"/> 才能继续在 runtime 上分发。</para>
/// </summary>
public sealed record HtmlAttachReport
{
    private HtmlAttachReport(HtmlAttachStatus status, string text, string? cause)
    {
        Status = status;
        Text = text;
        Cause = cause;
    }

    public HtmlAttachStatus Status { get; }

    /// <summary>面向调用方/用户的结论文本（成功摘要或失败原因）。</summary>
    public string Text { get; }

    /// <summary>失败根因（异常全名 + 消息，或就绪契约未满足的明细）。</summary>
    public string? Cause { get; }

    public bool IsFailure => Status == HtmlAttachStatus.Failed;

    /// <summary>页面可渲染但交互降级（缺绑定/区域未声明等）：调用方可继续渲染，但必须可见化缺口。</summary>
    public bool IsDegraded => Status == HtmlAttachStatus.Degraded;

    public static HtmlAttachReport Attached(string text) =>
        new(HtmlAttachStatus.Attached, text, null);

    public static HtmlAttachReport AlreadyAttached(string text) =>
        new(HtmlAttachStatus.AlreadyAttached, text, null);

    public static HtmlAttachReport Degraded(string text, string? cause = null) =>
        new(HtmlAttachStatus.Degraded, text, cause);

    public static HtmlAttachReport Failed(string text, string? cause = null) =>
        new(HtmlAttachStatus.Failed, text, cause);
}
