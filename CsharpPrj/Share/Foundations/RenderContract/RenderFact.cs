#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Share.RenderContract;

/// <summary>
/// 事实键（L1）：事实命名空间内的不透明键（非空；点分小写约定）。
/// <para>为什么用类型而不是裸 string：键为空或空白曾让「没有事实」与「事实写丢了」不可区分。</para>
/// </summary>
public sealed record FactKey
{
    /// <summary>构造事实键。</summary>
    /// <param name="value">键值（非空；建议直接引用 <see cref="RenderFactKeys"/> 的既有键）。</param>
    /// <exception cref="ArgumentException">键为空或空白。</exception>
    public FactKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("fact.key-empty: FactKey 不得为空", nameof(value));
        }

        Value = value.Trim();
    }

    /// <summary>键值。</summary>
    public string Value { get; }

    /// <inheritdoc />
    public override string ToString() => Value;
}

/// <summary>
/// 事实作用域（L1）：账本多槽的第二维，必须是**最细归因单元**。
/// <para>历史缺陷：单槽 last-write-wins 让先发生的未收敛被后发生的 scope 结论覆盖。
/// 本类型把「作用域」变成键的一部分；同一键的不同 scope 永远不会互相覆盖。</para>
/// <para>原因分档时把原因放进 scope（如 <c>main|reason=endpoint-unmapped</c>），
/// 不要把原因拼进 <see cref="FactKey"/>（键必须稳定）。</para>
/// </summary>
public sealed record FactScope
{
    /// <summary>构造作用域。</summary>
    /// <param name="value">作用域标识（非空）。</param>
    /// <exception cref="ArgumentException">作用域为空或空白。</exception>
    public FactScope(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("fact.scope-empty: FactScope 不得为空", nameof(value));
        }

        Value = value.Trim();
    }

    /// <summary>作用域值。</summary>
    public string Value { get; }

    /// <inheritdoc />
    public override string ToString() => Value;
}

/// <summary>判据比较符（L1）：事实「多大算坏」的闭集表达；禁止把判据只写成自然语言。</summary>
public enum FactComparison
{
    /// <summary>值不得超过阈值（<c>value &gt; threshold</c> 即违约）。</summary>
    AtMost = 0,

    /// <summary>值不得低于阈值（<c>value &lt; threshold</c> 即违约）。</summary>
    AtLeast = 1,

    /// <summary>值必须等于阈值。</summary>
    Equal = 2,

    /// <summary>值必须不等于阈值。</summary>
    NotEqual = 3,
}

/// <summary>
/// 事实判据（L1）：值 + 比较符 + 阈值 + 可复述表达式。
/// <para>没有判据的事实只是计数（08 的五个数字即此缺陷）；本类型让「算不算坏」可执行、可复算。</para>
/// </summary>
public sealed record FactCriterion
{
    private FactCriterion(FactComparison comparison, double threshold, string expression)
    {
        Comparison = comparison;
        Threshold = threshold;
        Expression = expression;
    }

    /// <summary>比较符。</summary>
    public FactComparison Comparison { get; }

    /// <summary>阈值（有限数）。</summary>
    public double Threshold { get; }

    /// <summary>人可读表达式（如 <c>&lt;= 0</c>）；仅用于复述，判定只走 <see cref="Comparison"/>。</summary>
    public string Expression { get; }

