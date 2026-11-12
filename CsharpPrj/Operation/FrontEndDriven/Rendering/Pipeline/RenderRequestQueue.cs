
#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Common.Diagnostics;
using FrontEndDriven.Diagnostics;
using FrameworkAbstractions.Framework;
using TConfig.Abstractions;

namespace FrontEndDriven.Pipeline;

/// <summary>
/// 渲染请求类型（M3·双 Kind 收敛）：
/// <see cref="FullLoad"/> = LoadConfig + Render 完整事务（经 StateCenter.Scopes.LoadAsync，M2 事务化）；
/// <see cref="IncrementalRender"/> = 仅渲染区间（ExecuteRenderStage，快照重放）。
/// </summary>
public enum RenderRequestKind
{
    FullLoad,
    IncrementalRender
}

/// <summary>
/// 渲染请求（M3）：scope+version 去重单队列条目。
/// </summary>
public sealed record RenderRequest
{
    public required string Scope { get; init; }

    public required RenderRequestKind Kind { get; init; }

    /// <summary>FullLoad 的配置路径（IncrementalRender 为 null）。</summary>
    public string? ConfigPath { get; init; }

    public string Reason { get; init; } = "request";

    /// <summary>空 scope 显式归一标记（true = 全量；不再让空串在两义之间静默滑移）。</summary>
    public bool ScopeAll { get; init; }

    public long Version { get; init; }
}

/// <summary>
/// 渲染请求执行结果（E-08）：成功/失败不再共用裸 bool，失败必须携带原因，
/// 使 boot/端口调用方能区分「渲染失败」与「被新版本取代」，并把原因原样上抛。
/// </summary>
public readonly record struct RenderOutcome(bool Succeeded, string? Error)
{
    public static RenderOutcome Ok() => new(true, null);

    public static RenderOutcome Fail(string? error) => new(false, error);
}

/// <summary>
/// 渲染请求队列（M5·单入口 + 差异投影 → M3·异步化）：scope+version 串行单队列，UI 线程单消费者。
/// 加载/函数执行/分割条/重算统一入队（Enqueue/EnqueueFullLoad），过期请求按版本号丢弃（同 scope 只执行最新）。
/// 2026-08-06 M3 改造：同步 Drain → UI 线程异步消费（D6）——
///   - Enqueue 不再立即同步执行，返回 <see cref="Task{TResult}"/>（TCS 结果契约，boot/命令链 await 保持同步语义）；
///   - 消费经 IUIDispatcher.Post 回投 UI 线程（WinForms 控件访问安全），async Drain 循环处理执行期间新入队请求；
///   - UI 线程 await 时消息泵继续运行（await 非阻塞），绝不 GetResult（防自锁）。
/// </summary>
public sealed class RenderRequestQueue
{
    private sealed record PendingEntry(RenderRequest Request, TaskCompletionSource<RenderOutcome> Tcs);

    // scope+version 去重存储收敛到通用 VersionedKeyedQueue（latest-wins）。
    private readonly VersionedKeyedQueue<string, PendingEntry> _latest = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, string?, Task<RenderOutcome>> _fullLoadRenderer;
    private readonly Func<string, Task<object?>> _incrementalRenderer;
    private readonly Func<IUIDispatcher?> _dispatcherResolver;

    /// <param name="dispatcherResolver">UI 线程调度器解析（composition 装配期 dispatcher 未注册，延迟到消费期解析；null → 退化同步 Drain）。</param>
    /// <param name="fullLoad">FullLoad 渲染委托（scope, configPath）→ 渲染结果（StateCenter.Scopes.LoadAsync 事务；失败含原因）。</param>
    /// <param name="incremental">IncrementalRender 渲染委托（scope）→ 渲染结果（ExecuteRenderStageAsync）。
    /// 必须是异步委托：消费发生在 UI 线程，同步等待会与消息泵自锁，见 <see cref="DrainAsync"/>。</param>
    public RenderRequestQueue(
        Func<IUIDispatcher?> dispatcherResolver,
        Func<string, string?, Task<RenderOutcome>> fullLoad,
        Func<string, Task<object?>> incremental)
    {
        _dispatcherResolver = dispatcherResolver ?? throw new ArgumentNullException(nameof(dispatcherResolver));
        _fullLoadRenderer = fullLoad ?? throw new ArgumentNullException(nameof(fullLoad));
        _incrementalRenderer = incremental ?? throw new ArgumentNullException(nameof(incremental));
    }

