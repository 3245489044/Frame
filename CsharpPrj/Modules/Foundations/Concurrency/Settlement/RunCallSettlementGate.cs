using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Concurrency.Settlement;

/// <summary>
/// **在飞调用结算闸门**（宿主运行边界的通用机制）——把「轮结算 = 先结算在飞调用，再结算宿主容器」
/// 收敛成一个**不可交换、不可分割**的 API。
/// <para>
/// 结算顺序（唯一顺序，缺一即事故）：<c>封存 → 取消 → 排空 → 抛弃（逐调用归责）→ 发布报告 → 再结算宿主容器</c>。
/// 容器结算必须以委托 <c>commitContainer</c> 传进来，**不能**由调用方先做容器再调本类 —— 否则出现
/// 「容器已 Release + 调用在飞」的不可见窗口。
/// </para>
/// <para>
/// 三条不可退化语义（本类的可红判据）：
/// ① **不排空直接抛弃**：<see cref="CallSettlementOptions.Grace"/> 由宿主给出，排空未走完不得落抛弃；
/// ② **后到终态覆盖首个终态**：租约只在 InFlight 时落终态（首终态胜出），迟到报告一律 no-op；
/// ③ **抛弃无归责**：抛弃必须写调用键 + 取消原因 + 阶段 + 证据（<see cref="CallSettlement.Abandoned"/> 可逐条追溯）。
/// </para>
/// <para>
/// 纪律：① 每作用域（run）一个闸门，注入该作用域的告知端口（<see cref="ICallSettlementObserver"/>）；
/// ② 框架**不认识**产品终态：结算是否推进状态机 / 是否告警由端口实现方决定；
/// ③ 端口未接 = 显式失败（构造期抛）或可观测缺口（<c>call-settlement.observer-unattached</c> 诊断），不静默跳过。
/// </para>
/// </summary>
public sealed class RunCallSettlementGate
{
    private readonly ConcurrentDictionary<int, IReadOnlyList<string>> _committed = new();
    private readonly ConcurrentDictionary<int, CallScope> _scopes = new();
    private readonly ConcurrentDictionary<int, IDisposable> _ambient = new();
    private readonly ICallSettlementObserver _observer;
    private readonly CallSettlementRegistry _registry;
    private readonly Action<string, object?>? _diagnostics;

    /// <param name="runId">宿主作用域键（框架不解释其含义；空 ⇒ 结算事实不入登记面）。</param>
    /// <param name="observer">结算完成告知端口（**必填**；无告知目标时显式传 <see cref="NullCallSettlementObserver.Instance"/>）。</param>
    /// <param name="registry">调用登记面（缺省 = 进程共享实例）。</param>
    /// <param name="diagnostics">诊断出口（缺省 null = 不外发；由宿主注入，保持本层零日志依赖）。</param>
    public RunCallSettlementGate(
        string runId,
        ICallSettlementObserver observer,
        CallSettlementRegistry? registry = null,
        Action<string, object?>? diagnostics = null)
    {
        if (observer is null)
            throw new ArgumentNullException(
                nameof(observer),
                "call-settlement.observer-unbound: 结算闸门未接告知端口，禁止以 null 静默跳过。");
        RunId = runId ?? string.Empty;
        _observer = observer;
        _registry = registry ?? CallSettlementRegistry.Shared;
        _diagnostics = diagnostics;
    }

    /// <summary>本闸门绑定的作用域键。</summary>
    public string RunId { get; }

    /// <summary>是否接了真实告知目标（false ⇒ 存在结算事实时会发可见化诊断）。</summary>
    public bool IsObserverAttached => _observer.IsAttached;

