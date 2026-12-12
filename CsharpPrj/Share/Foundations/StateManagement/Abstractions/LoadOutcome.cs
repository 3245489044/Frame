#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Modules.Threading;

namespace Share.StateManagement;

/// <summary>
/// 加载相位（**受控词表**）：一次 <c>load</c> 的全部状态只在这四个相位内推进；
/// <see cref="Completed"/> 是「四相位全部通过」的哨兵值，不是第五个相位。
/// <para>相位契约（分析文档 §12.3）：Resolve / Render 为 fatal；PostLoad 逐条 fatal|optional；
/// Verify 永不否决加载（只降级可见化）。</para>
/// </summary>
public enum LoadPhase
{
    /// <summary>配置解析 + 宿主寻址 + scope 路由。</summary>
    Resolve = 0,

    /// <summary>ECS 事务渲染 + 物理挂载（原子提交/回滚）。</summary>
    Render = 1,

    /// <summary>声明式启动命令（initCommands / onAfterLoad）+ HTML 装配。</summary>
    PostLoad = 2,

    /// <summary>就绪矩阵断言（含交互面）。</summary>
    Verify = 3,

    /// <summary>哨兵：全部相位通过（成功终态）。</summary>
    Completed = 4,

    /// <summary>逃生舱：异常/取消在相位之外被拦下（不得用于成功判定）。</summary>
    Unknown = 5,
}

/// <summary>
/// 加载失败/降级原因（**受控词表**）：归因的唯一可判载体。
/// <para>纪律：新增原因必须同时给出 <see cref="LoadOutcomeText"/> 的文案分支，
/// 未登记值按 <see cref="Unknown"/> 处理，不得静默当成功。</para>
/// </summary>
public enum LoadReasonCode
{
    /// <summary>无原因（成功）。</summary>
    None = 0,

    /// <summary>scope 未绑定宿主。</summary>
    HostUnbound,

    /// <summary>宿主控件未注册到 ControlPool。</summary>
    HostControlMissing,

    /// <summary>宿主窗口已关闭（UI 线程不可用）。</summary>
    HostClosed,

    /// <summary>配置加载失败 / 解析结果为 null。</summary>
    ConfigLoadFailed,

    /// <summary>加载器崩溃。</summary>
    ConfigLoaderCrashed,

    /// <summary>循环宿主注入被拦截。</summary>
    CycleGuardRejected,

    /// <summary>渲染未成功（结果契约给出失败项）。</summary>
    RenderFailed,

    /// <summary>afterLoad 超过预算未返回。</summary>
    PostLoadTimedOut,

    /// <summary>afterLoad 返回失败（fatal 条目）。</summary>
    PostLoadFailed,

    /// <summary>afterLoad 被取消。</summary>
    PostLoadCanceled,

    /// <summary>加载链被取消。</summary>
    Cancelled,

    /// <summary>未归类异常。</summary>
    Exception,

    /// <summary>加载成功但存在可见降级项。</summary>
    Degraded,

    /// <summary>未登记原因（不得当作成功）。</summary>
    Unknown,
}

/// <summary>
/// 一次加载的**结构化结果**（L1 单一结果契约 / L5 归因单出口）：
/// 加载链任何层都不得把它压成 <c>bool</c> 或一句自拼中文文案。
/// <para>与 <see cref="LoadResult"/> 的关系：<see cref="LoadResult.Outcome"/> 是本类型的唯一承载点，
/// 旧的 <see cref="LoadResult.Error"/> 退化为只读投影（兼容既有消费方）。</para>
/// </summary>
public sealed record LoadOutcome
{
    private static readonly IReadOnlyDictionary<string, long> NoElapsed =
        new Dictionary<string, long>(StringComparer.Ordinal);

    /// <summary>成功零降级（唯一成功常量）。</summary>
    public static readonly LoadOutcome Success = new();

    /// <summary>终态相位（<see cref="LoadPhase.Completed"/> = 成功）。</summary>
    public LoadPhase Phase { get; init; } = LoadPhase.Completed;

    /// <summary>原因码（成功 = <see cref="LoadReasonCode.None"/>）。</summary>
    public LoadReasonCode Reason { get; init; } = LoadReasonCode.None;

    /// <summary>渲染收集数（诊断投影，不参与成功判据）。</summary>
    public int CollectedCount { get; init; }

    /// <summary>渲染应用数（诊断投影）。</summary>
    public int AppliedCount { get; init; }

    /// <summary>物理挂载数（**失败时也必须保留真实值**：D8 失败清零结构事实）。</summary>
    public int MountedCount { get; init; }

    /// <summary>可见降级项（optional 条目失败/交互缺口；非致命）。</summary>
    public IReadOnlyList<string> Degraded { get; init; } = Array.Empty<string>();