    /// <summary>该值是否违反判据。</summary>
    /// <param name="value">实测值（必须有限）。</param>
    /// <exception cref="ArgumentOutOfRangeException">值非有限（NaN/Infinity）。</exception>
    public bool IsViolated(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "fact.value-nonfinite: 判据只接受有限值（测不到必须显式缺值，不得压成 0/NaN）");
        }

        return Comparison switch
        {
            FactComparison.AtMost => value > Threshold,
            FactComparison.AtLeast => value < Threshold,
            FactComparison.Equal => value != Threshold,
            FactComparison.NotEqual => value == Threshold,
            _ => throw new ArgumentOutOfRangeException(nameof(Comparison), Comparison, "判据比较符未定义。"),
        };
    }

    /// <summary>该值是否满足判据。</summary>
    /// <param name="value">实测值（必须有限）。</param>
    public bool IsSatisfied(double value) => !IsViolated(value);

    /// <summary>上界判据（<c>value &lt;= max</c> 合格）。</summary>
    /// <param name="max">上界（有限）。</param>
    /// <param name="expression">可复述表达式（缺省自动生成）。</param>
    public static FactCriterion AtMost(double max, string? expression = null)
        => new(FactComparison.AtMost, Finite(max, nameof(max)), expression ?? $"<= {Invariant(max)}");

    /// <summary>下界判据（<c>value &gt;= min</c> 合格）。</summary>
    /// <param name="min">下界（有限）。</param>
    /// <param name="expression">可复述表达式（缺省自动生成）。</param>
    public static FactCriterion AtLeast(double min, string? expression = null)
        => new(FactComparison.AtLeast, Finite(min, nameof(min)), expression ?? $">= {Invariant(min)}");

    /// <summary>等值判据。</summary>
    /// <param name="expected">期望值（有限）。</param>
    /// <param name="expression">可复述表达式（缺省自动生成）。</param>
    public static FactCriterion Equal(double expected, string? expression = null)
        => new(FactComparison.Equal, Finite(expected, nameof(expected)), expression ?? $"== {Invariant(expected)}");

    /// <summary>不等判据。</summary>
    /// <param name="unexpected">禁止值（有限）。</param>
    /// <param name="expression">可复述表达式（缺省自动生成）。</param>
    public static FactCriterion NotEqual(double unexpected, string? expression = null)
        => new(FactComparison.NotEqual, Finite(unexpected, nameof(unexpected)), expression ?? $"!= {Invariant(unexpected)}");

    private static double Finite(double value, string name)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(name, value, "fact.threshold-nonfinite: 判据阈值必须是有限数");
        }

        return value;
    }

    private static string Invariant(double value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// 事实基线（L1）：稳定对照值 + 来源。
/// <para>来源必填：缺来源的基线无法区分「版本基线」「上次采样」「环境差异」，是基线污染的入口。</para>
/// </summary>
public sealed record FactBaseline
{
    /// <summary>构造基线。</summary>
    /// <param name="value">基线值（有限）。</param>
    /// <param name="source">基线来源（非空，如 <c>baseline/2026-11-30</c>）。</param>
    public FactBaseline(double value, string source)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "fact.baseline-nonfinite: 基线必须是有限数");
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            throw new ArgumentException("fact.baseline-source-empty: 基线必须带来源", nameof(source));
        }

        Value = value;
        Source = source.Trim();
    }

    /// <summary>基线值。</summary>
    public double Value { get; }

    /// <summary>基线来源。</summary>
    public string Source { get; }
}

/// <summary>
/// 事实责任主体（L1）：类别 + 主体标识。
/// <para>解决 08 的「计数与归因分离」：事实记录时必须能回答「这是谁的」。</para>
/// </summary>
public sealed record FactOwner
{
    /// <summary>构造责任主体。</summary>
    /// <param name="kind">主体类别。</param>
    /// <param name="id">主体标识（非空，如 <c>TextBox</c> / <c>measure</c> / <c>compose</c>）。</param>
    public FactOwner(FactOwnerKind kind, string id)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "fact.owner-kind-undefined: 责任主体类别未定义");
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("fact.owner-empty: 责任主体标识不得为空", nameof(id));
        }

        Kind = kind;
        Id = id.Trim();
    }

    /// <summary>主体类别。</summary>
    public FactOwnerKind Kind { get; }

    /// <summary>主体标识。</summary>
    public string Id { get; }

    /// <summary>控件族主体。</summary>
    public static FactOwner ControlFamily(string id) => new(FactOwnerKind.ControlFamily, id);

    /// <summary>端口主体。</summary>
    public static FactOwner Port(string id) => new(FactOwnerKind.Port, id);

    /// <summary>工作流主体。</summary>
    public static FactOwner Workflow(string id) => new(FactOwnerKind.Workflow, id);

    /// <summary>载体主体。</summary>
    public static FactOwner Renderer(string id) => new(FactOwnerKind.Renderer, id);
}

/// <summary>
/// 事实消费方集合（L1）：**不可为空**。
/// <para>空集合曾让「没人看」与「忘了登记」不可区分；只记不看的接受项必须显式写
/// <see cref="FactConsumerNames.Accepted"/>。</para>
/// </summary>
public sealed class FactConsumers
{
    private FactConsumers(IReadOnlyList<string> values)
    {
        Values = values;
    }

    /// <summary>接受项单例（显式「只记不看」）。</summary>
    public static FactConsumers Accepted { get; } = new(Array.AsReadOnly(new[] { FactConsumerNames.Accepted }));

    /// <summary>消费方名称（去重、保序、非空）。</summary>
    public IReadOnlyList<string> Values { get; }

