#nullable enable

using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Common.PlaceholderFramework.Core;

/// <summary>一次绑定的双面结果：文本面供模板渲染，原始值面供级别策略/事实键/计数合同判定。</summary>
public sealed class LogPayload
{
    /// <summary>文本面（字段名 → 已序列化文本；模板只消费这一面）。</summary>
    public IReadOnlyDictionary<string, string?> Text { get; }

    /// <summary>原始值面（字段名 → 原始对象；布尔/数字/枚举/异常已归一，嵌套对象保持对象）。</summary>
    public IReadOnlyDictionary<string, object?> Raw { get; }

    public LogPayload(
        IReadOnlyDictionary<string, string?> text,
        IReadOnlyDictionary<string, object?> raw)
    {
        Text = text;
        Raw = raw;
    }

    public static LogPayload Empty { get; } = new(
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase));
}

/// <summary>
/// 日志载荷绑定器（唯一实现）：把调用点的匿名对象/字典投影为 <see cref="LogPayload"/>。
/// <para>
/// 为什么替换掉裸反射序列化：框架需要同时拿到**文本**与**原始值**——级别由 <c>status=Rejected</c>
/// 决定、事实键由 <c>nodeKey</c> 派生、计数合同要比较数组长度；只保留字符串面会让这些判定退化为
/// 二次解析或调用方手写分支。
/// </para>
/// <para>
/// 异常值统一走 <see cref="LogException.Describe"/>：任何一个 catch 都不再需要自己决定“展开几层”。
/// </para>
/// </summary>
public static class LogPayloadBinder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static readonly HashSet<Type> ScalarTypes = new()
    {
        typeof(string), typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
        typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double),
        typeof(decimal), typeof(char), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan),
        typeof(Guid), typeof(Uri),
    };

    public static LogPayload Bind(object? parameters)
    {
        if (parameters is null) return LogPayload.Empty;
        if (parameters is LogPayload payload) return payload;
        if (parameters is IReadOnlyDictionary<string, string?> readOnlyText) return FromTextDictionary(readOnlyText);
        if (parameters is IReadOnlyDictionary<string, string> readOnlyTextNonNull) return FromTextDictionary(readOnlyTextNonNull);
        if (parameters is IDictionary<string, string?> mutableText) return FromTextDictionary(mutableText);
        if (parameters is IDictionary<string, string> mutableTextNonNull) return FromTextDictionary(mutableTextNonNull);
        if (parameters is IEnumerable<KeyValuePair<string, object?>> pairs) return FromPairs(pairs);
        if (parameters is JsonElement element && element.ValueKind == JsonValueKind.Object) return FromJsonObject(element);
        return FromObject(parameters);
    }

    /// <summary>从已解析的字符串字典建立载荷（占位符管线路径；无原始类型信息）。</summary>
    public static LogPayload FromTextDictionary(IEnumerable<KeyValuePair<string, string?>> values)
    {
        var text = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var raw = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            text[pair.Key] = pair.Value;
            raw[pair.Key] = pair.Value;
        }
        return new LogPayload(text, raw);
    }

    private static LogPayload FromPairs(IEnumerable<KeyValuePair<string, object?>> pairs)
    {
        var text = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var raw = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in pairs)
        {
            var normalized = NormalizeRaw(pair.Value);
            raw[pair.Key] = normalized;
            text[pair.Key] = ToText(normalized);
        }
        return new LogPayload(text, raw);
    }

    private static LogPayload FromJsonObject(JsonElement element)
    {
        var text = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var raw = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
        {
            var rawText = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => property.Value.GetRawText(),
            };
            text[property.Name] = rawText;
            raw[property.Name] = rawText;
        }
        return new LogPayload(text, raw);
    }

    private static LogPayload FromObject(object parameters)
    {
        var text = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var raw = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        foreach (var property in parameters.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0) continue;
            if (!property.CanRead) continue;

            object? value;
            try
            {
                value = property.GetValue(parameters);
            }
            catch (Exception ex)
            {
                value = LogException.Describe(ex);
            }

            var normalized = NormalizeRaw(value);
            raw[property.Name] = normalized;
            text[property.Name] = ToText(normalized);
        }

        return new LogPayload(text, raw);
    }

    private static object? NormalizeRaw(object? value)
    {
        if (value is null) return null;
        if (value is Exception exception) return LogException.Describe(exception);
        return value;
    }

    private static string? ToText(object? value)
    {
        if (value is null) return null;
        if (value is string text) return text;
        if (value is bool flag) return flag ? "true" : "false";
        if (value is char ch) return ch.ToString();
        if (value.GetType().IsEnum) return value.ToString();

        var type = value.GetType();
        if (ScalarTypes.Contains(type))
        {
            return value is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : value.ToString();
        }

        try
        {
            return JsonSerializer.Serialize(value, type, JsonOptions);
        }
        catch
        {
            return value.ToString();
        }
    }
}

