namespace DataCenter.Extensions.Iteration;

/// <summary>
/// 幂等键计算的**唯一实现**（设计 §4.6 / K11）：按产品声明的表达式取分量并按声明序拼装。
/// <para>纪律：分量缺失或空值 ⇒ fail-fast（禁以空串充当分量，否则复用键退化为常量）。</para>
/// </summary>
public static class IterationIdempotencyKeys
{
    /// <summary>按产品 Id + 分量值计算幂等键。</summary>
    /// <param name="productId">产品规范键（须 ∈ <see cref="IterationProductIds.All"/>）。</param>
    /// <param name="components">分量名 → 值（键名与声明表达式中的分量名一致）。</param>
    public static string Compute(string productId, IReadOnlyDictionary<string, string> components)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);
        ArgumentNullException.ThrowIfNull(components);

        var product = IterationProductCatalog.Find(productId)
            ?? throw new InvalidOperationException($"未声明的 Iteration 产品 '{productId}'（幂等键无声明表达式）");

        var parts = product.IdempotencyKey.Split(
            '|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length == 0)
        {
            throw new InvalidOperationException($"产品 '{productId}' 的幂等键表达式为空");
        }

        var values = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (!components.TryGetValue(part, out var value) || string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException(
                    $"产品 '{productId}' 的幂等键缺分量 '{part}'（须提供非空值）");
            }

            values.Add(value);
        }

        return string.Join('|', values);
    }
}
