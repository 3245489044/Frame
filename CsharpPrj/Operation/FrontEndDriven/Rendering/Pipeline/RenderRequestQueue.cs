
#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Common.Diagnostics;
using FrontEndDriven.Diagnostics;
using FrameworkAbstractions.Framework;
using Modules.Foundations.Collections.Keyed;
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
/// 渲染请求（M3）：按 scope 归并的单队列条目；真实版本由底层 <see cref="VersionedKeyedQueue{TKey,TEntry}"/> 分配。
/// </summary>
public sealed record RenderRequest
{
    public required string Scope { get; init; }

    public required RenderRequestKind Kind { get; init; }

    /// <summary>FullLoad 的配置路径（IncrementalRender 为 null）。</summary>
    public string? ConfigPath { get; init; }

    public string Reason { get; init; } = "request";

    /// <summary>
    /// 全量标记（true = 本次请求渲染全部 scope）：**派生**自 <see cref="Scope"/> 的唯一表示（见 <see cref="RenderScope"/>），
    /// 不另存布尔。旧实现把它存成独立 init 字段，只写不读，等于第二表示。
    /// </summary>
    public bool ScopeAll => RenderScope.IsAll(Scope);

    /// <summary>
    /// 已废弃：该值从未参与排队、合并或 latest-wins 裁决。真实队列版本由
    /// <see cref="VersionedKeyedQueue{TKey,TEntry}"/> 在登记时分配；保留此属性仅为避免破坏公开 API 的源码兼容性。
    /// </summary>
    [Obsolete("请求版本由 RenderRequestQueue 内部的 VersionedKeyedQueue 分配；外部赋值不影响排队或 latest-wins 语义。")]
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
/// 渲染请求队列（M5·单入口 + 差异投影 → M3·异步化）：按 scope 归并、内部版本 latest-wins 的串行单队列，UI 线程单消费者。
/// 加载/函数执行/分割条/重算统一入队（Enqueue/EnqueueFullLoad），过期请求按队列分配的版本号丢弃（同 scope 只执行最新）。
/// 2026-08-06 M3 改造：同步 Drain → UI 线程异步消费（D6）——
///   - Enqueue 不再立即同步执行，返回 <see cref="Task{TResult}"/>（TCS 结果契约，boot/命令链 await 保持同步语义）；
///   - 消费经 IUIDispatcher.Post 回投 UI 线程（WinForms 控件访问安全），async Drain 循环处理执行期间新入队请求；
///   - UI 线程 await 时消息泵继续运行（await 非阻塞），绝不 GetResult（防自锁）。
/// </summary>
public sealed class RenderRequestQueue
{
    private const string SupersededByDifferentConfig =
        "superseded-by-different-config：同 scope 的新 FullLoad 使用了不同 ConfigPath";

    /// <summary>
    /// 待执行条目：同 scope 合并后可能挂多个等待者（每次入队调用都要拿到同一次渲染的结果），
    /// <see cref="Reasons"/> 记录折叠前的触发原因（去重、保序），用于解释「一条渲染为何由多次请求构成」。
    /// </summary>
    private sealed class PendingEntry
    {
        public PendingEntry(RenderRequest request)
        {
            Request = request;
            Reasons.Add(request.Reason);
        }

        public RenderRequest Request { get; private set; }

        public List<TaskCompletionSource<RenderOutcome>> Waiters { get; } = new();

        public List<string> Reasons { get; } = new();

        public bool HasReason(string reason) => Reasons.Contains(reason, StringComparer.Ordinal);

        /// <summary>
        /// 两个 FullLoad 只有配置路径相同才能共享一次加载结果；路径比较与 ScopeLifecycleStateMachine 保持一致（忽略大小写）。
        /// 增量请求不携带 ConfigPath，继续按既有 kind 升级规则并入 FullLoad。
        /// </summary>
        public bool IsDifferentFullLoadConfig(RenderRequest incomingRequest)
            => Request.Kind == RenderRequestKind.FullLoad
               && incomingRequest.Kind == RenderRequestKind.FullLoad
               && !string.Equals(Request.ConfigPath, incomingRequest.ConfigPath, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 把同 scope 的后续请求并入本条目：kind 只升不降（FullLoad &gt; IncrementalRender，不允许增量降级掉全量），
        /// reason 去重折叠（同一拍内重复原因只保留一条），等待者追加（所有调用方共享一次渲染结果）。
        /// </summary>
        public void Absorb(PendingEntry incoming)
        {
            var incomingRequest = incoming.Request;

            // 首次原因即归因：合并保留 Request.Reason（谁先触发），后续原因只进 Reasons 集合。
            if (incomingRequest.Kind == RenderRequestKind.FullLoad)
                Request = incomingRequest with { Reason = Request.Reason };

            if (!HasReason(incomingRequest.Reason))
                Reasons.Add(incomingRequest.Reason);

            Waiters.AddRange(incoming.Waiters);
        }
    }