    /// <summary>逐相位耗时（ms；仅实际经过的相位有键）。</summary>
    public IReadOnlyDictionary<string, long> ElapsedByPhase { get; init; } = NoElapsed;

    /// <summary>机器可读细节（异常类型/消息；不承载面向用户的整句文案）。</summary>
    public string? Detail { get; init; }

    /// <summary>成功判据 = 相位走完且无失败原因（降级不否决成功）。</summary>
    public bool Succeeded => Phase == LoadPhase.Completed && Reason is LoadReasonCode.None or LoadReasonCode.Degraded;

    /// <summary>是否带可见降级项。</summary>
    public bool HasDegraded => Degraded.Count > 0;

    /// <summary>受控判据码（如 <c>postload-timeout</c>），供日志/断言直接匹配。</summary>
    public string Code => LoadOutcomeText.Code(this);

    /// <summary>面向调用方的单一文案（唯一构造点 = <see cref="LoadOutcomeText"/>）。</summary>
    public string Describe(string scope) => LoadOutcomeText.Describe(scope, this);

    /// <summary>累加一个相位耗时（同名覆盖，保留最后一次）。</summary>
    public LoadOutcome WithElapsed(string phase, long elapsedMs)
    {
        var next = new Dictionary<string, long>(ElapsedByPhase, StringComparer.Ordinal)
        {
            [phase] = elapsedMs,
        };
        return this with { ElapsedByPhase = next };
    }

    /// <summary>登记一个降级项（不改变成败）。</summary>
    public LoadOutcome WithDegraded(string item)
        => this with { Degraded = Degraded.Append(item).ToArray(), Reason = Reason is LoadReasonCode.None ? LoadReasonCode.Degraded : Reason };
}

/// <summary>
/// 加载结局的**文案与判据码单点映射**（L5：文案构造点 = 1）。
/// 任何层不得再自拼「宿主为空/未成功」这类概括句——真因由 <see cref="LoadReasonCode"/> 给出。
/// </summary>
public static class LoadOutcomeText
{
    /// <summary>受控判据码（日志字段/断言口径；不含 scope 等易变内容）。</summary>
    public static string Code(LoadOutcome outcome) => outcome.Reason switch
    {
        LoadReasonCode.None => "ok",
        LoadReasonCode.HostUnbound => "resolve-host-unbound",
        LoadReasonCode.HostControlMissing => "resolve-host-control-missing",
        LoadReasonCode.HostClosed => "resolve-host-closed",
        LoadReasonCode.ConfigLoadFailed => "resolve-config-load-failed",
        LoadReasonCode.ConfigLoaderCrashed => "resolve-config-loader-crashed",
        LoadReasonCode.CycleGuardRejected => "resolve-cycle-guard",
        LoadReasonCode.RenderFailed => "render-failed",
        LoadReasonCode.PostLoadTimedOut => "postload-timeout",
        LoadReasonCode.PostLoadFailed => "postload-failed",
        LoadReasonCode.PostLoadCanceled => "postload-canceled",
        LoadReasonCode.Cancelled => "cancelled",
        LoadReasonCode.Exception => "exception",
        LoadReasonCode.Degraded => "degraded",
        _ => "unknown",
    };

    /// <summary>唯一文案构造点：判据码 + 相位 + 细节（不再由服务层各自叙述）。</summary>
    public static string Describe(string scope, LoadOutcome outcome)
    {
        var code = Code(outcome);
        if (outcome.Succeeded)
        {
            return outcome.HasDegraded
                ? $"scope '{scope}' 已加载（{code}）：{string.Join("; ", outcome.Degraded)}"
                : $"scope '{scope}' 已加载（mounted={outcome.MountedCount}）";
        }

        var headline = $"scope '{scope}' 加载失败（{code}，phase={outcome.Phase.ToString().ToLowerInvariant()}）";
        return string.IsNullOrWhiteSpace(outcome.Detail) ? headline : $"{headline}: {outcome.Detail}";
    }

    /// <summary>逐相位耗时单行（"resolve=120ms|render=800ms"；空 ⇒ "-"）。</summary>
    public static string DescribeElapsed(LoadOutcome? outcome)
    {
        if (outcome is null || outcome.ElapsedByPhase.Count == 0)
            return "-";
        return string.Join("|", outcome.ElapsedByPhase.Select(pair => $"{pair.Key}={pair.Value}ms"));
    }
}

