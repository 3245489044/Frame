using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Modules.Frameworks.SurfaceEffectivePlan;

/// <summary>
/// 规范、确定性的计划输入指纹。字段先按名称排序，再以 UTF-8 字节长度前缀编码，
/// 因此分隔符、字典顺序和非 ASCII 内容不会造成拼接碰撞。
/// </summary>
public static class SurfacePlanFingerprint
{
    public const string CanonicalFormat = "surface-plan-input/v1";

    /// <summary>计算一组命名字段；重复字段名直接拒绝，避免静默覆盖。</summary>
    public static string Compute(IEnumerable<KeyValuePair<string, string?>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        var sorted = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (string.IsNullOrWhiteSpace(field.Key))
            {
                throw new ArgumentException("指纹字段名不能为空。", nameof(fields));
            }

            if (!sorted.TryAdd(field.Key, field.Value))
            {
                throw new ArgumentException($"指纹字段重复：{field.Key}", nameof(fields));
            }
        }

        var canonical = BuildCanonical(sorted);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string Compute(params (string Key, string? Value)[] fields)
        => Compute(fields.Select(static f => new KeyValuePair<string, string?>(f.Key, f.Value)));

    /// <summary>返回长度前缀规范文本，供诊断和负向测试检查；不包含哈希。</summary>
    public static string BuildCanonical(IEnumerable<KeyValuePair<string, string?>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        var builder = new StringBuilder();
        AppendLengthPrefixed(builder, CanonicalFormat);

        foreach (var field in fields.OrderBy(static f => f.Key, StringComparer.Ordinal))
        {
            AppendLengthPrefixed(builder, field.Key);
            AppendLengthPrefixed(builder, field.Value);
        }

        return builder.ToString();
    }

    private static void AppendLengthPrefixed(StringBuilder builder, string? value)
    {
        if (value is null)
        {
            builder.Append("-1:");
            return;
        }

        var byteCount = Encoding.UTF8.GetByteCount(value);
        builder.Append(byteCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.Append(':');
        builder.Append(value);
        builder.Append(';');
    }
}
