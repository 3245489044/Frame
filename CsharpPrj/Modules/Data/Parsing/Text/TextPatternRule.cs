using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Modules.Parsing.Text;

[Flags]
public enum TextPatternFlags
{
    None = 0,
    IgnoreCase = 1,
    Multiline = 2,
    Singleline = 4,
    IgnorePatternWhitespace = 8,
    Compiled = 16,
}

/// <summary>单条文本规则声明：正则 + 可选替换；无替换表示只扫描不修改。</summary>
public sealed class TextPatternRule
{
    public TextPatternRule(
        string id,
        string pattern,
        string? replacement = null,
        TextPatternFlags flags = TextPatternFlags.Compiled,
        string category = "",
        bool redacts = true,
        bool enabled = true)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("规则 id 不能为空", nameof(id));
        if (string.IsNullOrWhiteSpace(pattern)) throw new ArgumentException("规则 pattern 不能为空", nameof(pattern));
        Id = id.Trim();
        Category = category ?? string.Empty;
        Pattern = pattern;
        Replacement = replacement;
        Flags = flags;
        Redacts = redacts;
        Enabled = enabled;
        Regex = new Regex(pattern, ToRegexOptions(flags));
    }

    public string Id { get; }
    public string Category { get; }
    public string Pattern { get; }
    public string? Replacement { get; }
    public TextPatternFlags Flags { get; }
    public bool Redacts { get; }
    public bool Enabled { get; }
    public Regex Regex { get; }

    public static RegexOptions ToRegexOptions(TextPatternFlags flags)
    {
        var options = RegexOptions.None;
        if ((flags & TextPatternFlags.IgnoreCase) != 0) options |= RegexOptions.IgnoreCase;
        if ((flags & TextPatternFlags.Multiline) != 0) options |= RegexOptions.Multiline;
        if ((flags & TextPatternFlags.Singleline) != 0) options |= RegexOptions.Singleline;
        if ((flags & TextPatternFlags.IgnorePatternWhitespace) != 0) options |= RegexOptions.IgnorePatternWhitespace;
        if ((flags & TextPatternFlags.Compiled) != 0) options |= RegexOptions.Compiled;
        return options;
    }

    public static TextPatternFlags ParseFlags(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return TextPatternFlags.Compiled;
        var result = TextPatternFlags.None;
        foreach (var part in text.Split(new[] { ',', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Enum.TryParse<TextPatternFlags>(part.Trim(), ignoreCase: true, out var flag))
                result |= flag;
        }
        if ((result & TextPatternFlags.Compiled) == 0) result |= TextPatternFlags.Compiled;
        return result;
    }
}

/// <summary>文本规则集：替换规则有序执行，样板行规则逐行过滤，扫描规则只读检测。</summary>
public sealed class TextRuleSet
{
    public TextRuleSet(
        IEnumerable<TextPatternRule>? replaceRules = null,
        IEnumerable<TextPatternRule>? boilerplateRules = null,
        IEnumerable<TextPatternRule>? scanRules = null)
    {
        ReplaceRules = new List<TextPatternRule>(replaceRules ?? Array.Empty<TextPatternRule>());
        BoilerplateRules = new List<TextPatternRule>(boilerplateRules ?? Array.Empty<TextPatternRule>());
        ScanRules = new List<TextPatternRule>(scanRules ?? Array.Empty<TextPatternRule>());
    }

    public IReadOnlyList<TextPatternRule> ReplaceRules { get; }
    public IReadOnlyList<TextPatternRule> BoilerplateRules { get; }
    public IReadOnlyList<TextPatternRule> ScanRules { get; }

    public bool HasAnyViolation(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var rule in ScanRules)
        {
            if (rule.Enabled && rule.Regex.IsMatch(text)) return true;
        }
        return false;
    }

    public bool IsBoilerplate(string line)
    {
        foreach (var rule in BoilerplateRules)
        {
            if (rule.Enabled && rule.Regex.IsMatch(line)) return true;
        }
        return false;
    }
}
