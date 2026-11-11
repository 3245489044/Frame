#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.Eventing;
using FrontEndDriven.Pipeline;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.Framework;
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

    private int _pendingRerenders;

    /// <summary>
    /// A15：重渲染节流门。窗口起点固定在窗口内首次事件，被拒绝的事件不再刷新时间戳
    /// （旧手写实现每次事件都 Exchange 时间戳 ⇒ 窗口永不重置、超过上限后永久静默）。
    /// </summary>
    private readonly ThrottleGate _rerenderGate;

    private readonly TimeSpan _resetWindow;

    // 节流拒绝 = 合并，不是丢弃：记录被合并期间的最后一个 scope，窗口结束后补投一次。
    private volatile string? _mergedScope;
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
        // 阶段2.2：裁决改读函数副作用元数据（RenderingAffinity.SelfRendered），替代 StartsWith("LoadConfig") 前缀黑魔法；
        // 其余函数（如 LoadJsonConfigList 填充列表）保持重放快照语义。
        if (evt.Payload is FunctionExecutedPayload { RenderingAffinity: RenderingAffinity.SelfRendered })
        {
            return Task.CompletedTask;
        }

        // 缺陷2 修复：按事件携带的 scope 限定重渲染。
        // 函数执行事件通常由某作用域的函数调用触发（如 LoadConfigToTarget 在 Side 作用域），
        // 事件 scope 非空时仅重渲染该作用域（配合 S3 收集器作用域过滤），
        // 空 scope 保持全量语义（向后兼容，如无作用域上下文的通用函数执行）。
        var scope = evt.Scope;

        // A15：节流窗口内最多 N 次；TryEnter 拒绝时保持窗口起点不变，窗口到期自动重置。
        // 被拒绝的事件不再「静默丢弃」：记录最后一个 scope 并在窗口末尾补投一次（合并语义）。
        if (!_rerenderGate.TryEnter("function-executed"))
        {
            _mergedScope = scope;
            Interlocked.Increment(ref _mergedCount);
            if (Interlocked.Exchange(ref _mergedScheduled, 1) == 0)
                _ = DrainMergedRerenderAsync();
            return Task.CompletedTask;
        }

        PostRerender(scope);
        return Task.CompletedTask;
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

                var merged = Interlocked.Exchange(ref _mergedCount, 0);
                FrontEndDrivenLog.Log("FunctionExecutedRender_reflow_merged", new
                {
                    windowMs = (long)_resetWindow.TotalMilliseconds,
                    mergedTimes = merged,
                    landed = true,
                });
                PostRerender(_mergedScope);
                return;
            }

            // 连续多个窗口仍进不去：说明期间已有放行的渲染，合并请求被覆盖——记 landed=false 而不是静默丢失。
            FrontEndDrivenLog.Log("FunctionExecutedRender_reflow_merged", new
            {
                windowMs = (long)_resetWindow.TotalMilliseconds,
                mergedTimes = Interlocked.Exchange(ref _mergedCount, 0),
                landed = false,
            });
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("FunctionExecutedRender_reflow_merged", new
            {
                windowMs = (long)_resetWindow.TotalMilliseconds,
                mergedTimes = Interlocked.Exchange(ref _mergedCount, 0),
                landed = false,
                error = ex.GetType().Name + ": " + ex.Message,
            });
        }
        finally
        {
            Interlocked.Exchange(ref _mergedScheduled, 0);
        }
    }

    private void PostRerender(string? scope)
    {
        if (Interlocked.Exchange(ref _pendingRerenders, 1) == 1)
            return;

        // IEF+ C3：改用栅栏投递（hostAlive ∧ 控件存活才封送）——关窗后丢弃而非抛 BeginInvoke 异常。
        var posted = _dispatcher.TryPost(() =>
        {
            try
            {
                // Post 回调与 Dispose 之间可能存在竞态（dispose 发生在队列消费前）→ 双重防护
                if (Volatile.Read(ref _disposed) == 1)
                    return;

                // M5·单入口收敛：重渲染统一经 RenderRequestQueue（scope+version 去重，单消费者），
                // 消除「函数执行事件 → 直接 ExecuteRenderStage」与加载/分割条/重算入口的竞态叠加。
                // scope 为 null/空 时入队全量（ExecuteRenderStage 语义：null/空 = 全量）。
                // C11：RenderRequestQueue 由 PipelineCompositionFactory 恒注册，原 else 回退分支为死代码已删除。
                var renderQueue = AppServiceProvider.Resolve<RenderRequestQueue>()
                    ?? throw new InvalidOperationException("RenderRequestQueue 未注册到 AppServiceProvider");
                renderQueue.Enqueue(scope ?? string.Empty, "function-executed");
            }
            catch (ObjectDisposedException)
            {
                // 竞态兜底：composition 已在回调执行前被释放，静默跳过（应用级生命周期收敛）
            }
            finally
            {
                Interlocked.Exchange(ref _pendingRerenders, 0);
            }
        });

        // 宿主已关闭 ⇒ 投递被丢弃：复位 pending，避免后续事件被静默卡死（不再重复触发）。
        if (!posted) Interlocked.Exchange(ref _pendingRerenders, 0);
    }

    public void Dispose()
    {
        _subscription.Dispose();
        Interlocked.Exchange(ref _disposed, 1);
    }
}