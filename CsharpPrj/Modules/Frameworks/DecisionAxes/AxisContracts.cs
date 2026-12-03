#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.DecisionAxes;

/// <summary>
/// 决策事实（可枚举键值对；策略只读本对象，不读外部属性）。
/// <para>不可变：<see cref="With"/> 返回副本；同一拍内的判定不会看到半更新的输入。</para>
/// </summary>
public sealed class AxisFacts
{
    private readonly Dictionary<string, string> _values;

    private AxisFacts(Dictionary<string, string> values) => _values = values;

    /// <summary>空事实。</summary>
    public static AxisFacts Empty { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>追加/覆盖一个事实值（返回副本）。</summary>
    /// <param name="key">事实键。</param>
    /// <param name="value">事实值。</param>
    public AxisFacts With(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("事实键不能为空", nameof(key));
        }

        var copy = new Dictionary<string, string>(_values, StringComparer.Ordinal) { [key] = value };
        return new AxisFacts(copy);
    }

    /// <summary>取事实值；缺失 ⇒ false（禁静默默认值）。</summary>
    /// <param name="key">事实键。</param>
    /// <param name="value">事实值。</param>
    public bool TryGet(string key, out string value) => _values.TryGetValue(key, out value!);

    /// <summary>事实键集合（诊断用）。</summary>
    public IReadOnlyCollection<string> Keys => _values.Keys;
}

/// <summary>
/// 三轴决策结果：身份（是什么）/ 需求（本拍要不要）/ 原因（受控原因，单源）。
/// <para>注意：<see cref="Demand"/> 与 <see cref="Identity"/> 是不同类型参数，
/// 调用方不能把其中一个当另一个用。</para>
/// </summary>
/// <param name="Identity">身份轴结果。</param>
/// <param name="Demand">需求轴结果。</param>
/// <param name="Reason">受控原因码（策略产出，投影层不得覆写）。</param>
public readonly record struct AxisDecision<TIdentity, TDemand>(TIdentity Identity, TDemand Demand, string Reason);

/// <summary>三轴策略（产出一份决策，三轴同时给出）。</summary>
/// <typeparam name="TIdentity">身份轴类型。</typeparam>
/// <typeparam name="TDemand">需求轴类型。</typeparam>
public interface IAxisPolicy<TIdentity, TDemand>
{
    /// <summary>依据事实产出三轴决策。</summary>
    /// <param name="facts">决策事实。</param>
    AxisDecision<TIdentity, TDemand> Decide(AxisFacts facts);
}

/// <summary>
/// 推进策略：**只接受身份类型**。
/// <para>为什么单独一个接口：把「本拍要不要（需求）」从推进判定的类型面上移除，
/// 需求轴在语言层面无法劫持推进（2026-12-03 复发 R6 的结构修法）。</para>
/// </summary>
/// <typeparam name="TIdentity">身份轴类型。</typeparam>
public interface IAdvancePolicy<in TIdentity>
{
    /// <summary>是否需要推进（只读身份轴）。</summary>
    /// <param name="identity">身份轴结果。</param>
    bool ShouldAdvance(TIdentity identity);
}
