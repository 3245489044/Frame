#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Gather;

/// <summary>数据源端口（域内唯一实现）：按 Need 取数，Hub 不感知域语义。</summary>
public interface IGatherProducer
{
    /// <summary>按需取数；返回 null 亦为合法值（由调用方按三态处理）。</summary>
    Task<object?> ProduceAsync(GatherNeedSpec need, CancellationToken ct);
}

/// <summary>单 need 执行裁决（命中/重新取数/降级 + 原因 + 耗时；RefreshTrace 结构化诊断源）。</summary>
/// <param name="Need">取数域。</param>
/// <param name="Hit">是否命中复用（快照或共享缓存）。</param>
/// <param name="Reason">
/// 裁决原因：<c>snapshot-hit</c> / <c>shared-hit</c> / <c>scope-changed</c> / <c>not-reusable</c> /
/// <c>no-policy</c> / <c>session-miss</c> / <c>revision-miss</c> / <c>degraded</c>。
/// </param>
/// <param name="ElapsedMs">该 need 的本拍耗时（含版本探针）。</param>
public sealed record GatherNeedDecision(string Need, bool Hit, string Reason, long ElapsedMs);

/// <summary>一个阶段的取数结果（可复算：实际取数域 / 复用域 / 耗时 / 轮内共享构建次数）。</summary>
public sealed record GatherStageResult(
    string Stage,
    IReadOnlyDictionary<string, object?> Values,
    IReadOnlyList<string> Gathered,
    IReadOnlyList<string> Reused,
    long ElapsedMs,
    int Builds = 0,
    IReadOnlyList<string>? Degraded = null,
    IReadOnlyList<GatherNeedDecision>? Decisions = null);

/// <summary>出口闭合违规（写未声明产物）—— 属判据失败，非可忽略异常。</summary>
public sealed class GatherClosureViolationException : InvalidOperationException
{
    public GatherClosureViolationException(string message) : base(message) { }
}

/// <summary>
/// 取数域抛出的异常（**保留来源身份**）：阶段 / 域 / 原始异常三者不丢。
/// <para>Hub 是唯一取数入口，在这里给失败打上来源，整帧失败才能追溯到具体域；
/// 否则上层只能看到一个无阶段、无主体的「帧失败」，跨端口无法归因。</para>
/// </summary>
public sealed class GatherStageFaultException : Exception
{
    public GatherStageFaultException(string stage, string domain, Exception cause)
        : base($"取数失败：阶段 '{stage}' 的域 '{domain}'（{cause.GetType().Name}）", cause)
    {
        Stage = stage;
        Domain = domain;
    }

    /// <summary>出错阶段名。</summary>
    public string Stage { get; }

    /// <summary>出错取数域（失败主体）。</summary>
    public string Domain { get; }
}

/// <summary>
/// 写回票据（C-OUT 结构级）：由 <see cref="GatherHub.Emit"/> 唯一产出，承载「哪个视图的哪个已声明产物 + 载荷」。
/// <para>唯一 writer 只接受票据 ⇒ 未声明产物在结构上写不出来（不再依赖调用方自觉）。</para>
/// </summary>
/// <param name="View">产出该载荷的视图名。</param>
/// <param name="Produce">命中的产物声明（出口闭合判据载体）。</param>
/// <param name="Payload">载荷（写入内容；非空）。</param>
public sealed record GatherEmitTicket(string View, GatherProduceSpec Produce, object Payload);

/// <summary>
/// 聚拢 Hub —— 唯一读写面（C-IN / C-OUT / C-DEP）：
/// <list type="bullet">
/// <item>C-IN：取数只经 <see cref="GatherAsync"/>（生产者在 <see cref="IGatherProducer"/> 内实现）；</item>
/// <item>C-OUT：写出只经 <see cref="Emit"/>，未声明产物 ⇒ 抛；</item>
/// <item>C-DEP：阶段执行序 = <c>deps</c> 拓扑序（声明面禁步骤词）。</item>
/// </list>
/// <para>复用键 = <c>(Domain, Scope)</c>（<see cref="CrossScope"/>=false 默认），消除跨作用域影子缓存。</para>
/// </summary>
public sealed class GatherHub
{
    // 单层缓存：本会话与跨会话都走 GatherReuseCache（本会话条目用本地会话键，rebind 更换 hub ⇒ 自然失效）。
    private const string LocalView = "(session)";
    private const string LocalSession = "local";
    private const string LocalRevision = "local";
    private readonly GatherReuseCache _localCache = new();
    private readonly GatherRegistry? _registry;

