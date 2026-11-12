#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace FrontEndDriven.Initial.RenderPipeline;

/// <summary>
/// 重渲染 scope 的补偿来源（写进日志与入队 reason，便于按来源统计成败）。
/// </summary>
public enum RenderScopeCompensationKind
{
    /// <summary>事件自带 scope，无需补偿。</summary>
    None,

    /// <summary>已注册补偿器给出的候选 scope。</summary>
    Compensator,

    /// <summary>同一 source 最近一次成功渲染的 scope（时间窗内，唯一候选）。</summary>
    RecentSourceScope,

    /// <summary>全部补偿失败后的一次有界全量重渲染（显式归因，非「无因全量」）。</summary>
    FullFallback
}

/// <summary>scope 解析结果。<see cref="Resolved"/> 为 false 表示必须走「显式失败上报」，不得静默跳过。</summary>
public readonly record struct RenderScopeResolution(
    bool Resolved,
    string Scope,
    RenderScopeCompensationKind Kind,
    string? Source);

/// <summary>
/// 可插拔补偿器：返回非空 scope 表示补偿成功；返回 null/空白表示本轮不可补偿。
/// <para>契约：禁止返回空串冒充成功（空串=全量，会把「未解析」再次变成「无因全量」）。</para>
/// </summary>
public interface IRenderScopeCompensator
{
    string? TryCompensate(string? source);
}

/// <summary>
/// 「scope 失效 → 补偿重判」的通用回路（唯一实现，供所有重渲染触发点复用）。
/// <para>背景：<c>FunctionExecuted</c> 事件的 scope 曾长期为空（绑定层算出的 scope 未下发），
/// 旧实现在空 scope 上<b>只记账并抑制</b>，于是「参数已保存 → 不重绘 → 像素恒不变」。
/// 本回路把空 scope 拆成三种结局：①有人能给出候选 scope ⇒ 按候选重渲染；
/// ②无人能给出 ⇒ 有界全量兜底一次（显式归因）；③连兜底额度都用尽 ⇒ 显式失败上报。</para>
/// <para>线程：全部字段并发安全；<see cref="Resolve"/> 在 UI 排空回调内调用。</para>
/// </summary>
public sealed class RenderScopeCompensation
{
    /// <summary>最近 scope 记忆的有效期：超时即视为「没有候选」，避免拿陈旧 scope 误刷。</summary>
    public static readonly TimeSpan DefaultRecentWindow = TimeSpan.FromSeconds(30);

    /// <summary>同一 source 的全量兜底最小间隔：有界，防止每个空 scope 事件都触发整窗重绘。</summary>
    public static readonly TimeSpan DefaultFullFallbackWindow = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, RecentScope> _recentBySource =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, long> _fullFallbackLastTick =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly List<IRenderScopeCompensator> _compensators = new();
    private readonly object _compensatorLock = new();

    private readonly TimeSpan _recentWindow;
    private readonly TimeSpan _fullFallbackWindow;

    public RenderScopeCompensation()
        : this(DefaultRecentWindow, DefaultFullFallbackWindow)
    {
    }

    public RenderScopeCompensation(TimeSpan recentWindow, TimeSpan fullFallbackWindow)
    {
        _recentWindow = recentWindow > TimeSpan.Zero ? recentWindow : DefaultRecentWindow;
        _fullFallbackWindow = fullFallbackWindow > TimeSpan.Zero ? fullFallbackWindow : DefaultFullFallbackWindow;
    }

    /// <summary>进程级唯一实例（重渲染触发点共用同一份记忆与额度）。</summary>
    public static RenderScopeCompensation Instance { get; } = new();

    /// <summary>注册额外补偿器（后注册优先）。业务侧只在确知映射时注册，不在调用点写 if。</summary>
    public void Register(IRenderScopeCompensator compensator)
    {
        if (compensator is null) throw new ArgumentNullException(nameof(compensator));
        lock (_compensatorLock) _compensators.Add(compensator);
    }

    /// <summary>
    /// 记录一次「已按某 scope 成功入队」：作为后续同 source 空 scope 的候选来源。
    /// <para>只在 scope 非空时记录；空 scope 会污染候选，必须拒绝。</para>
    /// </summary>
    public void ObserveRendered(string? scope, string? source)
    {
        if (string.IsNullOrWhiteSpace(scope) || string.IsNullOrWhiteSpace(source)) return;
        _recentBySource[source!] = new RecentScope(scope!, Environment.TickCount64);
    }

    /// <summary>
    /// scope 重判：事件 scope → 已注册补偿器 → 同 source 最近 scope（窗内）。
    /// 全部失败返回 <see cref="RenderScopeResolution.Resolved"/>=false，由调用方显式上报。
    /// </summary>
    public RenderScopeResolution Resolve(string? eventScope, string? source)
    {
        if (!string.IsNullOrWhiteSpace(eventScope))
            return new RenderScopeResolution(true, eventScope!, RenderScopeCompensationKind.None, source);

        if (string.IsNullOrWhiteSpace(source))
            return new RenderScopeResolution(false, string.Empty, RenderScopeCompensationKind.None, source);

        IRenderScopeCompensator[] snapshot;
        lock (_compensatorLock) snapshot = _compensators.ToArray();
        for (var i = snapshot.Length - 1; i >= 0; i--)
        {
            var candidate = snapshot[i].TryCompensate(source);
            if (!string.IsNullOrWhiteSpace(candidate))
                return new RenderScopeResolution(true, candidate!, RenderScopeCompensationKind.Compensator, source);
        }

        if (_recentBySource.TryGetValue(source!, out var recent) &&
            Environment.TickCount64 - recent.Tick <= (long)_recentWindow.TotalMilliseconds)
        {
            return new RenderScopeResolution(true, recent.Scope, RenderScopeCompensationKind.RecentSourceScope, source);
        }

        return new RenderScopeResolution(false, string.Empty, RenderScopeCompensationKind.None, source);
    }

    /// <summary>
    /// 申请一次全量兜底额度（同 source 每个窗口最多一次）。返回值=true 才允许入队空 scope 全量。
    /// </summary>
    public bool TryBeginFullFallback(string? source)
    {
        var key = string.IsNullOrWhiteSpace(source) ? "(unknown)" : source!;
        var now = Environment.TickCount64;
        var windowMs = (long)_fullFallbackWindow.TotalMilliseconds;

        while (true)
        {
            if (_fullFallbackLastTick.TryGetValue(key, out var last) && now - last < windowMs)
                return false;

            if (_fullFallbackLastTick.TryAdd(key, now)) return true;
            if (_fullFallbackLastTick.TryUpdate(key, now, last)) return true;
        }
    }

    /// <summary>测试用：清空记忆与额度（生产路径不调用）。</summary>
    internal void ResetForTests()
    {
        _recentBySource.Clear();
        _fullFallbackLastTick.Clear();
        lock (_compensatorLock) _compensators.Clear();
    }

    private readonly record struct RecentScope(string Scope, long Tick);
}
