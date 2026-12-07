#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Common.Diagnostics;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.Eventing;
using FrontEndDriven.Pipeline;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.Framework;
using Modules.Threading.Orchestration;
using Share.EventBindingOrchestrator.Execution;
using TConfig.Abstractions;

namespace FrontEndDriven.Initial.RenderPipeline;

public sealed class FunctionExecutedRenderBridge : IDisposable
{
    /// <summary>默认重渲染封顶次数（对齐 L3 配置惯例；可由构造参数覆盖）。</summary>
    public const int DefaultMaxRerenderCount = 3;

    /// <summary>默认重置窗口：窗口内无新事件则计数归零（防"只增不重置"永久跳过）。</summary>
    public static readonly TimeSpan DefaultResetWindow = TimeSpan.FromSeconds(1);

    private readonly IUIDispatcher _dispatcher;
    private readonly IDisposable _subscription;

    /// <summary>
    /// 待重渲染 scope 集（**按 scope 去重**）：旧实现是单个全局标志，pending 期间另一个 scope 的事件会被整体吞掉
    /// （事件语义丢失）。空串 = 全量，与 RenderRequestQueue 的空 scope 归一语义一致。
    /// <para>进入本集的唯一条件是 <see cref="FunctionRerenderCriterion"/> 放行（= 声明 <c>ReRenderScope</c>）：
    /// <c>None</c>/<c>SelfRendered</c> 已在 <see cref="OnFunctionExecutedAsync"/> 入队前拒绝，
    /// 因此本集不再需要携带/复判亲和度（判定只保留一处实现）。</para>
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PendingScope> _pendingScopes =
        new(StringComparer.Ordinal);

    /// <summary>待重渲染条目的归因载荷（事件来源；亲和度恒为 ReRenderScope，不再重复存储）。</summary>
    private readonly record struct PendingScope(string? Source);

    /// <summary>排空投递单飞标志（同一时刻最多一次 UI 排空在飞）。</summary>
    private int _drainScheduled;

    /// <summary>被合并的重渲染投递次数（同 scope 重复事件的计数判据，不是描述）。</summary>
    private long _suppressedDuplicates;

    /// <summary>
    /// A15：重渲染节流门。窗口起点固定在窗口内首次事件，被拒绝的事件不再刷新时间戳
    /// （旧手写实现每次事件都 Exchange 时间戳 ⇒ 窗口永不重置、超过上限后永久静默）。
    /// </summary>
    private readonly ThrottleGate _rerenderGate;

    private readonly TimeSpan _resetWindow;

    // 节流拒绝 = 合并，不是丢弃：按 scope 保留全部待补投请求；同 scope 重复事件只更新来源与计数。
    private readonly Dictionary<string, PendingScope> _mergedScopes = new(StringComparer.Ordinal);
    private readonly object _mergedGate = new();

    private int _mergedCount;
    private int _mergedScheduled;

    private int _disposed;

    public FunctionExecutedRenderBridge(
        EventPlatform platform,
        IUIDispatcher dispatcher,
        int maxRerenderCount = DefaultMaxRerenderCount,
        TimeSpan? resetWindow = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _resetWindow = resetWindow ?? DefaultResetWindow;
        _rerenderGate = new ThrottleGate(
            maxRerenderCount > 0 ? maxRerenderCount : DefaultMaxRerenderCount,
            _resetWindow);

        var p = platform ?? throw new ArgumentNullException(nameof(platform));
        _subscription = p.SubscribeAsync(EventTypeNames.FunctionExecuted, OnFunctionExecutedAsync);
    }