    /// <summary>自由装配（兼容期）：生产者由调用方逐次提供。</summary>
    public GatherHub()
    {
    }

    /// <summary>注册表装配（loc 反转）：域 → location → 实现全部来自声明面，宿主无 switch。</summary>
    public GatherHub(GatherRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    /// <summary>
    /// 由注册表构造 Hub（**唯一装配工厂**）：装配点只允许经此入口，禁在宿主内散落 <c>new GatherHub</c>。
    /// </summary>
    /// <param name="registry">已闭合的注册表。</param>
    public static GatherHub For(GatherRegistry registry)
        => new(registry);

    /// <summary>由注册表构造 Hub，并装配阶段开始钩子（唯一装配工厂的重载）。</summary>
    /// <param name="registry">已闭合的注册表。</param>
    /// <param name="roundBegin">阶段开始钩子（可为 null ⇒ 本轮无共享）。</param>
    public static GatherHub For(GatherRegistry registry, Action<GatherRound>? roundBegin)
        => new(registry) { RoundBegin = roundBegin };

    /// <summary>由注册表构造 Hub，装配阶段开始钩子与轨迹消费者（唯一装配工厂的重载）。</summary>
    /// <param name="registry">已闭合的注册表。</param>
    /// <param name="roundBegin">阶段开始钩子（可为 null ⇒ 本轮无共享）。</param>
    /// <param name="trace">轨迹消费者（null ⇒ 零观测开销；消费方负责落日志）。</param>
    public static GatherHub For(
        GatherRegistry registry, Action<GatherRound>? roundBegin, Action<GatherTraceEvent>? trace)
        => new(registry) { RoundBegin = roundBegin, Trace = trace };

    /// <summary>由注册表构造 Hub，并装配阶段开始钩子、轨迹消费者与跨会话复用策略。</summary>
    public static GatherHub For(
        GatherRegistry registry,
        Action<GatherRound>? roundBegin,
        Action<GatherTraceEvent>? trace,
        GatherReusePolicy? reuse)
        => new(registry) { RoundBegin = roundBegin, Trace = trace, ReusePolicy = reuse };

    /// <summary>是否允许跨作用域复用（默认 false：影子缓存视为缺陷）。</summary>
    public bool CrossScope { get; init; }

    /// <summary>跨会话复用策略（null ⇒ 仅本会话缓存复用；不跨刷新拍）。</summary>
    public GatherReusePolicy? ReusePolicy { get; init; }

    /// <summary>
    /// 轨迹消费者（可选）：每阶段/need 的开始与结束各推一条事件，**唯一生产点 = 本类**。
    /// <para>框架保持零宿主依赖：落日志/落加载会话由消费方实现（Agent 侧绑定 LoadSession/AgentLog）。</para>
    /// </summary>
    public Action<GatherTraceEvent>? Trace { get; init; }

    /// <summary>
    /// 阶段开始钩子（可选）：注入本轮 <see cref="GatherRound"/>。
    /// <para>由 <see cref="GatherSession"/> 装配为「转发给 <see cref="IGatherRoundAware"/> 模块」；
    /// 未装配 ⇒ 本轮无共享（各 producer 自行构建，行为与改造前一致）。</para>
    /// </summary>
    public Action<GatherRound>? RoundBegin { get; init; }

    /// <summary>单阶段取数（按 Need 顺序；未变更作用域且声明 Reusable 时命中复用缓存）。</summary>
    public async Task<GatherStageResult> GatherAsync(
        GatherStageSpec stage,
        IReadOnlyList<GatherNeedSpec> needs,
        IGatherProducer producer,
        IReadOnlyCollection<string>? changedScopes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(needs);
        ArgumentNullException.ThrowIfNull(producer);

        var changed = changedScopes is null
            ? null
            : new HashSet<string>(changedScopes, StringComparer.OrdinalIgnoreCase);

        var values = new Dictionary<string, object?>(stage.Needs.Count, StringComparer.Ordinal);
        var gathered = new List<string>(stage.Needs.Count);
        var reused = new List<string>();
        var decisions = new List<GatherNeedDecision>(stage.Needs.Count);

        // 本轮共享槽：边界 = 本阶段一次取数；轮内多切片共享一次构建（见 GatherRound）。
        var round = new GatherRound();
        RoundBegin?.Invoke(round);

        var trace = Trace;
        var watch = Stopwatch.StartNew();
        trace?.Invoke(new GatherTraceEvent(GatherTraceKind.StageBegin, stage.Name, null, 0));
        var degraded = new List<string>();
        foreach (var domain in stage.Needs)
        {
            if (string.IsNullOrWhiteSpace(domain))
            {
                continue;
            }

            var need = FindNeed(needs, domain)
                       ?? throw new InvalidOperationException(
                           $"阶段 '{stage.Name}' 引用未声明 need '{domain}'（声明与 producer 表不闭合）");

            // 每 need 恰一对 begin/end（含复用与失败）：挂起时可据「只有 begin」的域定位。
            var needClock = Stopwatch.StartNew();
            trace?.Invoke(new GatherTraceEvent(GatherTraceKind.NeedBegin, stage.Name, need.Domain, 0));

            if (!IsReady(ReusePolicy, need))
            {
                if (need.Optional)
                {
                    values[need.Domain] = null;
                    degraded.Add(need.Domain);
                    decisions.Add(new GatherNeedDecision(need.Domain, false, "not-ready", needClock.ElapsedMilliseconds));
                    trace?.Invoke(new GatherTraceEvent(
                        GatherTraceKind.NeedEnd, stage.Name, need.Domain, needClock.ElapsedMilliseconds,
                        GatherOutcome.Degraded));
                    continue;
                }

                trace?.Invoke(new GatherTraceEvent(
                    GatherTraceKind.NeedEnd, stage.Name, need.Domain, needClock.ElapsedMilliseconds,
                    GatherOutcome.Failed));
                throw new GatherStageFaultException(stage.Name, need.Domain,
                    new InvalidOperationException("gather-source-not-ready:" + need.Domain));
            }

            var unchanged = changed is not null && !changed.Contains(need.Scope);
            var localKey = LocalCacheKey(need);
            if (need.Reusable && unchanged && _localCache.TryGet(localKey, out var cached))
            {
                values[need.Domain] = cached;
                reused.Add(need.Domain);
                decisions.Add(new GatherNeedDecision(need.Domain, true, "snapshot-hit", needClock.ElapsedMilliseconds));
                trace?.Invoke(new GatherTraceEvent(
                    GatherTraceKind.NeedEnd, stage.Name, need.Domain, needClock.ElapsedMilliseconds,
                    GatherOutcome.Reused));
                continue;
            }

            // 版本探针只在“可复用 ∧ 作用域未变”时用于命中判定；作用域显式变更时仍求键以便重渲染后回写共享缓存
            // （否则同数据版本/新交互态的旧条目会滞留，后续空作用域刷新会命中过期值）；非可复用域与全量刷新不探针。
            GatherCacheKey? sharedKey = null;
            string missReason;
            if (!need.Reusable)
            {
                missReason = "not-reusable";
            }
            else if (!unchanged)
            {
                missReason = changed is null ? "full-refresh" : "scope-changed";
                if (changed is not null)
                    (sharedKey, _) = await ResolveSharedKeyAsync(need, ct).ConfigureAwait(false);
            }
            else
            {
                (sharedKey, missReason) = await ResolveSharedKeyAsync(need, ct).ConfigureAwait(false);
            }

            if (need.Reusable && unchanged && sharedKey is { } cacheKey
                && ReusePolicy is { } policy && policy.Cache.TryGet(cacheKey, out var shared))
            {
                values[need.Domain] = shared;
                _localCache.Set(localKey, shared);
                reused.Add(need.Domain);
                decisions.Add(new GatherNeedDecision(need.Domain, true, "shared-hit", needClock.ElapsedMilliseconds));
                trace?.Invoke(new GatherTraceEvent(
                    GatherTraceKind.NeedEnd, stage.Name, need.Domain, needClock.ElapsedMilliseconds,
                    GatherOutcome.Reused));
                continue;
            }

            object? raw;
            try
            {
                raw = await ProduceWithBudgetAsync(producer, need, stage.Name, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && need.Optional)
            {
                // I2/I6：optional need 预算内未完成 ⇒ 一等降级（null 值 + Degraded 账），不否决阶段。
                values[need.Domain] = null;
                degraded.Add(need.Domain);
                decisions.Add(new GatherNeedDecision(need.Domain, false, "degraded", needClock.ElapsedMilliseconds));
                trace?.Invoke(new GatherTraceEvent(
                    GatherTraceKind.NeedEnd, stage.Name, need.Domain, needClock.ElapsedMilliseconds,
                    GatherOutcome.Degraded));
                continue;
            }
            catch
            {
                trace?.Invoke(new GatherTraceEvent(
                    GatherTraceKind.NeedEnd, stage.Name, need.Domain, needClock.ElapsedMilliseconds,
                    GatherOutcome.Failed));
                throw;
            }

            var produced = NormalizeProduced(raw);
            if (produced.State == GatherValueState.Unavailable)
            {
                if (need.Optional)
                {
                    values[need.Domain] = null;
                    degraded.Add(need.Domain);
                    decisions.Add(new GatherNeedDecision(need.Domain, false, "unavailable", needClock.ElapsedMilliseconds));
                    trace?.Invoke(new GatherTraceEvent(
                        GatherTraceKind.NeedEnd, stage.Name, need.Domain, needClock.ElapsedMilliseconds,
                        GatherOutcome.Degraded));
                    continue;
                }

                trace?.Invoke(new GatherTraceEvent(
                    GatherTraceKind.NeedEnd, stage.Name, need.Domain, needClock.ElapsedMilliseconds,
                    GatherOutcome.Failed));
                throw new GatherStageFaultException(stage.Name, need.Domain,
                    new InvalidOperationException("gather-source-unavailable:" + (produced.Diagnostic ?? need.Domain)));
            }

            var value = produced.Value;
            var afterReady = IsReady(ReusePolicy, need);
            var cacheable = produced.Authoritative && afterReady && value is not null;
            var decisionReason = missReason;
            if (!produced.Authoritative)
                decisionReason = "stale";
            else if (!afterReady)
                decisionReason = "not-ready";

            if (cacheable && sharedKey is { } publishKey && ReusePolicy is { } publishPolicy)
            {
                var (afterKey, afterReason) = await ResolveSharedKeyAsync(need, ct).ConfigureAwait(false);
                if (afterKey is { } currentKey && currentKey == publishKey)
                {
                    publishPolicy.Cache.Set(publishKey, value);
                }
                else
                {
                    cacheable = false;
                    decisionReason = afterKey is null && !string.IsNullOrWhiteSpace(afterReason)
                        ? afterReason!
                        : "revision-changed";
                }
            }

            values[need.Domain] = value;
            if (cacheable)
                _localCache.Set(localKey, value);
            gathered.Add(need.Domain);
            decisions.Add(new GatherNeedDecision(need.Domain, false, decisionReason, needClock.ElapsedMilliseconds));
            trace?.Invoke(new GatherTraceEvent(
                GatherTraceKind.NeedEnd, stage.Name, need.Domain, needClock.ElapsedMilliseconds,
                GatherOutcome.Gathered));
        }

        watch.Stop();
        trace?.Invoke(new GatherTraceEvent(
            GatherTraceKind.StageEnd, stage.Name, null, watch.ElapsedMilliseconds,
            GatherOutcome.None, degraded.Count == 0 ? null : degraded));
        return new GatherStageResult(stage.Name, values, gathered, reused, watch.ElapsedMilliseconds, round.Builds,
            degraded.Count == 0 ? null : degraded, decisions);
    }

    /// <summary>
    /// 取数并保留来源身份（**唯一归因点**）：域异常原样包成 <see cref="GatherStageFaultException"/>，
    /// 取消照常穿透。上层据此拿到「哪个阶段 / 哪个域」，不再退化成无主体的帧失败。
    /// </summary>
    private static async Task<object?> ProduceAttributedAsync(
        IGatherProducer producer, GatherNeedSpec need, string stage, CancellationToken ct)
    {
        try
        {
            return await producer.ProduceAsync(need, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new GatherStageFaultException(stage, need.Domain, ex);
        }
    }

    /// <summary>
    /// need 级预算执行（L0）：BudgetMs&gt;0 时以需级令牌截止；optional 到期交上层降级，required 到期转带来源的异常。
    /// <para>放弃等待 ≠ 停止工作（I5/P-C2）：未完成任务的异常仍被观察，避免 UnobservedTaskException。</para>
    /// </summary>
    private static async Task<object?> ProduceWithBudgetAsync(
        IGatherProducer producer, GatherNeedSpec need, string stage, CancellationToken ct)
    {
        if (need.BudgetMs <= 0)
        {
            return await ProduceAttributedAsync(producer, need, stage, ct).ConfigureAwait(false);
        }

        using var budgeted = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budgeted.CancelAfter(need.BudgetMs);
        var work = ProduceAttributedAsync(producer, need, stage, budgeted.Token);
        try
        {
            return await work.WaitAsync(budgeted.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _ = work.ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);

            if (need.Optional)
            {
                throw;
            }

            throw new GatherStageFaultException(stage, need.Domain,
                new TimeoutException($"need 预算到期（{need.BudgetMs}ms）"));
        }
    }
    /// <summary>按注册表取数（loc 反转）：域 → location → 实现，宿主不再自建 switch。</summary>
    public Task<GatherStageResult> GatherAsync(
        GatherStageSpec stage,
        IReadOnlyList<GatherNeedSpec> needs,
        IReadOnlyCollection<string>? changedScopes,
        CancellationToken ct)
    {
        var registry = _registry
                       ?? throw new GatherClosureViolationException(
                           "未装配 GatherRegistry（loc 反转要求先 Build 并注入模块）");
        return GatherAsync(stage, needs, new RegistryProducer(registry), changedScopes, ct);
    }

    /// <summary>按注册表执行全视图（loc 反转：域 → location → 实现；阶段序 = deps 拓扑序）。</summary>
    public Task<IReadOnlyList<GatherStageResult>> RunAsync(
        GatherViewSpec view,
        IReadOnlyCollection<string>? changedScopes,
        CancellationToken ct)
    {
        var registry = _registry
                       ?? throw new GatherClosureViolationException(
                           "未装配 GatherRegistry（loc 反转要求先 Build 并注入模块）");
        return RunAsync(view, new RegistryProducer(registry), changedScopes, ct);
    }

    /// <summary>按 deps 拓扑序执行全部阶段（同阶段内 need 顺序 = 声明序）。</summary>
    public async Task<IReadOnlyList<GatherStageResult>> RunAsync(
        GatherViewSpec view,
        IGatherProducer producer,
        IReadOnlyCollection<string>? changedScopes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(view);
        var ordered = OrderStages(view);
        var results = new List<GatherStageResult>(ordered.Count);
        foreach (var stage in ordered)
        {
            results.Add(await GatherAsync(stage, view.Needs, producer, changedScopes, ct).ConfigureAwait(false));
        }

        return results;
    }

    /// <summary>
    /// 出口闭合（C-OUT）：写回必须命中视图的 produces 名单，否则抛。
    /// <para>返回 <see cref="GatherEmitTicket"/>（结构级凭证）：唯一 writer 只收票据，裸 payload 不构成写回许可。</para>
    /// </summary>
    public GatherEmitTicket Emit(GatherViewSpec view, string produceName, object payload)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(payload);
        var produce = view.FindProduce(produceName)
                      ?? throw new GatherClosureViolationException(
                          $"未声明产物 '{produceName}'（视图 '{view.View}'）：写出必须命中 produces 名单（C-OUT）");

        // 出口类型判据（T3 方案 A）：kind 不再只是声明字段，而是载荷形态的判据载体。
        if (!GatherSchema.IsPayloadAllowed(produce.Kind, payload))
        {
            throw new GatherClosureViolationException(
                $"产物 '{produceName}' 的 kind='{produce.Kind}' 不接受载荷类型 '{payload.GetType().Name}'（视图 '{view.View}'）");
        }

        return new GatherEmitTicket(view.View, produce, payload);
    }

    /// <summary>丢弃本会话缓存（作用域切换 / 强制刷新）。跨会话缓存仍按 key/revision 判定。</summary>
    public void Reset() => _localCache.Clear();

    private GatherCacheKey LocalCacheKey(GatherNeedSpec need)
        => new(
            LocalView,
            need.Domain,
            CrossScope ? "*" : need.Scope,
            LocalSession,
            LocalRevision);

    /// <summary>跨会话复用键（会话锚/版本任一缺失或 unknown ⇒ null + 原因 ⇒ 不命中，fail-closed）。</summary>
    private async Task<(GatherCacheKey? Key, string Reason)> ResolveSharedKeyAsync(
        GatherNeedSpec need, CancellationToken ct)
    {
        if (ReusePolicy is not { } policy) return (null, "no-policy");

        string? session;
        try
        {
            session = policy.SessionAsyncOf is { } sessionAsync
                ? await sessionAsync(need, ct).ConfigureAwait(false)
                : policy.SessionOf(need);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (null, "session-miss");
        }

        if (string.IsNullOrWhiteSpace(session)) return (null, "session-miss");

        string? revision;
        try
        {
            revision = policy.RevisionAsyncOf is { } revisionAsync
                ? await revisionAsync(need, ct).ConfigureAwait(false)
                : policy.RevisionOf(need);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 版本探针失败 = 不可复用（fail-closed），不得阻断取数主路径。
            return (null, "revision-miss");
        }

        if (string.IsNullOrWhiteSpace(revision)
            || string.Equals(revision, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            return (null, "revision-miss");
        }

        return (new GatherCacheKey(policy.View, need.Domain, need.Scope, session!, revision!), "shared-miss");
    }

    private static GatherProduced NormalizeProduced(object? raw)
        => raw is GatherProduced produced ? produced : GatherProduced.Ok(raw);

    private static bool IsReady(GatherReusePolicy? policy, GatherNeedSpec need)
    {
        if (policy?.ReadyOf is null) return true;
        try
        {
            return policy.ReadyOf(need);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>注册表 → 生产者适配（loc 反转：域 → location → 实现）。</summary>
    private sealed class RegistryProducer : IGatherProducer
    {
        private readonly GatherRegistry _registry;

        internal RegistryProducer(GatherRegistry registry) => _registry = registry;

        public Task<object?> ProduceAsync(GatherNeedSpec need, CancellationToken ct)
            => _registry.Producer(_registry.LocationOf(need.Domain))(need, ct);
    }

    private static GatherNeedSpec? FindNeed(IReadOnlyList<GatherNeedSpec> needs, string domain)
    {
        foreach (var need in needs)
        {
            if (string.Equals(need.Domain, domain, StringComparison.Ordinal))
            {
                return need;
            }
        }

        return null;
    }

    /// <summary>
    /// 阶段图拓扑序（**唯一排序实现**）：缺 deps 顶点 / 成环 ⇒ 抛（装配期判据，禁运行期半途）。
    /// </summary>
    public static IReadOnlyList<GatherStageSpec> OrderStages(GatherViewSpec view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var byName = new Dictionary<string, GatherStageSpec>(StringComparer.Ordinal);
        var indegree = new Dictionary<string, int>(StringComparer.Ordinal);
        var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var stage in view.Stages)
        {
            byName[stage.Name] = stage;
            indegree.TryAdd(stage.Name, 0);
            dependents.TryAdd(stage.Name, new List<string>());
        }

        foreach (var stage in view.Stages)
        {
            foreach (var dep in stage.Deps)
            {
                if (!byName.ContainsKey(dep))
                {
                    throw new GatherClosureViolationException(
                        $"视图 '{view.View}' 的阶段 '{stage.Name}' 依赖未声明阶段 '{dep}'（deps 只能指向已声明 stage）");
                }

                indegree[stage.Name]++;
                dependents[dep].Add(stage.Name);
            }
        }

        var ready = new List<string>();
        foreach (var stage in view.Stages)
        {
            if (indegree[stage.Name] == 0)
            {
                ready.Add(stage.Name);
            }
        }

        var ordered = new List<GatherStageSpec>(view.Stages.Count);
        while (ready.Count > 0)
        {
            var name = ready[0];
            ready.RemoveAt(0);
            ordered.Add(byName[name]);

            foreach (var next in dependents[name])
            {
                indegree[next]--;
                if (indegree[next] == 0)
                {
                    ready.Add(next);
                }
            }
        }

        if (ordered.Count != view.Stages.Count)
        {
            throw new GatherClosureViolationException($"视图 '{view.View}' 的阶段图存在环（拓扑不可解）");
        }

        return ordered;
    }
}