    // scope+version 去重存储收敛到通用 VersionedKeyedQueue（latest-wins）；同 scope 合并经 TryMergeOrRegister（原子）。
    // 唤醒出口 = ScheduleDrain：执行期入队（visibility-self-heal 等）的唤醒由队列退出点必达补发，
    // 不再依赖每个调用点在 maxPasses 用尽后自己补一次 Post（ERR-01）。
    private readonly VersionedKeyedQueue<string, PendingEntry> _latest;

    private readonly Func<string, string?, Task<RenderOutcome>> _fullLoadRenderer;
    private readonly Func<string, Task<RenderRunResult>> _incrementalRenderer;
    private readonly Func<IUIDispatcher?> _dispatcherResolver;

    /// <param name="dispatcherResolver">UI 线程调度器解析（composition 装配期 dispatcher 未注册，延迟到消费期解析；null → 退化同步 Drain）。</param>
    /// <param name="fullLoad">FullLoad 渲染委托（scope, configPath）→ 渲染结果（StateCenter.Scopes.LoadAsync 事务；失败含原因）。</param>
    /// <param name="incremental">IncrementalRender 渲染委托（scope）→ 渲染结果（ExecuteRenderStageAsync）。
    /// 结果类型就是判据载体（<see cref="RenderRunResult"/>），不得退化成 <c>object?</c> 再以「非空即成功」兜底。
    /// 必须是异步委托：消费发生在 UI 线程，同步等待会与消息泵自锁，见 <see cref="DrainAsync"/>。</param>
    public RenderRequestQueue(
        Func<IUIDispatcher?> dispatcherResolver,
        Func<string, string?, Task<RenderOutcome>> fullLoad,
        Func<string, Task<RenderRunResult>> incremental)
    {
        _dispatcherResolver = dispatcherResolver ?? throw new ArgumentNullException(nameof(dispatcherResolver));
        _fullLoadRenderer = fullLoad ?? throw new ArgumentNullException(nameof(fullLoad));
        _incrementalRenderer = incremental ?? throw new ArgumentNullException(nameof(incremental));
        _latest = new VersionedKeyedQueue<string, PendingEntry>(StringComparer.OrdinalIgnoreCase, ScheduleDrain);
    }

    public int PendingScopeCount => _latest.Count;

