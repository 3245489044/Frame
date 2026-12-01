#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Foundations.CommandKernel;

/// <summary>
/// 注册期重复命令 ID / 重复快捷键的处理策略。
/// <para><see cref="FailFast"/>：注册期重复即抛（编程错误）；<see cref="Replace"/>：覆盖并保留首次注册序位；
/// <see cref="FirstWins"/>：忽略后到的重复注册。</para>
/// </summary>
public enum CommandDuplicatePolicy
{
    /// <summary>重复即抛 <see cref="InvalidOperationException"/>（默认，编程错误）。</summary>
    FailFast = 0,

    /// <summary>覆盖处理器/快捷键绑定，保留首次注册序位。</summary>
    Replace = 1,

    /// <summary>忽略后到的重复注册（保留首次）。</summary>
    FirstWins = 2,
}

/// <summary>
/// 一条命令注册：命令 ID + 处理器 + 显式优先级（越小越优先）+ 快捷键（可空）。
/// <para>命令 ID 与快捷键是不同命名空间：某注册的 ID 与另一注册的快捷键相同是合法的，
/// 派发期表现为「多命中」，由 <see cref="CommandRegistryKernel{TKey,THandler}"/> 按优先级择优。</para>
/// </summary>
public readonly record struct CommandRegistration<TKey, THandler>(
    TKey Key,
    THandler Handler,
    int Order = 0,
    IReadOnlyList<TKey>? Shortcuts = null)
    where TKey : notnull;

/// <summary>
/// 派发结果：是否命中、择优后的命中键与处理器、全部命中键、是否发生多命中。
/// </summary>
public readonly record struct CommandDispatchResult<TKey, THandler>(
    bool Found,
    TKey? Winner,
    THandler Handler,
    IReadOnlyList<TKey> Matched,
    bool MultiMatch)
    where TKey : notnull;

/// <summary>
/// 命令注册内核的可观测诊断：注册数 / 未知派发数 / 多命中数 / 各命令命中次数。
/// <para>计数为线程安全；多命中不抛，只在此累加，供调用方上报。</para>
/// </summary>
public sealed class CommandRegistryDiagnostics<TKey>
    where TKey : notnull
{
    private readonly object _gate = new();
    private readonly Dictionary<TKey, int> _hits = new();
    private int _registered;
    private int _unknown;
    private int _multiMatch;

    /// <summary>当前注册数。</summary>
    public int RegisteredCount
    {
        get { lock (_gate) return _registered; }
    }

    /// <summary>派发未命中次数。</summary>
    public int UnknownCount
    {
        get { lock (_gate) return _unknown; }
    }

    /// <summary>派发多命中次数（已按优先级择优，不放任抛）。</summary>
    public int MultiMatchCount
    {
        get { lock (_gate) return _multiMatch; }
    }

    /// <summary>各命令命中次数快照。</summary>
    public IReadOnlyDictionary<TKey, int> HitCounts
    {
        get { lock (_gate) return new Dictionary<TKey, int>(_hits); }
    }

    internal void SetRegistered(int count)
    {
        lock (_gate) _registered = count;
    }

    internal void RecordUnknown()
    {
        lock (_gate) _unknown++;
    }

    internal void RecordMultiMatch()
    {
        lock (_gate) _multiMatch++;
    }

    internal void RecordHit(TKey key)
    {
        lock (_gate)
        {
            _hits.TryGetValue(key, out var count);
            _hits[key] = count + 1;
        }
    }
}

