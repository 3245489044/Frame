#nullable enable

using System.Globalization;
using System.Text;

namespace Common.PlaceholderFramework.Core;

/// <summary>
/// 载荷值 → 文本的**唯一实现**（供事实键、折叠键、聚合 subject/distinct 共用）。
/// <para>为什么必须单源：<c>LogFactPolicy.ValueText</c> 与 <c>LogAggregatePolicy.FieldText</c>
/// 曾是两份完全同构的 switch（string/bool/IEnumerable/Convert）；两处分叉会让同一个 subject
/// 在「判定层」与「聚合层」生成不同的键——同一条事实因此可以同时在两个窗口里出现。</para>
/// <para>缺值出口唯一 = <see cref="LogAbsent.Token"/>（不静默成空串/0，对齐 NoSilentOutlet）。</para>
/// </summary>
public static class LogValueText
{
    /// <summary>字段取值文本；缺字段/空值 ⇒ <see cref="LogAbsent.Token"/>。</summary>
    public static string FieldOf(IReadOnlyDictionary<string, object?>? raw, string field)
    {
        if (raw is null || !raw.TryGetValue(field, out var value)) return LogAbsent.Token;
        return Of(value);
    }

    /// <summary>多字段 subject（声明顺序即语义；空声明 ⇒ <c>global</c>）。</summary>
    public static string SubjectOf(IReadOnlyList<string> fields, IReadOnlyDictionary<string, object?>? raw)
    {
        if (fields.Count == 0) return "global";
        var parts = new string[fields.Count];
        for (var i = 0; i < fields.Count; i++) parts[i] = FieldOf(raw, fields[i]);
        return string.Join(LogFactKey.Separator.ToString(), parts);
    }

    /// <summary>单值文本（布尔 true/false、数值不变、字符串原样、集合按逗号）。</summary>
    public static string Of(object? value)
    {
        switch (value)
        {
            case null:
                return LogAbsent.Token;
            case string text:
                return LogAbsent.Coerce(text);
            case bool flag:
                return flag ? "true" : "false";
            case IEnumerable<string> strings:
                return string.Join(",", strings);
            case System.Collections.IEnumerable enumerable:
                var builder = new StringBuilder();
                foreach (var item in enumerable)
                {
                    if (builder.Length > 0) builder.Append(',');
                    builder.Append(Of(item));
                }
                return builder.ToString();
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? LogAbsent.Token;
        }
    }
}
