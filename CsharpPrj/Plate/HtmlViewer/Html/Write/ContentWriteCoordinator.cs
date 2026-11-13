#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 内容写回协调器（L0 写回入口，D2 单写者）——有宿主协调器（<see cref="Writer"/>）⇒ 经协调器落页（不重载文档，保态）；
/// 无协调器 ⇒ 回退整页渲染。fire-and-forget 出口经 <see cref="AsyncObserve"/> 观察异常，不以未观察 Task 逃逸（F2）。
/// </summary>
public sealed class ContentWriteCoordinator
{
    private readonly DiagnosticPort _diagnostics = new();

    public ContentWriteCoordinator(Action<string, string>? diagnostics = null) => _diagnostics.Sink = diagnostics;

    /// <summary>宿主内容写回协调器（D2 单写者）；未装配为 null。端口携带来源与取消令牌（禁 Mount 缺省吞掉交互来源）。</summary>
    public Func<string, UiWriteSource, CancellationToken, Task>? Writer { get; set; }

    /// <summary>写回计划执行器（单写落地）；未装配为 null。</summary>
    public Func<UiWritePlan, Task>? PlanExecutor { get; set; }

    /// <summary>带结果的写回计划执行器（D6/S4：丢块与未就绪可判，不靠异常猜）；未装配为 null。</summary>
    public Func<UiWritePlan, Task<UiWriteResult>>? PlanResultExecutor { get; set; }

    /// <summary>内容写回：有协调器且内容非空 ⇒ 经协调器落页；否则经 <paramref name="renderFallback"/> 整页渲染。</summary>
    public Task WriteAsync(string? html, UiWriteSource source, CancellationToken ct, Func<string?, CancellationToken, Task> renderFallback)
        => Writer is { } writer && !string.IsNullOrEmpty(html)
            ? writer(html, source, ct)
            : renderFallback(html, ct);

    /// <summary>值契约 / 同步出口触发的写回（fire-and-forget）：失败经诊断出口上报，不以未观察 Task 异常逃逸。</summary>
    /// <para>值写入 / 整页写回解耦：本方法**只登记**——先让出调用方回合再起写回，使整页落地不再发生在
    /// 值 setter 的同一次封送里（同步内联会把整条写回链压成 UI 线程上的一次同步 CPU 调用）。
    /// 让出用 <c>Task.Yield</c> 而非线程池跳转：延续回到调用方捕获的上下文（UI 线程），保 <c>contentSink</c> 的线程亲和。</para>
    public void WriteDetached(string? html, UiWriteSource source, Func<string?, CancellationToken, Task> renderFallback)
        => AsyncObserve.Run(WriteDetachedCoreAsync(html, source, renderFallback),
            ex => _diagnostics.Report("HtmlChannel_writeback_observed_error", $"{ex.GetType().Name}: {ex.Message}"));

    private async Task WriteDetachedCoreAsync(string? html, UiWriteSource source, Func<string?, CancellationToken, Task> renderFallback)
    {
        await Task.Yield();
        await WriteAsync(html, source, default, renderFallback);
    }
}
