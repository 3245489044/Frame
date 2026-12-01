using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

namespace Modules.Governance.Policy;

/// <summary>
/// 策略未命中（**显式失败**）：查表是「分类 → 策略」的单一归约，未命中不得以默认值冒充命中。
/// </summary>
public sealed class PolicyNotResolvedException : Exception
{
    public PolicyNotResolvedException(object? key)
        : base($"策略表未命中：key = {Format(key)}（未命中是事实，不得静默默认成功）。")
        => Key = key;

    /// <summary>未命中的键（诊断用）。</summary>
    public object? Key { get; }

    private static string Format(object? key) => key switch
    {
        null => "<null>",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => key.ToString() ?? "<unrenderable>",
    };
}

/// <summary>
/// 通用策略表（**唯一归约**）：分类键 → 策略，未命中显式失败。
/// <para>与既有 <c>Regulation</c> 的分工：后者是压力/收敛策略的数值内核，不是「分类 → 策略」查表；
/// 本契约只承载策略值快照，不解释键与策略语义（零领域词）。</para>
/// <para>纪律：① 一个策略族只有一个表实例（禁各切面自建第二份策略快照）；
/// ② 未命中必须走 <see cref="Resolve"/> 的显式失败，不得返回 default 充当命中；
/// ③ 表是**只读快照**（装配期构建，运行期只读）。</para>
/// </summary>
/// <typeparam name="TKey">分类键（非空）。</typeparam>
/// <typeparam name="TPolicy">策略载荷（记录体）。</typeparam>
public interface IPolicyTable<TKey, TPolicy>
{
    /// <summary>条目数（0 = 空表；空表对任何键都不命中）。</summary>
    int Count { get; }

    /// <summary>全部键（只读；供装配校验与诊断枚举）。</summary>
    IReadOnlyCollection<TKey> Keys { get; }

    /// <summary>宽松查表（未命中 ⇒ false + default；调用方必须显式处理未命中）。</summary>
    bool TryResolve(TKey key, out TPolicy policy);

    /// <summary>严格查表：未命中 ⇒ <see cref="PolicyNotResolvedException"/>。</summary>
    TPolicy Resolve(TKey key);
}

/// <summary>
/// 不可变策略表（唯一实现）：构造即冻结，重复键 fail-fast。
/// <para>刻意不提供「运行期新增条目」入口：策略是装配期声明，运行期变更会制造第二真源。</para>
/// </summary>
public sealed class PolicyTable<TKey, TPolicy> : IPolicyTable<TKey, TPolicy>
    where TKey : notnull
{
    private readonly Dictionary<TKey, TPolicy> _entries;

    /// <param name="entries">条目（键重复 ⇒ 抛；空表合法但任何查询都未命中）。</param>
    public PolicyTable(IEnumerable<KeyValuePair<TKey, TPolicy>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _entries = new Dictionary<TKey, TPolicy>();
        foreach (var pair in entries)
        {
            if (!_entries.TryAdd(pair.Key, pair.Value))
            {
                throw new ArgumentException(
                    $"策略表键重复：{Format(pair.Key)}（同一分类只允许一条策略）。", nameof(entries));
            }
        }

        Keys = new ReadOnlyCollection<TKey>(new List<TKey>(_entries.Keys));
    }

    /// <summary>空表（对任何键都不命中；供未装配显式形态）。</summary>
    public static PolicyTable<TKey, TPolicy> Empty { get; }
        = new(Array.Empty<KeyValuePair<TKey, TPolicy>>());

    public int Count => _entries.Count;

    public IReadOnlyCollection<TKey> Keys { get; }

    public bool TryResolve(TKey key, out TPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(key, nameof(key));
        return _entries.TryGetValue(key, out policy!);
    }

    public TPolicy Resolve(TKey key)
        => TryResolve(key, out var policy) ? policy : throw new PolicyNotResolvedException(key);

    private static string Format(TKey key) => key switch
    {
        null => "<null>",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => key.ToString() ?? "<unrenderable>",
    };
}
