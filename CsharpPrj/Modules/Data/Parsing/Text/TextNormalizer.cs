using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Parsing.Text;

/// <summary>文本规则清洗唯一实现：脱敏/替换 → 样板行过滤 → 空行/重复行折叠 → 有界头尾截断。</summary>
public static class TextNormalizer
{
    public static TextCleanResult Normalize(string? text, TextRuleSet rules, TextCleanSpec? spec = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        spec ??= new TextCleanSpec();
        spec.Validate();

        if (string.IsNullOrWhiteSpace(text))
        {
            return new TextCleanResult
            {
                Text = string.Empty,
                InputChars = 0,
                OutputChars = 0,
                Flags = new List<string> { spec.EmptyFlag },
            };
        }

        var raw = text!;
        var inputChars = raw.Length;
        var flags = new List<string>();
        var inputTruncated = false;
        if (raw.Length > spec.MaxInputChars)
        {
            raw = raw.Substring(0, spec.MaxInputChars);
            inputTruncated = true;
            flags.Add(spec.InputTruncatedFlag);
        }

        var redactions = 0;
        foreach (var rule in rules.ReplaceRules)
        {
            if (!rule.Enabled) continue;
            var count = rule.Regex.Matches(raw).Count;
            if (count <= 0) continue;
            if (rule.Redacts) redactions += count;
            raw = rule.Regex.Replace(raw, rule.Replacement ?? string.Empty);
        }

        raw = raw.Replace("\r\n", "\n").Replace("\r", "\n");

        var kept = new List<string>();
        var dropped = 0;
        string? previous = null;
        var blank = 0;
        foreach (var sourceLine in raw.Split('\n'))
        {
            var line = spec.StripLineEndWhitespace ? sourceLine.TrimEnd() : sourceLine;
            if (rules.IsBoilerplate(line)) { dropped++; continue; }
            if (string.IsNullOrWhiteSpace(line))
            {
                if (spec.CollapseBlankLines && blank >= 1) { dropped++; continue; }
                blank++;
                kept.Add(string.Empty);
                continue;
            }
            blank = 0;
            if (spec.DropConsecutiveDuplicates && previous is not null &&
                string.Equals(line, previous, StringComparison.Ordinal))
            {
                dropped++;
                continue;
            }
            kept.Add(line);
            previous = line;
        }

        var cleaned = string.Join("\n", kept);
        if (spec.TrimResult) cleaned = cleaned.Trim();
        if (string.IsNullOrWhiteSpace(cleaned)) flags.Add(spec.EmptyFlag);

        var truncated = false;
        if (cleaned.Length > spec.MaxOutputChars)
        {
            var original = cleaned.Length;
            var head = Convert.ToInt32(spec.MaxOutputChars * spec.HeadRatio);
            var tail = Math.Max(0, spec.MaxOutputChars - head - spec.TruncateReserve);
            var marker = $"\n…[truncated {original - head - tail} chars]…\n";
            cleaned = cleaned.Substring(0, head) + marker + cleaned.Substring(original - tail);
            truncated = true;
            flags.Add(spec.TruncatedFlag);
        }
        if (redactions > 0) flags.Add(spec.RedactedFlag);

        return new TextCleanResult
        {
            Text = cleaned,
            InputChars = inputChars,
            OutputChars = cleaned.Length,
            DroppedLines = dropped,
            Redactions = redactions,
            Truncated = truncated,
            InputTruncated = inputTruncated,
            Flags = flags,
        };
    }
}
