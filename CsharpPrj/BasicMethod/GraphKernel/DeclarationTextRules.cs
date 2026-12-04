using System.Text.RegularExpressions;

namespace BasicMethod.GraphKernel;

/// <summary>产品/层等点分标识符的通用形态；不包含 Usharp DeriveId 的单词标识规则。</summary>
public static partial class NodeIdRules
{
    public static bool IsDottedIdentifier(string? id)
        => id is not null && DottedIdentifierRegex().IsMatch(id);

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex DottedIdentifierRegex();
}

/// <summary>字段路径匹配：完全相等，或 declaredField 以“.target”结尾；不做任意子串匹配。</summary>
public static class FieldPathMatcher
{
    public static bool Matches(string declaredField, string target)
        => string.Equals(declaredField, target, StringComparison.Ordinal)
           || declaredField.EndsWith("." + target, StringComparison.Ordinal);
}

/// <summary>字段名通用形态：字母/下划线起，其余可含数字、下划线和点分路径。</summary>
public static partial class FieldContractRules
{
    public static bool IsValidName(string? name)
        => name is not null && FieldNameRegex().IsMatch(name);

    public static IReadOnlyList<string> ValidateNames(IEnumerable<string?>? fieldNames, string context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(context);
        if (fieldNames is null) return [];

        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in fieldNames)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                problems.Add($"{context} 含空字段名。");
                continue;
            }

            if (!IsValidName(name))
            {
                problems.Add($"{context} 字段名形态非法：{name}。");
                continue;
            }

            if (!seen.Add(name))
                problems.Add($"{context} 字段重名：{name}。");
        }

        return problems;
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]*$", RegexOptions.CultureInvariant)]
    private static partial Regex FieldNameRegex();
}

/// <summary>derives 字段对文本：项间“;”，源/目标间“-&gt;”；空白项跳过，非法项保留 Trim 后原文。</summary>
public static class FieldPairExpression
{
    public const char PairSeparator = ';';
    public const string FieldSeparator = "->";

    public static bool TryParse(
        string? raw,
        out IReadOnlyList<(string From, string To)> pairs,
        out IReadOnlyList<string> malformed)
    {
        var parsed = new List<(string From, string To)>();
        var problems = new List<string>();

        foreach (var item in (raw ?? string.Empty).Split(PairSeparator))
        {
            var entry = item.Trim();
            if (entry.Length == 0) continue;

            var separator = entry.IndexOf(FieldSeparator, StringComparison.Ordinal);
            if (separator <= 0 || separator + FieldSeparator.Length >= entry.Length)
            {
                problems.Add(entry);
                continue;
            }

            var from = entry[..separator].Trim();
            var to = entry[(separator + FieldSeparator.Length)..].Trim();
            if (from.Length == 0 || to.Length == 0)
            {
                problems.Add(entry);
                continue;
            }

            parsed.Add((from, to));
        }

        pairs = parsed;
        malformed = problems;
        return parsed.Count > 0 && problems.Count == 0;
    }
}

/// <summary>幂等键分析结果。EmptyComponents 保留空分量出现次数；VolatileComponents 返回命中的规范词元。</summary>
public sealed record IdempotencyKeyAnalysis(
    IReadOnlyList<string> EmptyComponents,
    IReadOnlyList<string> VolatileComponents);

/// <summary>易变词策略由领域注入；Default 是 DataCenter/Iteration/Usharp 合并后的唯一词表。</summary>
public sealed record IdempotencyKeyPolicy(IReadOnlySet<string> VolatileTokens)
{
    public static IdempotencyKeyPolicy Default { get; } = new(new HashSet<string>(new[]
    {
        "at", "seq", "round", "timestamp",
        "time", "utc", "now", "epoch", "millis", "milliseconds",
        "random", "rand", "guid", "uuid", "createdat", "updatedat",
        "autoincrement", "autoincrementid", "rowid", "tick",
    }, StringComparer.OrdinalIgnoreCase));
}

/// <summary>幂等键按“|”分分量，再按非字母数字分词；词元精确匹配，不做任意子串匹配。</summary>
public static class IdempotencyKeyRules
{
    public static IdempotencyKeyAnalysis Analyze(string? key, IdempotencyKeyPolicy? policy = null)
    {
        policy ??= IdempotencyKeyPolicy.Default;
        ArgumentNullException.ThrowIfNull(policy);

        var empty = new List<string>();
        var hits = new List<string>();
        foreach (var component in (key ?? string.Empty).Split('|'))
        {
            if (string.IsNullOrWhiteSpace(component))
            {
                empty.Add(string.Empty);
                continue;
            }

            foreach (var token in Tokenize(component))
            {
                if (policy.VolatileTokens.Contains(token))
                    hits.Add(token.ToLowerInvariant());
            }
        }

        return new IdempotencyKeyAnalysis(empty, hits);
    }

    public static IReadOnlyList<string> FindVolatileComponents(string? key, IdempotencyKeyPolicy? policy = null)
        => Analyze(key, policy).VolatileComponents;

    public static IEnumerable<string> Tokenize(string component)
    {
        var normalized = component.ToLowerInvariant();
        var start = -1;
        for (var i = 0; i <= normalized.Length; i++)
        {
            var isWord = i < normalized.Length && char.IsAsciiLetterOrDigit(normalized[i]);
            if (isWord && start < 0) start = i;
            if (isWord || start < 0) continue;

            yield return normalized[start..i];
            start = -1;
        }
    }
}
