namespace Modules.Frameworks.ContextPlane;

/// <summary>分类规则（pattern 支持 <c>*</c> 通配，按声明序首命中）。</summary>
public sealed record DataClassRule(string Pattern, string Class, bool PromptEligible);

/// <summary>字段分类声明（<c>data-classes-v1</c>）：默认 <see cref="DataClasses.ToolRaw"/>（deny-by-default）。</summary>
public sealed record DataClassManifest(
    string Schema,
    string DefaultClass,
    IReadOnlyList<DataClassRule> Rules,
    IReadOnlyDictionary<string, int> Budgets)
{
    /// <summary>契约版本哨兵（唯一常量）。</summary>
    public const string SchemaVersion = "data-classes-v1";

    /// <summary>默认分类（结构不变量：必须 ToolRaw；其它值 ⇒ 声明不合格）。</summary>
    public const string DefaultClassRequired = DataClasses.ToolRaw;

    public void Validate()
    {
        if (!string.Equals(Schema, SchemaVersion, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("data-classes-schema-invalid:" + Schema);
        }

        if (!string.Equals(DefaultClass, DefaultClassRequired, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("data-classes-default-not-toolraw:" + DefaultClass);
        }

        foreach (var rule in Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Pattern)) throw new InvalidOperationException("data-classes-rule-empty");
            if (!DataClasses.IsKnown(rule.Class)) throw new InvalidOperationException("data-classes-rule-class-unknown:" + rule.Class);
            if (rule.PromptEligible && (rule.Class == DataClasses.ToolRaw || rule.Class == DataClasses.Audit))
            {
                throw new InvalidOperationException("data-classes-toolraw-eligible:" + rule.Pattern);
            }
        }
    }
}

/// <summary>字段分类结果（MatchedPattern=null ⇒ 未声明，落默认类）。</summary>
public sealed record DataClassMatch(string FieldKey, string Class, bool PromptEligible, string? MatchedPattern);

/// <summary>小文法 glob：<c>*</c> 匹配任意长度（含点号）；其余字符逐字匹配。</summary>
public static class Wildcard
{
    public static bool Match(string pattern, string text)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(text);

        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == text[t])
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