    /// <summary>
    /// 登记一轮的调用作用域（**在飞调用登记面**：轮令牌 = 轮执行体的取消令牌）。
    /// <para>同轮重复登记：未封存且令牌一致 ⇒ 复用；否则先结算旧作用域再换新（旧作用域不遗留、不静默丢弃）。</para>
    /// </summary>
    /// <param name="round">轮次号。</param>
    /// <param name="roundToken">轮令牌（超时 / 取消贯穿源）。</param>
    /// <param name="deadlineUtc">轮绝对截止（可空）。</param>
    public ICallScope BeginRound(int round, CancellationToken roundToken, DateTimeOffset? deadlineUtc = null)
    {
        if (_scopes.TryGetValue(round, out var existing))
        {
            if (!existing.IsSealed && existing.RoundToken == roundToken) return existing;

            // 同轮重入（令牌不同 / 已封存）：旧作用域必须当场回收，不能留在登记面之外。
            _scopes.TryRemove(round, out _);
            DisposeAmbient(round);
            _ = RecycleAsync(existing, round);
        }

        var scope = new CallScope(RunId, round, roundToken, deadlineUtc, _registry);
        _scopes[round] = scope;
        // 本轮调用作用域进入 ambient 通道：深层执行端（网关等）经此取租约，无需逐层透传。
        _ambient[round] = CallScopeAmbient.Enter(scope);
        return scope;
    }

    /// <summary>读取该轮的调用作用域（未登记 = null；用于判活数据面）。</summary>
    public ICallScope? CallsOf(int round)
        => _scopes.TryGetValue(round, out var scope) ? scope : null;

    /// <summary>当前是否存在在飞调用（判活快判据）。</summary>
    public bool HasOutstandingCalls
    {
        get
        {
            foreach (var scope in _scopes.Values)
                if (scope.HasOutstanding)
                    return true;
            return false;
        }
    }

    /// <summary>当前在飞调用总数。</summary>
    public int OutstandingCallCount
    {
        get
        {
            var total = 0;
            foreach (var scope in _scopes.Values) total += scope.OutstandingCount;
            return total;
        }
    }

    /// <summary>该轮是否已结算（供作用域兜底路径判定是否需要补结算）。</summary>
    public bool HasCommitted(int round) => _committed.ContainsKey(round);

    /// <summary>
    /// **不可分轮结算**：结算在飞调用（取消 → 排空 → 抛弃）→ 结算宿主容器（<paramref name="commitContainer"/>）。
    /// <para>幂等：该轮已结算 ⇒ 返回**首次结算的真实错误清单**（不以空清单冒充「本轮无错误」）。</para>
    /// </summary>
    /// <param name="round">轮次号。</param>
    /// <param name="commitContainer">容器结算（宿主边界；本类保证它一定在调用结算之后执行）。</param>
    /// <param name="options">调用结算选项（取消原因 + 排空窗口；**宿主必填**）。</param>
    /// <param name="ct">取消令牌（容器结算用；建议 <see cref="CancellationToken.None"/>）。</param>
    public async Task<IReadOnlyList<string>> CommitAsync(
        int round,
        Func<CancellationToken, Task<IReadOnlyList<string>>> commitContainer,
        CallSettlementOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commitContainer);
        ArgumentNullException.ThrowIfNull(options);

        if (_committed.TryGetValue(round, out var settled)) return settled;

        var settlement = await SettleCallsAsync(round, options, CancellationToken.None).ConfigureAwait(false);
        ReportSettlement(settlement, "commit");

