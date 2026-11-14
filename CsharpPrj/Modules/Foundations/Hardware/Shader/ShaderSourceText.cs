using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modules.Hardware.Shader;

/// <summary>
/// 着色器声明的文本形态与生成物编解码（唯一实现）。
/// <para>声明文件 = 头部 <c>// @decl</c> 元数据 + 逐字正文；正文里的 <c>__NAME__</c> 即注入点。
/// 头部是封闭键集：未知键、缺 stage、重复 token 一律报 error（带文件内行号），禁静默忽略。</para>
/// </summary>
public static class ShaderSourceText
{
    private const string MetaPrefix = "// @decl";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>解析一份声明文件。</summary>
    /// <param name="text">文件全文。</param>
    /// <param name="origin">正文来源（声明文件的仓库相对路径，写入 <c>#line</c>）。</param>
    public static ShaderSourceStage Parse(string text, string origin)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        string? id = null;
        var constants = new List<ShaderSourceConstant>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var bodyStart = lines.Length;

        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed.StartsWith(MetaPrefix, StringComparison.Ordinal))
            {
                ParseMeta(trimmed[MetaPrefix.Length..].Trim(), i + 1);
                continue;
            }

            if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;

            bodyStart = i;
            break;
        }

        while (bodyStart < lines.Length && lines[bodyStart].Trim().Length == 0) bodyStart++;

        if (id is null) throw Error(1, "缺少头部指令 stage");

        if (bodyStart >= lines.Length)
            throw Error(1, "正文为空：声明文件只有头部，没有任何 HLSL 内容");

        var body = string.Join('\n', lines, bodyStart, lines.Length - bodyStart).TrimEnd();
        return new ShaderSourceStage(id!, origin, new[] { new ShaderSourceSection(bodyStart + 1, body) }, constants.ToArray());

        void ParseMeta(string meta, int line)
        {
            if (meta.StartsWith("const", StringComparison.Ordinal) && (meta.Length == 5 || char.IsWhiteSpace(meta[5])))
            {
                var parts = meta[5..]
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length != 3)
                    throw Error(line, "const 形态须为「const <TOKEN> <fixed1|fixed2|uint|raw> <来源符号>」");

                var token = parts[0];
                if (!IsTokenName(token)) throw Error(line, $"token 名非法 '{token}'（只允许 A-Z 0-9 _）");
                if (!seen.Add(token)) throw Error(line, $"token 重复 '{token}'");

                if (!Enum.TryParse<ShaderTokenFormat>(parts[1], ignoreCase: true, out var format)
                    || !Enum.IsDefined(format))
                {
                    throw Error(line, $"未知注入格式 '{parts[1]}'（fixed1|fixed2|uint|raw）");
                }

                constants.Add(new ShaderSourceConstant(token, format, parts[2]));
                return;
            }

            var equals = meta.IndexOf('=');
            if (equals > 0 && string.Equals(meta[..equals].Trim(), "stage", StringComparison.Ordinal))
            {
                if (id is not null) throw Error(line, "重复声明 stage");
                id = meta[(equals + 1)..].Trim();
                if (id.Length == 0) throw Error(line, "stage 不得为空");
                return;
            }

            throw Error(line, $"未知头部指令 '{meta}'（只允许 stage / const）");
        }
    }

    /// <summary>扫描正文里的注入点（去重、按首次出现排序）。</summary>
    public static IReadOnlyList<string> ScanTokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        while ((index = text.IndexOf("__", index, StringComparison.Ordinal)) >= 0)
        {
            var end = text.IndexOf("__", index + 2, StringComparison.Ordinal);
            if (end < 0) break;

            var name = text.Substring(index + 2, end - index - 2);
            if (name.Length > 0 && IsTokenName(name) && seen.Add(name)) found.Add(name);
            index = end;
        }

        return found;
    }

    /// <summary>生成物序列化（同一份声明恒定同一字节序列）。</summary>
    public static string ToJson(ShaderSourceProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return JsonSerializer.Serialize(program, JsonOptions);
    }

    /// <summary>生成物反序列化；版本不符或结构缺失 ⇒ 抛（禁按缺省继续）。</summary>
    public static ShaderSourceProgram FromJson(string json, string source)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        ShaderSourceProgram? program;
        try
        {
            program = JsonSerializer.Deserialize<ShaderSourceProgram>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{source}: 生成物结构非法（{ex.Message}）", ex);
        }

        if (program is null)
            throw new InvalidOperationException($"{source}: 生成物为空");

        if (program.Version != ShaderSourceProgram.CurrentVersion)
        {
            throw new InvalidOperationException(
                $"{source}: 生成物版本 {program.Version} 与消费方 {ShaderSourceProgram.CurrentVersion} 不符");
        }

        if (program.Stages is null || program.Stages.Length == 0)
            throw new InvalidOperationException($"{source}: 生成物没有任何阶段");

        foreach (var stage in program.Stages)
        {
            if (stage is null || string.IsNullOrWhiteSpace(stage.Id)
                || string.IsNullOrWhiteSpace(stage.Origin)
                || stage.Sections is null || stage.Sections.Length == 0
                || stage.Constants is null)
            {
                throw new InvalidOperationException($"{source}: 生成物阶段结构不完整");
            }
        }

        return program;
    }

    private static bool IsTokenName(string name)
    {
        foreach (var c in name)
        {
            if (c is not ((>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_')) return false;
        }

        return true;
    }

    private static InvalidOperationException Error(int line, string message)
        => new($"声明第 {line} 行：{message}");
}