    public int PendingScopeCount => _latest.Count;

    /// <summary>入队增量渲染请求（同 scope 旧版本自动失效），返回是否成功（可 await 保持同步语义）。</summary>
    public async Task<bool> Enqueue(string scope, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return false;

        var outcome = await EnqueueCore(new RenderRequest
        {
            Scope = scope ?? string.Empty,
            ScopeAll = string.IsNullOrWhiteSpace(scope),
            Kind = RenderRequestKind.IncrementalRender,
            Reason = reason
        }).ConfigureAwait(false);
        return outcome.Succeeded;
    }

    /// <summary>入队完整加载渲染请求（LoadConfig+Render 事务），返回渲染结果（成功 + 失败原因）。</summary>
    public Task<RenderOutcome> EnqueueFullLoad(string scope, string configPath, string reason)
    {
        if (string.IsNullOrWhiteSpace(configPath))
            return Task.FromResult(RenderOutcome.Fail("configPath 为空，无法加载渲染"));

        return EnqueueCore(new RenderRequest
        {
            Scope = scope ?? string.Empty,
            ScopeAll = string.IsNullOrWhiteSpace(scope),
            Kind = RenderRequestKind.FullLoad,
            ConfigPath = configPath,
            Reason = reason
        });
    }


    /// <summary>
    /// UI 调度器缺失导致请求被**显式拒绝**的次数（E-14）。
    /// <para>判据可失败性：过去该分支在入队线程就地 drain（跨线程触碰控件树，且失败不可见）；现在只增本计数并
    /// 把每个待执行请求完成为 <see cref="RenderOutcome.Fail"/>，不再有「静默降级」这条路径。</para>
    /// </summary>
    public long DispatcherMissingCount => Interlocked.Read(ref _dispatcherMissing);

    private long _dispatcherMissing;

    private Task<RenderOutcome> EnqueueCore(RenderRequest request)
    {
        var tcs = new TaskCompletionSource<RenderOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        // 单消费者契约 = UI 线程。调度器缺失 ⇒ 显式失败（计数 + 日志 + 结果带原因），
        // 绝不在入队线程跑 DrainAsync（那会把 ReflowNow/SetBounds 带到非 UI 线程）。
        if (_dispatcherResolver() is null)
        {
            Interlocked.Increment(ref _dispatcherMissing);
            FrontEndDrivenLog.Log("RenderRequestQueue_dispatcher_missing",
                new { scope = request.Scope, kind = request.Kind.ToString(), reason = request.Reason, pendingScopes = _latest.Count });
            tcs.TrySetResult(RenderOutcome.Fail("ui-dispatcher-unavailable"));
            return tcs.Task;
        }

        // 版本号由通用 VersionedKeyedQueue 唯一分配（latest-wins），请求去重比较统一经队列条目版本。
        _latest.Register(request.Scope, new PendingEntry(request, tcs));

        FrontEndDrivenLog.Log("RenderRequestQueue_Enqueue",
            new { scope = request.Scope, scopeAll = request.ScopeAll, kind = request.Kind.ToString(), reason = request.Reason, pendingScopes = _latest.Count });

        ScheduleDrain();
        return tcs.Task;
    }

    /// <summary>调度单消费者：经 UI 线程回投（Post），由消息泵串行执行（async Drain 循环吞掉执行期新请求）。
    /// 调度器缺失（测试/装配期）⇒ 显式失败全部待执行请求（不跨线程执行、不静默滞留）。</summary>
    private void ScheduleDrain()
    {
        var dispatcher = _dispatcherResolver();
        if (dispatcher == null)
        {
            FailAllPending("ui-dispatcher-unavailable");
            return;
        }

        dispatcher.Post(() => _ = DrainAsync());
    }

    /// <summary>把当前全部待执行请求完成为显式失败（唯一出口：调度器缺失）。</summary>
    private void FailAllPending(string reason)
    {
        foreach (var (scope, entry, _) in _latest.Snapshot())
        {
            if (!_latest.TryRemove(scope)) continue;
            Interlocked.Increment(ref _dispatcherMissing);
            entry.Tcs.TrySetResult(RenderOutcome.Fail(reason));
        }
    }