    private Task OnFunctionExecutedAsync(IEvent evt)
    {
        // S4：bridge 已释放（应用级 composition 释放后）→ 残留事件的直接终止，
        // 避免 composition.Dispose 后仍触发 ExecuteRenderStage 抛 ObjectDisposedException（缺陷5）。
        // 2026-08-05 StateCenter 收敛（治 L1）：composition 释放唯一经 AppShutdown（进程退出），
        // 本 _disposed 竞态补丁保留为防御性（L1 根因消除后不再触发，P6 按回归结果决定去留）。
        if (Volatile.Read(ref _disposed) == 1)
            return Task.CompletedTask;

        // B4：加载类函数（LoadConfigToTarget/LoadConfigToScope 等，经 FunctionCallFacade 执行）期间，
        // LoadAndRender 已在 EcsGate 内完成完整渲染（Load→Creation→Collect→Apply→Mount→Bind）。
        // 若此处再触发 ExecuteRenderStage(scope)，与 LoadAndRender 的渲染在毫秒级窗口内叠加，
        // 形成同 scope 双渲染（既有故障：Side 加载后全量快照重复收集与重放）。
        // 阶段2.2：裁决改读函数副作用元数据（RenderingAffinity），替代 StartsWith("LoadConfig") 前缀黑魔法。
        // 载荷缺失 = 发布方违约（无亲和度声明来源），不再是「按 None 静默处理」：
        //   · 全仓唯一发布点 EventPlatform.InvokeFunctionAsync → PlatformEvent.FunctionDone 恒带载荷，
        //     故本判定对既有调用方零行为变化；
        //   · 抛错经 EventBus 的 handlerError → EventPlatform_handler_error 落日志（显式失败，
        //     不中断其它订阅者、不崩进程），也不存在第二条「不重渲染」出口。
        if (evt.Payload is not FunctionExecutedPayload payload)
        {
            throw new InvalidOperationException(
                "function.Executed 事件缺少 FunctionExecutedPayload（亲和度无声明来源，禁止兜底 None）：source="
                + (evt.Source ?? "(null)") + ", scope=" + evt.Scope);
        }

        var affinity = payload.RenderingAffinity;

        // 声明式判据（唯一实现、唯一判定点）：None/SelfRendered 在这里就被拒绝，
        // 既不进节流窗口、也不进待办集、更不产生 RenderRequestQueue 入队。
        // 非空 scope 不再享有隐式重渲染——「是否重渲染」只由声明决定，与 scope 是否为空无关。
        var decision = FunctionRerenderCriterion.Evaluate(affinity);
        if (!decision.ShouldRerender)
        {
            EmitDeclined(evt.Scope, payload.FunctionName, evt.Source, affinity, decision.ReasonCode);
            return Task.CompletedTask;
        }

        // 缺陷2 修复：按事件携带的 scope 限定重渲染。
        // 函数执行事件通常由某作用域的函数调用触发（如 LoadConfigToTarget 在 Side 作用域），
        // 事件 scope 非空时仅重渲染该作用域（配合 S3 收集器作用域过滤），
        // 空 scope 保持全量语义（向后兼容，如无作用域上下文的通用函数执行）。
        var scope = evt.Scope;

        // A15：节流窗口内最多 N 次；TryEnter 拒绝时保持窗口起点不变，窗口到期自动重置。
        // 被拒绝的事件按 scope 全部保留，窗口末尾逐个补投，禁止后到 scope 覆盖先到 scope。
        if (!_rerenderGate.TryEnter("function-executed"))
        {
            lock (_mergedGate)
            {
                var key = scope ?? string.Empty;
                _mergedScopes[key] = new PendingScope(evt.Source);
                Interlocked.Increment(ref _mergedCount);
            }

            if (Interlocked.Exchange(ref _mergedScheduled, 1) == 0)
                _ = DrainMergedRerenderAsync();
            return Task.CompletedTask;
        }

        PostRerender(scope, evt.Source);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 声明拒绝出口（Debug，按 函数+归因码 分键 5s 闸窗）：证明「不重渲染是声明结果，不是缺参漏判」，
    /// 同时避免每次 exec 都落一行（如 1s 轮询的只读查询函数）。
    /// </summary>
    private static void EmitDeclined(
        string? scope, string? function, string? source, RenderingAffinity affinity, string reason)
    {
        var gateKey = "fde:FunctionExecutedRender_declined|" + (function ?? string.Empty) + "|" + reason;
        if (!LogEmissionGate.ShouldEmit(gateKey, 5000))
            return;

        FrontEndDrivenLog.Log("FunctionExecutedRender_declined", new
        {
            scope = scope ?? string.Empty,
            function = function ?? string.Empty,
            affinity = affinity.ToString(),
            reason,
            source = source ?? string.Empty,
        });
    }

    /// <summary>窗口末尾补投被合并的重渲染：有界重试，失败也不静默（记录 landed=false）。</summary>
    private async Task DrainMergedRerenderAsync()
    {
        try
        {
            const int MaxTrailingAttempts = 3;
            for (var attempt = 0; attempt < MaxTrailingAttempts; attempt++)
            {
                await Task.Delay(_resetWindow).ConfigureAwait(false);
                if (Volatile.Read(ref _disposed) == 1) return;

                if (!_rerenderGate.TryEnter("function-executed")) continue;

                var batch = TakeMergedBatch();
                if (batch.Scopes.Count == 0) return;

                FrontEndDrivenLog.Log("FunctionExecutedRender_reflow_merged", new
                {
                    windowMs = (long)_resetWindow.TotalMilliseconds,
                    mergedTimes = batch.Count,
                    landed = true,
                });
                var fullScope = batch.Scopes.FirstOrDefault(item => item.Key.Length == 0);
                if (fullScope.Key is not null)
                {
                    // 全量已包含同批所有局部 scope：只投全量，避免字典顺序导致全量之后又补局部。
                    PostRerender(string.Empty, fullScope.Value.Source);
                }
                else
                {
                    foreach (var (scope, pending) in batch.Scopes)
                        PostRerender(scope, pending.Source);
                }
                return;
            }

            // 连续多个窗口仍进不去：保留待补投集合，由 finally 安排下一轮，不能清空后只记 landed=false。
            FrontEndDrivenLog.Log("FunctionExecutedRender_reflow_merged", new
            {
                windowMs = (long)_resetWindow.TotalMilliseconds,
                mergedTimes = Volatile.Read(ref _mergedCount),
                landed = false,
            });
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("FunctionExecutedRender_reflow_merged", new
            {
                windowMs = (long)_resetWindow.TotalMilliseconds,
                mergedTimes = Volatile.Read(ref _mergedCount),
                landed = false,
                error = ex.GetType().Name + ": " + ex.Message,
            });
        }
        finally
        {
            // 先开门再检查残留：与事件登记的 Interlocked 交接共同保证“本批取走后新到事件”也有下一轮。
            Interlocked.Exchange(ref _mergedScheduled, 0);
            ScheduleMergedDrainContinuation();
        }
    }

    private (List<KeyValuePair<string, PendingScope>> Scopes, int Count) TakeMergedBatch()
    {
        lock (_mergedGate)
        {
            var scopes = new List<KeyValuePair<string, PendingScope>>(_mergedScopes);
            _mergedScopes.Clear();
            return (scopes, Interlocked.Exchange(ref _mergedCount, 0));
        }
    }

    private void ScheduleMergedDrainContinuation()
    {
        // 只在 _mergedGate 内读写 Dictionary；计数用于无锁判断是否确有残留。
        if (Volatile.Read(ref _disposed) == 1 || Volatile.Read(ref _mergedCount) == 0) return;
        if (Interlocked.Exchange(ref _mergedScheduled, 1) == 0)
            _ = DrainMergedRerenderAsync();
    }

    private void PostRerender(string? scope, string? source)
    {
        var key = scope ?? string.Empty;

        // 同 scope 已有待重渲染 ⇒ 合并（消息重复投递/同拍多事件），计数可见；跨 scope 不再互相吞掉。
        if (!_pendingScopes.TryAdd(key, new PendingScope(source)))
        {
            Interlocked.Increment(ref _suppressedDuplicates);
            return;
        }

        // 全量请求覆盖具体 scope（全量已包含它们）：只留空串键，避免同拍叠加「全量 + N 次局部」。
        if (key.Length == 0)
        {
            foreach (var other in new List<string>(_pendingScopes.Keys))
            {
                if (other.Length != 0) _pendingScopes.TryRemove(other, out _);
            }
        }

        if (Interlocked.Exchange(ref _drainScheduled, 1) != 0) return;

        // IEF+ C3：改用栅栏投递（hostAlive ∧ 控件存活才封送）——关窗后丢弃而非抛 BeginInvoke 异常。
        if (!_dispatcher.TryPost(DrainPendingScopes))
        {
            // 宿主已关闭 ⇒ 投递被丢弃：复位待办，避免后续事件被静默卡死（不再重复触发）。
            Interlocked.Exchange(ref _drainScheduled, 0);
            _pendingScopes.Clear();
        }
    }

    /// <summary>
    /// 在 UI 线程排空待重渲染 scope：每个 scope 只入队一次（队列侧再做 scope+version latest-wins）。
    /// 排空期间新到的 scope 由 finally 补投一次，不丢最后一个请求。
    /// </summary>
    private void DrainPendingScopes()
    {
        try
        {
            foreach (var key in new List<string>(_pendingScopes.Keys))
            {
                if (!_pendingScopes.TryRemove(key, out var pending)) continue;
                var source = pending.Source;

                // 双重防护：Post 回调与 Dispose 之间可能存在竞态（dispose 发生在队列消费前）。
                if (Volatile.Read(ref _disposed) == 1) continue;

                // M5·单入口收敛：重渲染统一经 RenderRequestQueue（scope+version 去重，单消费者），
                // 消除「函数执行事件 → 直接 ExecuteRenderStage」与加载/分割条/重算入口的竞态叠加。
                // C11：RenderRequestQueue 由 PipelineCompositionFactory 恒注册，原 else 回退分支为死代码已删除。
                // 空 scope = 事件未带作用域（不是调用点漏传）⇒ 走「重判 → 有界兜底 → 显式失败」三级，不再只记账并抑制。
                // 载荷字段一律先落局部变量：日志门禁按逗号切字段，不解析嵌套调用；对象初始化器内不写注释。
                var renderQueue = AppServiceProvider.Resolve<RenderRequestQueue>()
                    ?? throw new InvalidOperationException("RenderRequestQueue 未注册到 AppServiceProvider");

                if (key.Length == 0)
                {
                    // 走到这里必然已由 FunctionRerenderCriterion 放行（= ReRenderScope），
                    // 空 scope 是「事件未带作用域」而不是「该函数不需要渲染」⇒ 进入补偿三级。
                    // ①重判：同 source 最近成功 scope（窗内）。
                    var resolution = RenderScopeCompensation.Instance.Resolve(key, source);
                    if (resolution.Resolved)
                    {
                        FrontEndDrivenLog.Log("FunctionExecutedRender_scope_compensated", new
                        {
                            scope = resolution.Scope,
                            kind = resolution.Kind.ToString(),
                            source,
                            reason = "R-SCOPE-COMPENSATED",
                        });
                        _ = renderQueue.Enqueue(
                            resolution.Scope,
                            "function-executed:compensated:" + resolution.Kind);
                        continue;
                    }

                    // ②兜底：无法重判时按 source 有界地全量重渲染一次（显式归因，不是「无因全量」）。
                    if (RenderScopeCompensation.Instance.TryBeginFullFallback(source))
                    {
                        FrontEndDrivenLog.Log("FunctionExecutedRender_scope_compensation_full", new
                        {
                            scope = key,
                            reason = WorkReasonCode.ScopeUnresolved.ToCode(),
                            source,
                            fallback = "full-bounded",
                        });
                        _ = renderQueue.Enqueue(
                            string.Empty,
                            "function-executed:compensated:full-fallback:source=" + (source ?? "(unknown)"));
                        continue;
                    }

                    // ③显式失败：重判与兜底额度都不可用 ⇒ 上报失败（不再有「静默跳过」这条路径）。
                    // 与「声明拒绝」分出口：真失败落 compensation_failed（Warning）；声明内不渲染的函数
                    // 在入队前已由 FunctionRerenderCriterion 拒绝（declined，Debug），两者不会共用出口被 5s 闸窗折叠。
                    var failedGateKey = "fde:FunctionExecutedRender_scope_compensation_failed";
                    if (LogEmissionGate.ShouldEmit(failedGateKey, 5000))
                    {
                        var failedSource = source;
                        FrontEndDrivenLog.Log("FunctionExecutedRender_scope_compensation_failed", new
                        {
                            scope = key,
                            reason = WorkReasonCode.ScopeUnresolved.ToCode(),
                            source = failedSource,
                            fallback = "exhausted",
                        });
                    }

                    continue;
                }

                // 非空 scope 只有在队列返回最终成功后才记为候选：入队拒绝、渲染失败、异常或被取代均不得污染补偿记忆。
                // 异步等待不阻塞 UI 线程；观察与等待异常在 continuation 内收口，不反向影响渲染队列。
                _ = EnqueueAndObserveRenderedAsync(renderQueue, key, source);
            }
        }
        catch (ObjectDisposedException)
        {
            // 竞态兜底：composition 已在回调执行前被释放，静默跳过（应用级生命周期收敛）
        }
        finally
        {
            Interlocked.Exchange(ref _drainScheduled, 0);

            if (!_pendingScopes.IsEmpty &&
                Interlocked.Exchange(ref _drainScheduled, 1) == 0 &&
                !_dispatcher.TryPost(DrainPendingScopes))
            {
                Interlocked.Exchange(ref _drainScheduled, 0);
                _pendingScopes.Clear();
            }
        }
    }

    /// <summary>
    /// 等待队列的最终渲染结果，仅成功时更新补偿候选。使用 async continuation，不在 UI 线程阻塞等待 TCS；
    /// 本方法自身吞掉观察阶段的异常，避免未观察任务异常影响事件订阅链或队列消费。
    /// </summary>
    private async Task EnqueueAndObserveRenderedAsync(RenderRequestQueue renderQueue, string scope, string? source)
    {
        try
        {
            var succeeded = await renderQueue.Enqueue(scope, ReasonOf(scope)).ConfigureAwait(false);
            if (!succeeded || Volatile.Read(ref _disposed) == 1)
                return;

            RenderScopeCompensation.Instance.ObserveRendered(scope, source);
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("FunctionExecutedRender_observe_failed", new
            {
                scope,
                source = source ?? string.Empty,
                reason = ReasonOf(scope),
                error = ex.GetType().Name + ": " + ex.Message,
            });
        }
    }

    /// <summary>
    /// 入队原因（归因唯一来源）：空 scope 不再「无因全量」——显式带 <see cref="WorkReasonCode.ScopeUnresolved"/>，
    /// 使 <c>RenderRequestQueue_Enqueue scope=, scopeAll=true</c> 可归因为「事件未带 scope」，而不是调用点漏传。
    /// </summary>
    private static string ReasonOf(string scope)
        => scope.Length == 0
            ? "function-executed:" + WorkReasonCode.ScopeUnresolved.ToCode()
            : "function-executed:" + scope;

    /// <summary>被合并的重渲染投递次数（诊断：同 scope 重复事件应在此增长，而不是产生第二次渲染）。</summary>
    internal long SuppressedDuplicateRerenders => Interlocked.Read(ref _suppressedDuplicates);

    public void Dispose()
    {
        _subscription.Dispose();
        Interlocked.Exchange(ref _disposed, 1);
    }
}