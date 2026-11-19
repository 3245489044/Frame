#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace ContractFramework.Facts;

/// <summary>事实写入策略：由写者显式声明，禁止隐式「后写覆盖前写」。</summary>
public enum FactWritePolicy
{
    /// <summary>首次声明。已有值且写者不同 ⇒ 冲突，不写入。</summary>
    Declare = 0,

    /// <summary>显式覆盖。记录前任写者与代数，覆盖本身成为可判定事实。</summary>
    Override = 1,
}

/// <summary>一次写入的结果。任何非 Accepted 结果都携带有意义，不得被静默忽略。</summary>
public enum FactWriteResult
{
    Accepted = 0,
    /// <summary>同一写者重复写入同值（幂等短路）。</summary>
    Duplicate = 1,
    /// <summary>显式覆盖成功，前任已记录。</summary>
    Superseded = 2,
    /// <summary>不同写者未经 Override 声明试图写入 ⇒ 冲突，原值保持不变。</summary>
    Conflict = 3,
}

/// <summary>事实来源（谁写的、覆盖了谁、第几代）。</summary>
public readonly record struct FactProvenance(string Writer, string? Predecessor, int Generation)
{
    public static readonly FactProvenance Empty = new("-", null, 0);
}

/// <summary>事实槽的冲突读出面（供注册表统一投影，不暴露写能力）。</summary>
internal interface IFactConflictView
{
    void AddConflict(string writer, string owner);
    IReadOnlyList<string> Conflicts { get; }
}

/// <summary>
/// 单一写者事实槽：一个事实键在同一进程内只能有一个权威写者。
/// <para>为什么需要：本次失败中 <c>composition.mode</c> 被 WinForms 装配器（EngineComposition）
/// 与 HTML runtime（None）写同一个键，后写静默覆盖前写，导致 tier 从 T4 钳到 T0。
/// 本槽把「谁有权写」变成结构化约束：冲突自动留账，覆盖必须显式声明且可追溯。</para>
/// <para>线程安全：写入、读值与冲突记账同一把锁；值不可变，读出即快照。</para>
/// </summary>
public sealed class FactSlot<T> : IFactConflictView
{
    private readonly object _gate = new();
    private readonly List<string> _conflicts = new();
    private T _value = default!;
    private FactProvenance _provenance = FactProvenance.Empty;
    private bool _hasValue;

    public FactSlot(string key)
        => Key = string.IsNullOrWhiteSpace(key) ? throw new ArgumentNullException(nameof(key)) : key;

    /// <summary>事实键（诊断中用于定位冲突槽）。</summary>
    public string Key { get; }

    /// <summary>当前值。冷槽返回 default，用 <see cref="HasValue"/> 区分「有值且为 default」。</summary>
    public T Value
    {
        get { lock (_gate) { return _value; } }
    }

    public bool HasValue
    {
        get { lock (_gate) { return _hasValue; } }
    }

    public FactProvenance Provenance
    {
        get { lock (_gate) { return _provenance; } }
    }

    /// <summary>只读观察当前值；冷槽返回 default，不产生写入也不产生冲突。</summary>
    public T Observe() => Value;

    /// <summary>
    /// 按策略写入。未声明 Override 的第二写者会被拒绝并**自动留账**，原值保持不变。
    /// </summary>
    public FactWriteResult Write(string writer, T value, FactWritePolicy policy = FactWritePolicy.Declare)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(writer);

        lock (_gate)
        {
            if (!_hasValue)
            {
                _value = value;
                _provenance = new FactProvenance(writer, null, 1);
                _hasValue = true;
                return FactWriteResult.Accepted;
            }

            var sameWriter = string.Equals(_provenance.Writer, writer, StringComparison.Ordinal);
            if (sameWriter && EqualityComparer<T>.Default.Equals(_value, value))
            {
                return FactWriteResult.Duplicate;
            }

            if (policy == FactWritePolicy.Override)
            {
                var predecessor = sameWriter ? _provenance.Predecessor : _provenance.Writer;
                _value = value;
                _provenance = new FactProvenance(writer, predecessor, _provenance.Generation + 1);
                return FactWriteResult.Superseded;
            }

            _conflicts.Add(
                $"writer='{writer}' 试图写入由 '{_provenance.Writer}' 拥有的事实槽 '{Key}'（未声明 Override）");
            return FactWriteResult.Conflict;
        }
    }

    /// <summary>冷槽便捷写入：语义等价于 <see cref="Write"/> 的 Declare 策略。</summary>
    public FactWriteResult TryDeclare(string writer, T value) => Write(writer, value, FactWritePolicy.Declare);

    void IFactConflictView.AddConflict(string writer, string owner)
    {
        lock (_gate)
        {
            _conflicts.Add($"writer='{writer}' 试图写入由 '{owner}' 拥有的事实槽 '{Key}'（未声明 Override）");
        }
    }

    IReadOnlyList<string> IFactConflictView.Conflicts
    {
        get { lock (_gate) { return _conflicts.ToArray(); } }
    }
}

/// <summary>按事实键管理槽的注册表；导出冲突快照供启动自检/门禁消费。</summary>
public sealed class FactSlotRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, IFactConflictView> _slots = new(StringComparer.Ordinal);

    /// <summary>取得（或创建）一个槽。键相同必得同一实例。</summary>
    public FactSlot<T> Slot<T>(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            if (_slots.TryGetValue(key, out var existing))
            {
                if (existing is FactSlot<T> typed) return typed;
                throw new InvalidOperationException(
                    $"事实槽类型冲突：key='{key}' 已注册为 {existing.GetType().Name}，不能再用 {typeof(T).Name} 取用。");
            }

            var created = new FactSlot<T>(key);
            _slots.Add(key, created);
            return created;
        }
    }

    /// <summary>存在冲突的槽集合（键 → 冲突明细）。空集 = 事实源干净。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Conflicts()
    {
        lock (_gate)
        {
            return _slots
                .Select(pair => new { pair.Key, Items = pair.Value.Conflicts })
                .Where(x => x.Items.Count > 0)
                .ToDictionary(x => x.Key, x => x.Items, StringComparer.Ordinal);
        }
    }

    /// <summary>全部槽键（诊断枚举用）。</summary>
    public IReadOnlyList<string> Keys
    {
        get { lock (_gate) { return _slots.Keys.ToArray(); } }
    }
}
