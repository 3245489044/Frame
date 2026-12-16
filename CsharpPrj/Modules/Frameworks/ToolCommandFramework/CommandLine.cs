using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Modules.Frameworks.ToolCommand;

/// <summary>命令行解析结果：命令名、命名选项、位置参数、开关与通用模式位。</summary>
public sealed record CommandLineResult(
    string? Command,
    IReadOnlyDictionary<string, JsonElement> Options,
    IReadOnlyList<string> Positionals,
    bool Pretty,
    bool Help,
    bool Version);

/// <summary>
/// 进程命令行唯一解析器：<c>--name value</c>、<c>--name=value</c>、<c>-name:value</c>、
/// 开关（无值即布尔 true）、首位置命令与剩余位置参数。
/// 选项名统一归一为 PascalCase（查找大小写不敏感）；取值保持字符串原样或布尔 true。
/// 业务默认值/类型校验由处理器负责（本内核不做默认值注入）。
/// </summary>
public static class CommandLine
{
    public const string EnvelopeFlag = "--command-envelope";

    public static bool HasFlag(string[] args, string flag)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool IsEnvelopeMode(string[] args) => HasFlag(args, EnvelopeFlag);

    public static CommandLineResult Parse(string[] args)
    {
        string? command = null;
        var options = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var positionals = new List<string>();
        var pretty = false;
        var help = false;
        var version = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.IsNullOrEmpty(arg))
                continue;

            if (string.Equals(arg, EnvelopeFlag, StringComparison.OrdinalIgnoreCase))
                continue;

            if (arg is "--help" or "-h" or "-help")
            {
                help = true;
                continue;
            }

            if (arg is "--version" or "-v" or "-version")
            {
                version = true;
                continue;
            }

            if (string.Equals(arg, "--pretty", StringComparison.OrdinalIgnoreCase))
            {
                pretty = true;
                continue;
            }

            if (TrySplitOption(arg, out var rawName, out var inlineValue) && rawName.Length > 0)
            {
                var name = NormalizeName(rawName);
                if (name.Length == 0)
                    continue;

                string? value = inlineValue;
                if (value is null && i + 1 < args.Length && !LooksLikeOption(args[i + 1]))
                    value = args[++i];

                if (string.Equals(name, "Command", StringComparison.OrdinalIgnoreCase))
                {
                    command = value;
                    continue;
                }

                if (string.Equals(name, "Pretty", StringComparison.OrdinalIgnoreCase))
                {
                    pretty = ParseSwitch(value, whenAbsent: true);
                    continue;
                }

                options[name] = value is null
                    ? JsonSerializer.SerializeToElement(true)
                    : JsonSerializer.SerializeToElement(value);
                continue;
            }

            if (string.IsNullOrWhiteSpace(command))
                command = arg;
            else
                positionals.Add(arg);
        }

        return new CommandLineResult(command, options, positionals, pretty, help, version);
    }

    /// <summary>选项名归一：去前导短横，按 '-' 或 '_' 分词后逐段首字母大写（查找仍大小写不敏感）。</summary>
    public static string NormalizeName(string option)
    {
        if (string.IsNullOrWhiteSpace(option))
            return option;

        var trimmed = option.TrimStart('-');
        if (trimmed.Length == 0)
            return option;

        var parts = trimmed.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return option;

        var result = string.Empty;
        foreach (var part in parts)
        {
            if (part.Length == 0)
                continue;
            result += char.ToUpperInvariant(part[0]) + part[1..];
        }
        return result;
    }

    private static bool ParseSwitch(string? value, bool whenAbsent)
    {
        if (value is null)
            return whenAbsent;
        return bool.TryParse(value, out var parsed) ? parsed : whenAbsent;
    }

    private static bool LooksLikeOption(string token)
    {
        if (token.Length < 2 || token[0] != '-')
            return false;
        if (token[1] == '-')
            return token.Length > 2;
        // 负数字面量按取值处理，不当作选项。
        return !char.IsDigit(token[1]);
    }

    private static bool TrySplitOption(string arg, out string name, out string? inlineValue)
    {
        name = string.Empty;
        inlineValue = null;
        if (!LooksLikeOption(arg))
            return false;

        var option = arg.TrimStart('-');
        if (option.Length == 0)
            return false;

        var eq = option.IndexOf('=');
        if (eq >= 0)
        {
            inlineValue = option[(eq + 1)..];
            name = option[..eq];
            return true;
        }

        var colon = option.IndexOf(':');
        if (colon > 0)
        {
            var prefix = option[..colon];
            if (IsIdentifier(prefix))
            {
                inlineValue = option[(colon + 1)..];
                name = prefix;
                return true;
            }
        }

        name = option;
        return true;
    }

    private static bool IsIdentifier(string text)
    {
        if (text.Length == 0)
            return false;
        if (!(char.IsLetter(text[0]) || text[0] == '_'))
            return false;
        foreach (var ch in text)
        {
            if (!(char.IsLetterOrDigit(ch) || ch == '_' || ch == '-'))
                return false;
        }
        return true;
    }
}