    /// <summary>
    /// 单消费者（UI 线程消息泵）：对每个有待执行请求的 scope，仅执行最新版本（过期丢弃），执行后出队并完成 TCS。
    /// drain 循环骨架（重入守卫 / 快照 / 版本去重 / try/finally / while 吞执行期新请求）收敛到
    /// <see cref="VersionedKeyedQueue{TKey,TEntry}.DrainAllAsync"/>；本方法仅提供「最新版本执行」与「过期条目完成 TCS」两个委托。
    /// E3 修复：async void → async Task——异常不逃逸到 void lambda 崩溃进程
    /// （渲染失败已由内部 catch 捕获并 TrySetResult(false)，主循环 try/finally 保护）。
    /// </summary>
    private async Task DrainAsync()
    {
        await _latest.DrainAllAsync(
            execute: async (scope, entry, version) =>
            {
                try
                {
                    RenderOutcome outcome = entry.Request.Kind switch
                    {
                        RenderRequestKind.FullLoad => await _fullLoadRenderer(scope, entry.Request.ConfigPath).ConfigureAwait(true),
                        _ => await RunIncrementalAsync(scope, entry.Request).ConfigureAwait(true)
                    };

                    if (!outcome.Succeeded)
                    {
                        FrontEndDrivenLog.Log("RenderRequestQueue_render_unsuccessful",
                            new { scope, kind = entry.Request.Kind.ToString(), reason = entry.Request.Reason, error = outcome.Error });
                    }

                    entry.Tcs.TrySetResult(outcome);
                }
                catch (Exception ex)
                {
                    FrontEndDrivenLog.Log("RenderRequestQueue_render_failed",
                        new { scope, kind = entry.Request.Kind.ToString(), reason = entry.Request.Reason, error = ex.Message });
                    entry.Tcs.TrySetResult(RenderOutcome.Fail(ex.Message));
                }

                return true; // 渲染队列无 break 语义，恒继续遍历
            },
            onStale: (scope, entry) => entry.Tcs.TrySetResult(RenderOutcome.Fail("superseded：被同 scope 新版本请求取代")),
            // 帧边界：一次 Post = 一帧，只做一轮遍历。执行期新登记的请求已由 EnqueueCore 各自 Post 到下一帧，
            // 不再在同一次 drain 里反复消化（原 32 轮上限既无来源，也让单帧长期占住 UI 线程）。
            maxPasses: 1);

        if (_latest.Count > 0)
        {
            // 执行期新请求已被各自 Post 排到下一帧（帧边界）：这是**设计正常路径**，不是异常。
            // 收敛为窗口内一条汇总（含被折叠条数），避免每帧两行噪音（原每帧 Info + 未登记模板 UNKNOWN）。
            const string deferredGateKey = "fde:RenderRequestQueue_deferred";
            if (LogEmissionGate.ShouldEmit(deferredGateKey, 5000))
            {
                FrontEndDrivenLog.Log("RenderRequestQueue_deferred_to_next_frame",
                    new { pendingScopes = _latest.Count, suppressed = LogEmissionGate.ConsumeSuppressed(deferredGateKey) });
            }
        }
    }

    /// <summary>
    /// 增量渲染（**异步**）：消费在 UI 线程，渲染阶段若返回未完成任务必须 await 放行消息泵，
    /// 不得 <c>GetResult()</c>——同步等待会与同一 UI 线程上的续体自锁（本类头注 D6 的同一约束）。
    /// </summary>
    private async Task<RenderOutcome> RunIncrementalAsync(string scope, RenderRequest request)
    {
        var result = await _incrementalRenderer(scope).ConfigureAwait(true);
        FrontEndDrivenLog.Log("RenderRequestQueue_incremental_done",
            new { scope, reason = request.Reason, result = result?.ToString() });

        // A1：增量路径曾以 result != null 判成功，而委托返回的 RenderRunResult 永不为 null ⇒ 恒判成功。
        // 统一到真实结果判据：RenderRunResult.Succeeded（与 FullLoad 路径同一语义）。
        if (result is RenderRunResult run)
        {
            return run.Succeeded
                ? RenderOutcome.Ok()
                : RenderOutcome.Fail(
                    $"增量渲染未成功：collected={run.CollectedCount}, applied={run.AppliedCount}, mounted={run.MountedCount}, " +
                    $"orphan={run.OrphanCount}, controlsSkipped={run.ControlsSkippedCount}, hostChild={run.HostActualChildCount}" +
                    (run.HasError ? ", hasError=true" : string.Empty));
        }

        return result != null ? RenderOutcome.Ok() : RenderOutcome.Fail("增量渲染未返回结果");
    }
}