/// <summary>
/// 命令注册内核（BCL-only，唯一机制）：保序注册、快捷键、allowlist、两相冲突策略、派发与诊断。
/// <para><b>注册期</b>：重复命令 ID / 重复快捷键按 <see cref="CommandDuplicatePolicy"/> 处理，默认 <see cref="CommandDuplicatePolicy.FailFast"/> 抛。</para>
/// <para><b>派发期</b>：永不抛。多命中按 <see cref="CommandRegistration{TKey,THandler}.Order"/> 升序择优（同序取先注册），
/// 并累加 <see cref="CommandRegistryDiagnostics{TKey}.MultiMatchCount"/> 供上报。</para>
/// <para>只做机制：不写库、不渲染、不含命令语义；命令声明与 handler 归各消费方领域。</para>
/// </summary>
public sealed class CommandRegistryKernel<TKey, THandler>
    where TKey : notnull
{
    private sealed class Entry
    {
        public required TKey Key;
        public required THandler Handler;
        public int Order;
        public int Seq;
        public readonly List<TKey> Shortcuts = new();
    }

    private readonly object _gate = new();
    private readonly IEqualityComparer<TKey> _comparer;
    private readonly string _separator;
    private readonly Dictionary<TKey, Entry> _byKey;
    private readonly Dictionary<TKey, Entry> _byShortcut;
    private readonly List<Entry> _ordered = new();
    private readonly List<TKey> _shortcutOrder = new();
    private int _seq;

    public CommandRegistryKernel(IEqualityComparer<TKey>? comparer = null, string allowlistSeparator = " | ")
    {
        _comparer = comparer ?? EqualityComparer<TKey>.Default;
        _separator = allowlistSeparator ?? " | ";
        _byKey = new Dictionary<TKey, Entry>(_comparer);
        _byShortcut = new Dictionary<TKey, Entry>(_comparer);
    }

    /// <summary>可观测诊断（注册数/未知数/多命中数/命中次数）。</summary>
    public CommandRegistryDiagnostics<TKey> Diagnostics { get; } = new();

    /// <summary>注册序快照。</summary>
    public IReadOnlyList<TKey> Keys
    {
        get { lock (_gate) return _ordered.Select(static e => e.Key).ToArray(); }
    }

    /// <summary>快捷键注册序快照。</summary>
    public IReadOnlyList<TKey> Shortcuts
    {
        get { lock (_gate) return _shortcutOrder.ToArray(); }
    }

    /// <summary>由命令 ID 派生的允许清单（诊断文案单一来源）。</summary>
    public string Allowlist
    {
        get { lock (_gate) return string.Join(_separator, _ordered.Select(static e => e.Key)); }
    }

    /// <summary>
    /// 注册一条命令。
    /// <para>注册期重复：<see cref="CommandDuplicatePolicy.FailFast"/> 抛 <see cref="InvalidOperationException"/>；
    /// <see cref="CommandDuplicatePolicy.Replace"/> 覆盖处理器（保留首次序位与快捷键）；
    /// <see cref="CommandDuplicatePolicy.FirstWins"/> 忽略后到者。</para>
    /// </summary>
    public void Register(
        CommandRegistration<TKey, THandler> registration,
        CommandDuplicatePolicy policy = CommandDuplicatePolicy.FailFast)
    {
        if (registration.Key is null)
            throw new ArgumentNullException(nameof(registration), "command.key-null");
        if (registration.Handler is null)
            throw new ArgumentNullException(nameof(registration), "command.handler-null");

        lock (_gate)
        {
            if (_byKey.TryGetValue(registration.Key, out var existing))
            {
                switch (policy)
                {
                    case CommandDuplicatePolicy.FailFast:
                        throw new InvalidOperationException($"command.duplicate-key: {registration.Key}");
                    case CommandDuplicatePolicy.FirstWins:
                        return;
                    case CommandDuplicatePolicy.Replace:
                        existing.Handler = registration.Handler;
                        existing.Order = registration.Order;
                        Diagnostics.SetRegistered(_ordered.Count);
                        return;
                }
            }

            var shortcuts = registration.Shortcuts;
            if (shortcuts is { Count: > 0 })
            {
                // 注册期校验：同一注册内快捷键自重复；跨注册快捷键冲突。
                var seen = new HashSet<TKey>(_comparer);
                foreach (var shortcut in shortcuts)
                {
                    if (shortcut is null)
                        throw new ArgumentException("command.null-shortcut", nameof(registration));
                    if (!seen.Add(shortcut))
                    {
                        if (policy == CommandDuplicatePolicy.FailFast)
                            throw new InvalidOperationException($"command.duplicate-shortcut: {shortcut}");
                        continue;
                    }

                    if (_byShortcut.TryGetValue(shortcut, out var occupied)
                        && !ReferenceEquals(occupied, existing)
                        && policy == CommandDuplicatePolicy.FailFast)
                    {
                        throw new InvalidOperationException($"command.duplicate-shortcut: {shortcut}");
                    }
                }
            }

            var entry = new Entry
            {
                Key = registration.Key,
                Handler = registration.Handler,
                Order = registration.Order,
                Seq = _seq++,
            };
            _byKey[registration.Key] = entry;
            _ordered.Add(entry);

            if (shortcuts is { Count: > 0 })
            {
                var seen = new HashSet<TKey>(_comparer);
                foreach (var shortcut in shortcuts)
                {
                    if (!seen.Add(shortcut))
                        continue;

                    if (_byShortcut.TryGetValue(shortcut, out var occupied) && !ReferenceEquals(occupied, entry))
                    {
                        if (policy == CommandDuplicatePolicy.FirstWins)
                            continue;

                        // Replace：把快捷键从旧注册摘除并改绑到新注册。
                        occupied.Shortcuts.Remove(shortcut);
                    }

                    _byShortcut[shortcut] = entry;
                    entry.Shortcuts.Add(shortcut);
                    if (!_shortcutOrder.Contains(shortcut, _comparer))
                        _shortcutOrder.Add(shortcut);
                }
            }

            Diagnostics.SetRegistered(_ordered.Count);
        }
    }

    /// <summary>按命令 ID 或快捷键派发（多命中按优先级择优并计数，永不抛）。</summary>
    public bool TryResolve(TKey input, out THandler handler)
    {
        var result = Dispatch(input);
        handler = result.Handler;
        return result.Found;
    }

    /// <summary>派发并返回完整结果（命中键/命中集/是否多命中）。</summary>
    public CommandDispatchResult<TKey, THandler> Dispatch(TKey input)
    {
        if (input is null)
            throw new ArgumentNullException(nameof(input));

        lock (_gate)
        {
            var byKey = _byKey.TryGetValue(input, out var keyed) ? keyed : null;
            var byShortcut = _byShortcut.TryGetValue(input, out var keyedByShortcut) ? keyedByShortcut : null;

            var candidates = new List<Entry>(2);
            if (byKey is not null)
                candidates.Add(byKey);
            if (byShortcut is not null && !ReferenceEquals(byShortcut, byKey))
                candidates.Add(byShortcut);

            if (candidates.Count == 0)
            {
                Diagnostics.RecordUnknown();
                return new CommandDispatchResult<TKey, THandler>(
                    false, default, default!, Array.Empty<TKey>(), false);
            }

            var winner = candidates[0];
            for (var i = 1; i < candidates.Count; i++)
            {
                if (IsHigherPriority(candidates[i], winner))
                    winner = candidates[i];
            }

            var multiMatch = candidates.Count > 1;
            if (multiMatch)
                Diagnostics.RecordMultiMatch();
            Diagnostics.RecordHit(winner.Key);

            var matched = new TKey[candidates.Count];
            for (var i = 0; i < candidates.Count; i++)
                matched[i] = candidates[i].Key;

            return new CommandDispatchResult<TKey, THandler>(
                true, winner.Key, winner.Handler, matched, multiMatch);
        }
    }

    private static bool IsHigherPriority(Entry candidate, Entry current)
        => candidate.Order != current.Order
            ? candidate.Order < current.Order
            : candidate.Seq < current.Seq;
}