        // 结算成功才落「已结算」标记：容器结算抛异常时该轮不得被永久标记（否则兜底路径不再补结算）。
        var errors = await commitContainer(ct).ConfigureAwait(false);
        var reported = WithAbandoned(errors, settlement);
        var committed = _committed.GetOrAdd(round, reported);
        _scopes.TryRemove(round, out _);
        DisposeAmbient(round);
        return committed;
    }

    /// <summary>结算一轮的在飞调用（不结算容器；供调试/独立执行腿使用）。</summary>
    public async Task<CallSettlement> SettleCallsAsync(int round, CallSettlementOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!_scopes.TryGetValue(round, out var scope))
            return CallSettlement.Empty(RunId, round);

        var settlement = await scope.SettleAsync(options, ct).ConfigureAwait(false);
        // 作用域已封存：ambient 不再指向它（迟到调用按作用域语义登记为抛弃）。
        DisposeAmbient(round);
        return settlement;
    }

    /// <summary>
    /// 结算**全部未结算轮**的在飞调用（作用域兜底路径；必须在容器结算之前调用）。
    /// <para>结算完成后经注入端口告知一次（端口实现方决定产品终态语义）；返回非空报告 ⇒ 调用方必须外发。</para>
    /// </summary>
    /// <param name="reason">取消原因（宿主按「外部取消 / 预算到期 / 被取代」选择）。</param>
    /// <param name="grace">排空窗口（**宿主参数**；框架不提供缺省值）。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task<IReadOnlyList<CallSettlement>> SettleAllAsync(
        CallCancelReason reason, TimeSpan grace, CancellationToken ct = default)
    {
        var options = new CallSettlementOptions(reason, grace);
        var results = new List<CallSettlement>(_scopes.Count);
        foreach (var pair in _scopes)
            results.Add(await SettleCallsAsync(pair.Key, options, ct).ConfigureAwait(false));

        NotifySettled(results);
        return results;
    }

    /// <summary>退出本轮的 ambient 调用作用域（幂等）。</summary>
    private void DisposeAmbient(int round)
    {
        if (_ambient.TryRemove(round, out var lease)) lease.Dispose();
    }

    /// <summary>
    /// 结算完成告知：接了端口 ⇒ 交端口；未接端口 ⇒ 存在结算事实时发诊断（可观测缺口，不静默）。
    /// </summary>
    private void NotifySettled(IReadOnlyList<CallSettlement> settlements)
    {
        if (_observer.IsAttached)
        {
            _observer.OnSettled(settlements);
            return;
        }

        // 无结算事实时不外发（零开销）；有事实却无人接 ⇒ 必须留痕。
        var hadFacts = false;
        var abandoned = 0;
        foreach (var settlement in settlements)
        {
            if (settlement.HadOutstanding || settlement.HasAbandoned || settlement.TerminatedCount > 0) hadFacts = true;
            abandoned += settlement.Abandoned.Count;
        }

        if (!hadFacts) return;

        _diagnostics?.Invoke("call-settlement.observer-unattached", new
        {
            runId = RunId,
            rounds = settlements.Count,
            abandoned,
            action = "结算已完成但未接告知端口（宿主无终态语义 / 或装配缺口）：不得视为已告知",
        });
    }

    private async Task RecycleAsync(ICallScope stale, int round)
    {
        try
        {
            var settlement = await stale
                .SettleAsync(new CallSettlementOptions(CallCancelReason.Superseded, TimeSpan.Zero))
                .ConfigureAwait(false);
            ReportSettlement(settlement, "recycle");
        }
        catch (Exception ex)
        {
            _diagnostics?.Invoke("RunScope_call_scope_recycle_failed", new
            {
                runId = RunId,
                round,
                error = ex.GetType().Name,
            });
        }
    }

    private void ReportSettlement(CallSettlement settlement, string phase)
    {
        if (!settlement.HadOutstanding && !settlement.HasAbandoned) return;
        _diagnostics?.Invoke("RunScope_call_settlement", new
        {
            runId = settlement.RunId,
            round = settlement.Round,
            phase,
            completed = settlement.Completed.Count,
            canceled = settlement.Canceled.Count,
            timedOut = settlement.TimedOut.Count,
            failed = settlement.Failed.Count,
            abandoned = settlement.Abandoned.Count,
            lateFrames = settlement.LateFrameCount,
            maxOutstanding = settlement.MaxOutstanding,
            orphanBodies = settlement.OrphanBodies,
            elapsedMs = settlement.ElapsedMs,
            abandonedIds = AbandonedIds(settlement),
        });
    }

    private static string[] AbandonedIds(CallSettlement settlement)
    {
        var ids = new string[settlement.Abandoned.Count];
        for (var i = 0; i < ids.Length; i++) ids[i] = settlement.Abandoned[i].CallId;
        return ids;
    }

    private static IReadOnlyList<string> WithAbandoned(IReadOnlyList<string> errors, CallSettlement settlement)
    {
        if (!settlement.HasAbandoned) return errors;
        var merged = new List<string>(errors.Count + settlement.Abandoned.Count);
        merged.AddRange(errors);
        foreach (var record in settlement.Abandoned)
            merged.Add(record.Failure?.ToString() ?? $"call-failure.Abandoned:{record.CallId}");
        return merged;
    }
}