/// <summary>
/// 加载预算的**声明面**（L2 预算组合律）：数值一律取自 <see cref="UiTimeouts"/>（不新开常量族），
/// 本类型只负责把「路径和」与「批量 vs 单条」两条组合律算成**可复算的违规清单**。
/// <para>当前阶段（批 0/1）只产出清单并落日志（shadow）；批 2 才由装配期断言 enforce。</para>
/// </summary>
public sealed record LoadBudget(
    TimeSpan ResolveCap,
    TimeSpan RenderCap,
    TimeSpan PostLoadCap,
    TimeSpan PostLoadBatchCap,
    TimeSpan VerifyCap,
    TimeSpan Slack)
{
    /// <summary>取现有常量组合（数值单源 = <see cref="UiTimeouts"/>；批 2 起按相位阶梯取独立预算）。</summary>
    public static LoadBudget FromUiTimeouts() => new(
        ResolveCap: UiTimeouts.MarshalGiveUp,
        RenderCap: UiTimeouts.AfterLoad,
        PostLoadCap: UiTimeouts.AfterLoadCap,
        PostLoadBatchCap: UiTimeouts.AfterLoadBatchCap,
        VerifyCap: TimeSpan.FromMilliseconds(UiTimeouts.LoopbackProbe.TotalMilliseconds * 3),
        Slack: UiTimeouts.HandleCreate);

    /// <summary>组合律 enforce 声明位（缺省 shadow：只复算落日志；<c>FILEDRIVEN_LOAD_BUDGET_ASSERT=enforce</c> 才抛）。</summary>
    public static bool AssertEnforced => string.Equals(
        Environment.GetEnvironmentVariable("FILEDRIVEN_LOAD_BUDGET_ASSERT"), "enforce", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 取消先行量：相位预算末段先取消工作、再让等待按 giveUp 落定。
    /// <para>同刻取消 + 同刻放弃 ⇒ 「超时」与「取消」互相改写归因（UI-1 同族病灶），必须留出落定窗口。</para>
    /// </summary>
    public static readonly TimeSpan CancelLead = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// PostLoad 单条路径的**有界等待上界**：句柄强制 + n 次跨线程封送 + 回流探针重试。
    /// <para>聚拢/渲染段无上界，不在本算式内——这正是「路径和 ≤ 外层预算」需要单独断言的原因。</para>
    /// </summary>
    public static TimeSpan PostLoadPathBound(int marshalCount = 2)
        => TimeSpan.FromMilliseconds(
            UiTimeouts.HandleCreate.TotalMilliseconds
            + UiTimeouts.MarshalGiveUp.TotalMilliseconds * Math.Max(0, marshalCount)
            + UiTimeouts.LoopbackProbe.TotalMilliseconds * 3);

    /// <summary>
    /// 组合律复算（只读）：返回违规清单（空 = 合法）。
    /// <para>① 整批预算 ≥ 单条上限 + 余量（**不按条目数线性放大**：随配置条目数放大的"预算"等于没有批量上界，
    ///    真正的保护是「取消后不再发起后续条目」）；② 单条路径有界等待和 ≤ 单条上限；③ 单条 ≤ 整批；
    ///    ④ 整批 &lt; 判卡阈值（外层判卡不得先于真因）。</para>
    /// </summary>
    public IReadOnlyList<string> Violations(int marshalCount = 2)
    {
        var violations = new List<string>();

        if (PostLoadBatchCap < PostLoadCap + Slack)
        {
            violations.Add(
                $"batch-budget-zero-margin: PostLoadBatchCap={PostLoadBatchCap.TotalMilliseconds:F0}ms " +
                $"< PostLoadCap={PostLoadCap.TotalMilliseconds:F0}ms + slack={Slack.TotalMilliseconds:F0}ms");
        }

        var pathBound = PostLoadPathBound(marshalCount);
        if (pathBound > PostLoadCap)
        {
            violations.Add(
                $"path-bound-exceeds-item-cap: Σ(HandleCreate+{marshalCount}×MarshalGiveUp+3×LoopbackProbe)=" +
                $"{pathBound.TotalMilliseconds:F0}ms > PostLoadCap={PostLoadCap.TotalMilliseconds:F0}ms");
        }

        if (PostLoadCap > PostLoadBatchCap)
        {
            violations.Add(
                $"item-cap-exceeds-batch-cap: PostLoadCap={PostLoadCap.TotalMilliseconds:F0}ms " +
                $"> PostLoadBatchCap={PostLoadBatchCap.TotalMilliseconds:F0}ms");
        }

        if (PostLoadBatchCap >= UiTimeouts.CommandHang)
        {
            violations.Add(
                $"batch-cap-not-below-hang: PostLoadBatchCap={PostLoadBatchCap.TotalMilliseconds:F0}ms " +
                $">= CommandHang={UiTimeouts.CommandHang.TotalMilliseconds:F0}ms");
        }

        return violations;
    }
}

/// <summary>
/// 一次加载的**会话对象**（§12.1 目标态种子）：持有取消令牌、预算、阶段轨迹，
/// 以 <see cref="AsyncLocal{T}"/> 随异步上下文流动，供加载链内任意深度（含 Agent 侧渲染函数）读取，
/// 消除「令牌到不了加载链底」与「超时后无法定位到具体段」两个缺陷（D1 / D13 / D21）。
/// <para>纪律：只读消费；<see cref="Begin"/> 的唯一调用点 = 加载入口（ConfigLoadRenderService），
/// 其余层不得另起会话（否则阶段轨迹分裂）。</para>
/// </summary>
public sealed class LoadSession : IDisposable
{
    private static readonly AsyncLocal<LoadSession?> Ambient = new();

    private readonly LoadSession? _previous;
    private readonly List<KeyValuePair<string, long>> _stages;
    private readonly object _gate;

    private LoadSession(string scope, string configPath, CancellationToken token, TimeSpan budget,
        LoadSession? previous, List<KeyValuePair<string, long>>? sharedStages = null, object? sharedGate = null)
    {
        Scope = scope;
        ConfigPath = configPath;
        Token = token;
        Budget = budget;
        _previous = previous;
        // 子会话共享父会话的阶段账本（相位预算收窄时不得截断「最后完成段」轨迹）。
        _stages = sharedStages ?? new List<KeyValuePair<string, long>>();
        _gate = sharedGate ?? new object();
    }

    /// <summary>当前异步上下文的加载会话（不在加载链内 = null）。</summary>
    public static LoadSession? Current => Ambient.Value;

    /// <summary>当前会话令牌；不在加载链内返回 <see cref="CancellationToken.None"/>（供旧调用点零改动过渡）。</summary>
    public static CancellationToken CurrentToken => Ambient.Value?.Token ?? CancellationToken.None;

    /// <summary>所属 scope。</summary>
    public string Scope { get; }

    /// <summary>配置文件路径。</summary>
    public string ConfigPath { get; }

    /// <summary>本次加载的取消令牌（外部 ct 贯通点）。</summary>
    public CancellationToken Token { get; }

    /// <summary>本次加载预算（PostLoad 单条上限）。</summary>
    public TimeSpan Budget { get; }

    /// <summary>开始时刻（UTC）。</summary>
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    /// <summary>进入加载会话（返回的实例必须 Dispose；嵌套时继承父会话账本并恢复上一层）。</summary>
    public static LoadSession Begin(string scope, string configPath, CancellationToken token, TimeSpan budget)
    {
        var previous = Ambient.Value;
        var session = new LoadSession(scope, configPath, token, budget, previous,
            previous?._stages, previous?._gate);
        Ambient.Value = session;
        return session;
    }

    /// <summary>全局最后阶段（**单一写点 = <see cref="Stage"/>**；看门狗据此判定挂起位置）。</summary>
    public static string? LastStage => Volatile.Read(ref _lastStage);

    /// <summary>最后阶段的单调时基（<see cref="NowMs"/> 口径，与 <see cref="LastStage"/> 同写点）。</summary>
    public static long LastStageAtMs => Volatile.Read(ref _lastStageAtMs);

    private static readonly long ClockStart = System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>单调毫秒时基（Stopwatch 口径；看门狗/耗时比较共用，禁墙钟）。</summary>
    public static long NowMs
        => (long)System.Diagnostics.Stopwatch.GetElapsedTime(ClockStart).TotalMilliseconds;

    /// <summary>记录一个**已完成**阶段的耗时（同名覆盖；不在会话内 = 无操作）。
    /// <para>同时更新全局 <see cref="LastStage"/>：交互路径无 <see cref="CurrentToken"/> 时，
    /// 看门狗仍能读到「最后进入/完成的阶段」。</para></summary>
    public static void Stage(string name, long elapsedMs)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        Volatile.Write(ref _lastStage, name);
        Volatile.Write(ref _lastStageAtMs, NowMs);
        Ambient.Value?.Record(name, elapsedMs);
    }

    private static string? _lastStage;
    private static long _lastStageAtMs;

    /// <summary>阶段轨迹快照（"attach=120ms|bootstrap=812ms"；空 ⇒ "-"）。</summary>
    public static string DescribeStages() => Ambient.Value?.Snapshot() ?? "-";

    private void Record(string name, long elapsedMs)
    {
        lock (_gate)
        {
            for (var i = 0; i < _stages.Count; i++)
            {
                if (string.Equals(_stages[i].Key, name, StringComparison.Ordinal))
                {
                    _stages[i] = new KeyValuePair<string, long>(name, elapsedMs);
                    return;
                }
            }

            _stages.Add(new KeyValuePair<string, long>(name, elapsedMs));
        }
    }

    private string Snapshot()
    {
        lock (_gate)
        {
            return _stages.Count == 0
                ? "-"
                : string.Join("|", _stages.Select(pair => $"{pair.Key}={pair.Value}ms"));
        }
    }

    /// <summary>恢复上一层会话。</summary>
    public void Dispose() => Ambient.Value = _previous;
}