    /// <summary>入队增量渲染请求（同 scope 旧版本自动失效），返回是否成功（可 await 保持同步语义）。</summary>
    public async Task<bool> Enqueue(string scope, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return false;

        var outcome = await EnqueueCore(new RenderRequest
        {
            // 唯一全量表示：空白 scope 一律归一为 RenderScope.All（否则 " " 会被下游当具名 scope 寻址）。
            Scope = RenderScope.IsAll(scope) ? RenderScope.All : scope,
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
            Scope = RenderScope.IsAll(scope) ? RenderScope.All : scope,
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

        // R9·同 scope 跨批次合并：未消费的同 scope 请求并入同一待执行条目（强 kind 胜出、reason 去重折叠），
        // 不再「同 scope 连续入队 ⇒ 连续重渲染」。首次原因作为该条目的归因，后续原因进 Reasons 集合。
        var pending = new PendingEntry(request);
        pending.Waiters.Add(tcs);

        bool duplicateReason = false;
        bool supersededDifferentConfig = false;
        string? supersededConfigPath = null;
        string? supersededReason = null;
        bool merged = _latest.TryMergeOrRegister(
            request.Scope,
            pending,
            (existing, incoming) =>
            {
                // E01：不同配置路径不是同一次加载。保留 latest-wins，但旧条目必须立即拿到明确的取代结果，
                // 并移走全部 waiter；不能等新配置执行后把结果分发给旧调用方，也不能让旧条目残留 waiter 被重复 Complete。
                if (existing.IsDifferentFullLoadConfig(incoming.Request))
                {
                    supersededDifferentConfig = true;
                    supersededConfigPath = existing.Request.ConfigPath;
                    supersededReason = existing.Request.Reason;
                    Complete(existing, RenderOutcome.Fail(SupersededByDifferentConfig));
                    existing.Waiters.Clear();
                    return incoming;
                }

                duplicateReason = existing.HasReason(incoming.Request.Reason);
                existing.Absorb(incoming);
                return existing;
            },
            out var live);

        if (supersededDifferentConfig)
        {
            FrontEndDrivenLog.Log("RenderRequestQueue_superseded",
                new
                {
                    scope = RenderScope.Label(request.Scope),
                    kind = request.Kind.ToString(),
                    reason = request.Reason,
                    previousReason = supersededReason,
                    previousConfigPath = supersededConfigPath,
                    configPath = request.ConfigPath,
                    error = SupersededByDifferentConfig,
                });
        }

        // 同拍内重复 reason 折叠为一条：该待执行条目已含同一原因时不再重复落行（真实渲染次数由 drain 完成日志承载）。
        if (!merged || !duplicateReason)
        {
            FrontEndDrivenLog.Log("RenderRequestQueue_Enqueue",
                new { scope = RenderScope.Label(live.Request.Scope), scopeAll = live.Request.ScopeAll, kind = live.Request.Kind.ToString(), reason = request.Reason, pendingScopes = _latest.Count });
        }

        // 唤醒由队列统一兑现（登记信号 / drain 退出点），此处不再另投一次 Post——否则「执行期入队」又多一条旁路。
        return tcs.Task;
    }

    /// <summary>调度单消费者：经 UI 线程回投（Post），由消息泵串行执行。
    /// <para>本方法是队列的唯一唤醒出口（登记时无 drain 在跑、或 drain 退出点仍有执行期入队时由队列调用）。
    /// 调度器缺失（测试/装配期）⇒ 显式失败全部待执行请求（不跨线程执行、不静默滞留）。</para></summary>
    private void ScheduleDrain()
    {
        var dispatcher = _dispatcherResolver();
        if (dispatcher == null)
        {
            FailAllPending("ui-dispatcher-unavailable");
            return;
        }

        if (dispatcher.TryPost(() => _ = DrainAsync()))
            return;

        // 宿主关闭/句柄无效时 TryPost 返回 false：必须显式完成尚未被消费者取走的等待者。
        // 已取走并在执行的条目不在字典中，仍由 DrainAsync 的成功/失败出口完成，不能在这里误失败。
        Interlocked.Increment(ref _dispatcherPostRejected);
        FrontEndDrivenLog.Log("RenderRequestQueue_dispatcher_post_rejected",
            new { pendingScopes = _latest.Count, reason = "ui-dispatcher-post-rejected" });
        FailAllPending("ui-dispatcher-post-rejected", countAsMissing: false);
    }

    /// <summary>UI 投递被拒绝的次数（宿主关闭/句柄无效；与“调度器未装配”分开归因）。</summary>
    public long DispatcherPostRejectedCount => Interlocked.Read(ref _dispatcherPostRejected);

    private long _dispatcherPostRejected;

    /// <summary>把当前全部待执行请求完成为显式失败（调度器缺失或投递被拒绝）。</summary>
    private void FailAllPending(string reason, bool countAsMissing = true)
    {
        foreach (var (scope, _, version) in _latest.Snapshot())
        {
            // 版本校验避免误删快照之后新登记/合并的请求；若已被消费者取走，则由执行出口完成。
            if (!_latest.TryConsumeIfLatest(scope, version, out var live)) continue;
            if (countAsMissing) Interlocked.Increment(ref _dispatcherMissing);
            Complete(live, RenderOutcome.Fail(reason));
        }
    }

    /// <summary>完成条目的全部等待者（合并后同一条目承载多次入队调用，结果必须一次发给所有调用方）。</summary>
    private static void Complete(PendingEntry entry, RenderOutcome outcome)
    {
        foreach (var waiter in entry.Waiters)
            waiter.TrySetResult(outcome);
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
                    else
                    {
                        // 帧内核影子采集（M1）：一次遍历 + 一份事实账；只读旁路，不写界面、不落日志。
                        FrontEndDriven.Kernel.UiKernelEntry.Capture(scope);
                    }

                    Complete(entry, outcome);
                }
                catch (Exception ex)
                {
                    FrontEndDrivenLog.Log("RenderRequestQueue_render_failed",
                        new { scope, kind = entry.Request.Kind.ToString(), reason = entry.Request.Reason, error = ex.Message });
                    Complete(entry, RenderOutcome.Fail(ex.Message));
                }
                return true; // 渲染队列无 break 语义，恒继续遍历
            },
            onStale: (scope, entry) => Complete(entry, RenderOutcome.Fail("superseded：被同 scope 新版本请求取代")),
            // 帧边界：一次 Post = 一帧，只做一轮遍历。执行期新登记的请求不再由入队方各自补投，
            // 而是由队列退出点判定「仍有存量」后必达补发一次唤醒（排到下一帧），不再有「漏 Post 即永久滞留」的窗口。
            maxPasses: 1);

        if (_latest.Count > 0)
        {
            // 执行期新请求已由队列退出点补发唤醒排到下一帧（帧边界）：这是**设计正常路径**，不是异常。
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
        var run = await _incrementalRenderer(scope).ConfigureAwait(true);
        FrontEndDrivenLog.Log("RenderRequestQueue_incremental_done",
            new { scope, reason = request.Reason, result = run });

        // A1/E03：增量的成败只认 RenderRunResult.Succeeded，原因取结果契约的 FailureReason（与 FullLoad 同一语义）。
        // 不存在「非 RenderRunResult 但非 null ⇒ 成功」的退化路径——委托签名已钉死结果类型。
        return run.Succeeded
            ? RenderOutcome.Ok()
            : RenderOutcome.Fail("增量渲染未成功：" + (run.FailureReason ?? "结果契约未给出原因"));
    }
}
