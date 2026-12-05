using DataCenter.Protocol.Dataflow;

namespace DataCenter.Core.Dataflow;

/// <summary>
/// 图边分类、规范 Id、端点闭合与产品形状比较的唯一实现。
/// 各入口只选择诊断、抛异常或过滤，不复制规则本身。
/// </summary>
internal static class GraphRules
{
    public static bool IsDataEdge(string kind) => DataEdgeKinds.IsData(kind);

    public static string DependencyEdgeId(
        string fromProductId, string kind, string toProductId, string? label)
    {
        return DataEdgeIds.Dependency(fromProductId, kind, toProductId, label);
    }

    public static IEnumerable<EndpointProblem> FindEndpointProblems(
        DataDependencyEdge edge,
        IReadOnlyDictionary<string, DataProductSpec> products)
    {
        var sourceMissing = !products.ContainsKey(edge.FromProductId);
        var targetMissing = !products.TryGetValue(edge.ToProductId, out var target);
        if (sourceMissing)
            yield return new EndpointProblem("D04", $"源产品 '{edge.FromProductId}' 未登记");
        if (targetMissing)
            yield return new EndpointProblem("D04", $"目标产品 '{edge.ToProductId}' 未登记");
        if (targetMissing) yield break;

        if (!IsDataEdge(edge.EdgeKind)) yield break;

        if (edge.ToFields.Count == 0)
        {
            yield return new EndpointProblem("D05", "未声明目标字段（字段级依赖须闭合到字段）");
            yield break;
        }

        var declared = new HashSet<string>(target.OutFields.Select(field => field.Name), StringComparer.Ordinal);
        foreach (var field in edge.ToFields.Where(field => !declared.Contains(field)).Distinct(StringComparer.Ordinal))
            yield return new EndpointProblem(
                "D05", $"目标字段 '{field}' 未在产品 '{target.ProductId}' 的出字段中声明");
    }

    public readonly record struct EndpointProblem(string Code, string Message);

    public static void EnsureProductsClosed(DataDependencyEdge edge, IGraphSchemaRegistry schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        EnsureProductsClosed(edge, new HashSet<string>(
            schema.Schema.Products.Select(product => product.ProductId), StringComparer.Ordinal));
    }

    public static void EnsureProductsClosed(DataDependencyEdge edge, ISet<string> productIds)
    {
        ArgumentNullException.ThrowIfNull(edge);
        ArgumentNullException.ThrowIfNull(productIds);

        if (!productIds.Contains(edge.FromProductId.Trim()))
            throw EndpointViolation(edge, $"源产品 '{edge.FromProductId}' 未登记");
        if (!productIds.Contains(edge.ToProductId.Trim()))
            throw EndpointViolation(edge, $"目标产品 '{edge.ToProductId}' 未登记");
    }

    public static void EnsureEndpointsClosed(DataDependencyEdge edge, IGraphSchemaRegistry schema)
    {
        EnsureProductsClosed(edge, schema);
        if (!schema.TryGetProduct(edge.ToProductId, out var target)) return;

        EnsureTargetFieldsClosed(target, edge);
    }

    public static void EnsureTargetFieldsClosed(DataProductSpec target, DataDependencyEdge edge)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(edge);
        if (!IsDataEdge(edge.EdgeKind)) return;

        if (edge.ToFields.Count == 0)
            throw EndpointViolation(edge, "未声明目标字段（字段级依赖须闭合到字段）");

        var declared = new HashSet<string>(target.OutFields.Select(field => field.Name), StringComparer.Ordinal);
        var invalid = edge.ToFields.FirstOrDefault(field => !declared.Contains(field));
        if (invalid is not null)
            throw EndpointViolation(edge, $"目标字段 '{invalid}' 未在产品 '{target.ProductId}' 的出字段中声明");
    }

    public static bool ProductShapeEquals(DataProductSpec a, DataProductSpec b)
        => string.Equals(a.ProductId, b.ProductId, StringComparison.Ordinal)
           && string.Equals(a.LevelId, b.LevelId, StringComparison.Ordinal)
           && string.Equals(a.Role, b.Role, StringComparison.Ordinal)
           && string.Equals(a.Stage, b.Stage, StringComparison.Ordinal)
           && string.Equals(a.Compatibility, b.Compatibility, StringComparison.Ordinal)
           && string.Equals(a.IdempotencyKey, b.IdempotencyKey, StringComparison.Ordinal)
           && string.Equals(a.Migration, b.Migration, StringComparison.Ordinal)
           && a.Version == b.Version
           && FieldsEqual(a.InFields, b.InFields)
           && FieldsEqual(a.OutFields, b.OutFields)
           && SequencesEqual(a.DependsOn, b.DependsOn);

    public static bool EdgeShapeEquals(DataDependencyEdge a, DataDependencyEdge b)
        => string.Equals(a.EdgeId, b.EdgeId, StringComparison.Ordinal)
           && string.Equals(a.EdgeKind, b.EdgeKind, StringComparison.Ordinal)
           && string.Equals(a.FromProductId, b.FromProductId, StringComparison.Ordinal)
           && string.Equals(a.ToProductId, b.ToProductId, StringComparison.Ordinal)
           && string.Equals(a.Label, b.Label, StringComparison.Ordinal)
           && a.FromFields.SequenceEqual(b.FromFields, StringComparer.Ordinal)
           && a.ToFields.SequenceEqual(b.ToFields, StringComparer.Ordinal)
           && a.Assertion == b.Assertion
           && PropertiesEqual(a.Properties, b.Properties);

    /// <summary>Q3 同序配对；长度不一致时只比较共同前缀并显式返回诊断，不做笛卡尔积。</summary>
    public static IReadOnlyList<(string From, string To)> PairFields(
        IReadOnlyList<string> fromFields,
        IReadOnlyList<string> toFields,
        out bool lengthMismatch)
    {
        lengthMismatch = fromFields.Count != toFields.Count;
        var count = Math.Min(fromFields.Count, toFields.Count);
        var pairs = new List<(string From, string To)>(count);
        for (var i = 0; i < count; i++)
            pairs.Add((fromFields[i], toFields[i]));
        return pairs;
    }

    private static bool FieldsEqual(IReadOnlyList<FieldSpec> a, IReadOnlyList<FieldSpec> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Name, b[i].Name, StringComparison.Ordinal)
                || !string.Equals(a[i].Type, b[i].Type, StringComparison.Ordinal)
                || a[i].Required != b[i].Required)
                return false;
        }

        return true;
    }

    private static bool SequencesEqual(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        var left = a ?? [];
        var right = b ?? [];
        return left.ToHashSet(StringComparer.Ordinal).SetEquals(right);
    }

    private static bool PropertiesEqual(
        IReadOnlyDictionary<string, string?>? a,
        IReadOnlyDictionary<string, string?>? b)
    {
        var leftEmpty = a is null || a.Count == 0;
        var rightEmpty = b is null || b.Count == 0;
        if (leftEmpty || rightEmpty) return leftEmpty && rightEmpty;
        if (a!.Count != b!.Count) return false;

        foreach (var (key, value) in a)
        {
            if (!b.TryGetValue(key, out var other)) return false;
            if (!string.Equals(value, other, StringComparison.Ordinal)) return false;
        }

        return true;
    }

    private static InvalidOperationException EndpointViolation(DataDependencyEdge edge, string reason)
        => new($"越权端点：边 {edge.EdgeId} {reason}（DP1：端点及字段必须闭合）。");
}