    /// <summary>消费方个数（≥ 1）。</summary>
    public int Count => Values.Count;

    /// <summary>登记消费方。</summary>
    /// <param name="consumers">消费方名称（建议取自 <see cref="FactConsumerNames"/>）。</param>
    /// <exception cref="ArgumentException">去空白后为空。</exception>
    public static FactConsumers Of(params string[] consumers)
    {
        ArgumentNullException.ThrowIfNull(consumers);

        var cleaned = consumers
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .Select(static c => c.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (cleaned.Length == 0)
        {
            throw new ArgumentException(
                "fact.consumer-empty: 事实必须登记消费方；只记不看请用 FactConsumers.Accepted",
                nameof(consumers));
        }

        return new FactConsumers(Array.AsReadOnly(cleaned));
    }
}

/// <summary>
/// 渲染事实（L1）：跨栈可观测事实的**唯一形态**。
/// <para>六件套：<see cref="Value"/>（值）、<see cref="Criterion"/>（判据）、
/// <see cref="Baseline"/>（基线）、<see cref="Delta"/>（增量）、<see cref="Owner"/>（责任主体）、
/// <see cref="Consumers"/>（消费方），外加身份三件 <see cref="Key"/> / <see cref="Scope"/> / <see cref="Level"/>。</para>
/// <para>不可变：构造后只读；消费方只读快照，不得回写账本。</para>
/// </summary>
public sealed record RenderFact
{
    private RenderFact(
        FactKey key,
        FactScope scope,
        double value,
        FactCriterion criterion,
        FactBaseline? baseline,
        FactOwner owner,
        FactConsumers consumers,
        FactLevel level)
    {
        Key = key;
        Scope = scope;
        Value = value;
        Criterion = criterion;
        Baseline = baseline;
        Owner = owner;
        Consumers = consumers;
        Level = level;
    }

    /// <summary>事实键（共享命名空间，见 <see cref="RenderFactKeys"/>）。</summary>
    public FactKey Key { get; }

    /// <summary>最细归因作用域（账本多槽的第二维）。</summary>
    public FactScope Scope { get; }

    /// <summary>实测值（有限数）。</summary>
    public double Value { get; }

    /// <summary>「多大算坏」的判据（必填）。</summary>
    public FactCriterion Criterion { get; }

    /// <summary>稳定基线；<c>null</c> = 本事实尚无基线（必须显式，不得伪造 0）。</summary>
    public FactBaseline? Baseline { get; }

    /// <summary>责任主体（类别 + 标识）。</summary>
    public FactOwner Owner { get; }

    /// <summary>消费方（非空；只记不看登记为 <see cref="FactConsumerNames.Accepted"/>）。</summary>
    public FactConsumers Consumers { get; }

    /// <summary>事实所属层。</summary>
    public FactLevel Level { get; }

    /// <summary>相对基线的增量；无基线 ⇒ <c>null</c>。</summary>
    public double? Delta => Baseline is { } baseline ? Value - baseline.Value : null;

    /// <summary>实测值是否违反判据。</summary>
    public bool IsCriterionViolated => Criterion.IsViolated(Value);

    /// <summary>构造一条事实（唯一入口；所有不变量在此判定）。</summary>
    /// <param name="key">事实键。</param>
    /// <param name="scope">最细归因作用域。</param>
    /// <param name="value">实测值（有限）。</param>
    /// <param name="criterion">判据（非空）。</param>
    /// <param name="baseline">基线（可空；空表示未建立基线）。</param>
    /// <param name="owner">责任主体（非空）。</param>
    /// <param name="consumers">消费方（非空）。</param>
    /// <param name="level">事实所属层。</param>
    /// <exception cref="ArgumentNullException">必填项为空。</exception>
    /// <exception cref="ArgumentOutOfRangeException">值非有限或层级未定义。</exception>
    public static RenderFact Create(
        FactKey key,
        FactScope scope,
        double value,
        FactCriterion criterion,
        FactBaseline? baseline,
        FactOwner owner,
        FactConsumers consumers,
        FactLevel level)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(criterion);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(consumers);

        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "fact.value-nonfinite: 事实值必须是有限数（缺值必须显式缺值，不得用 NaN 伪装）");
        }

        if (!Enum.IsDefined(level))
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "fact.level-undefined: 事实层级未定义");
        }

        return new RenderFact(key, scope, value, criterion, baseline, owner, consumers, level);
    }
}
