using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Modules.Parsing.Text;

public sealed class TextRuleSetDocument
{
    public int Version { get; set; } = 1;
    public TextCleanSpec? Spec { get; set; }
    public List<TextRuleDto>? ReplaceRules { get; set; }
    public List<TextPatternDto>? BoilerplateRules { get; set; }
    public List<TextPatternDto>? ScanRules { get; set; }
}

public sealed class TextRuleDto : TextPatternDto
{
    public string? Replacement { get; set; }
    public bool? Redacts { get; set; }
}

public class TextPatternDto
{
    public string? Id { get; set; }
    public string? Category { get; set; }
    public string? Pattern { get; set; }
    public string? Options { get; set; }
    public bool? Enabled { get; set; }
}

public sealed record LoadedTextRules(TextRuleSet Rules, TextCleanSpec Spec);

/// <summary>文本规则 JSON 加载器：宿主嵌入资源/配置文件经此投影为规则集（默认大小写不敏感属性）。</summary>
public static class TextRuleSetLoader
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static LoadedTextRules LoadJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new ArgumentException("规则 JSON 为空", nameof(json));
        var document = JsonSerializer.Deserialize<TextRuleSetDocument>(json, Options)
            ?? throw new InvalidOperationException("规则 JSON 无法解析");
        return Project(document);
    }

    public static LoadedTextRules Project(TextRuleSetDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var spec = document.Spec ?? new TextCleanSpec();
        spec.Validate();

        var replace = new List<TextPatternRule>();
        var index = 0;
        foreach (var dto in document.ReplaceRules ?? new List<TextRuleDto>())
        {
            index++;
            if (dto is null) continue;
            replace.Add(new TextPatternRule(
                string.IsNullOrWhiteSpace(dto.Id) ? $"replace-{index}" : dto.Id!,
                RequirePattern(dto, "replaceRules", index),
                dto.Replacement ?? string.Empty,
                TextPatternRule.ParseFlags(dto.Options),
                dto.Category ?? string.Empty,
                dto.Redacts ?? true,
                dto.Enabled ?? true));
        }

        var boilerplate = new List<TextPatternRule>();
        index = 0;
        foreach (var dto in document.BoilerplateRules ?? new List<TextPatternDto>())
        {
            index++;
            if (dto is null) continue;
            boilerplate.Add(new TextPatternRule(
                string.IsNullOrWhiteSpace(dto.Id) ? $"boilerplate-{index}" : dto.Id!,
                RequirePattern(dto, "boilerplateRules", index),
                null,
                TextPatternRule.ParseFlags(dto.Options),
                dto.Category ?? "boilerplate",
                false,
                dto.Enabled ?? true));
        }

        var scan = new List<TextPatternRule>();
        index = 0;
        foreach (var dto in document.ScanRules ?? new List<TextPatternDto>())
        {
            index++;
            if (dto is null) continue;
            scan.Add(new TextPatternRule(
                string.IsNullOrWhiteSpace(dto.Id) ? $"scan-{index}" : dto.Id!,
                RequirePattern(dto, "scanRules", index),
                null,
                TextPatternRule.ParseFlags(dto.Options),
                dto.Category ?? "scan",
                false,
                dto.Enabled ?? true));
        }

        return new LoadedTextRules(new TextRuleSet(replace, boilerplate, scan), spec);
    }

    private static string RequirePattern(TextPatternDto dto, string section, int index)
    {
        if (string.IsNullOrWhiteSpace(dto.Pattern))
            throw new InvalidOperationException($"{section}[{index}] 缺少 pattern");
        return dto.Pattern!;
    }
}
