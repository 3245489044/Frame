using System.Globalization;
using System.Text;

namespace Modules.Hardware.Shader;

/// <summary>
/// 由声明生成着色器正文：声明是数据，<see cref="Compose"/> 是纯函数（同一份声明 + 同一组值 ⇒ 逐字节相同）。
/// <para>三方集合相等是硬判据：声明常量集 == 正文引用集（<see cref="Validate"/>，构建期）
/// == 运行期供给集（<see cref="Compose"/>）。任一不等即抛，禁止「缺就跳过/多就忽略」。</para>
/// </summary>
public static class ShaderSourceComposer
{
    /// <summary>结构校验（不需要值）：返回问题清单，空 = 通过。</summary>
    public static IReadOnlyList<string> Validate(ShaderSourceStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);

        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(stage.Id)) issues.Add("stage:Id 为空");
        if (string.IsNullOrWhiteSpace(stage.Origin)) issues.Add($"{stage.Id}:Origin 为空");
        if (stage.Sections.Length == 0) issues.Add($"{stage.Id}:没有正文段");

        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var constant in stage.Constants)
        {
            if (string.IsNullOrWhiteSpace(constant.Token)) issues.Add($"{stage.Id}:常量 token 为空");
            else if (!declared.Add(constant.Token)) issues.Add($"{stage.Id}:常量 token 重复 '{constant.Token}'");

            if (!Enum.IsDefined(constant.Format)) issues.Add($"{stage.Id}:常量 '{constant.Token}' 格式非法");
            if (string.IsNullOrWhiteSpace(constant.Source)) issues.Add($"{stage.Id}:常量 '{constant.Token}' 缺来源符号");
        }

        var referenced = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var section in stage.Sections)
        {
            if (string.IsNullOrWhiteSpace(section.Text)) issues.Add($"{stage.Id}:第 {section.Line} 行起的正文段为空");

            foreach (var token in ShaderSourceText.ScanTokens(section.Text))
            {
                if (referenced.TryAdd(token, LineOf(section, token))) order.Add(token);
            }
        }

        foreach (var token in order)
        {
            if (!declared.Contains(token))
                issues.Add($"{stage.Id}:正文第 {referenced[token]} 行引用未声明 token '{token}'");
        }

        foreach (var missing in declared.Where(t => !referenced.ContainsKey(t)))
            issues.Add($"{stage.Id}:声明常量 '{missing}' 未被正文引用（集合必须相等）");

        return issues;
    }

    /// <summary>结构校验失败即抛。</summary>
    public static void EnsureValid(ShaderSourceStage stage)
    {
        var issues = Validate(stage);
        if (issues.Count == 0) return;
        throw new InvalidOperationException("shader-source-declaration:" + string.Join(";", issues));
    }

    /// <summary>按声明组合正文段（每段保留声明文件内的行号，供 <c>#line</c> 回指）。</summary>
    public static ShaderModule Compose(
        ShaderSourceStage stage, IReadOnlyDictionary<string, ShaderTokenValue> values)
    {
        EnsureValid(stage);
        ArgumentNullException.ThrowIfNull(values);

        var declared = new HashSet<string>(stage.Constants.Select(c => c.Token), StringComparer.Ordinal);
        var missing = declared.Where(t => !values.ContainsKey(t)).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException($"{stage.Id}:运行期缺少常量值 '{string.Join("','", missing)}'");

        var extra = values.Keys.Where(t => !declared.Contains(t)).ToArray();
        if (extra.Length > 0)
            throw new InvalidOperationException($"{stage.Id}:运行期供给未声明的常量 '{string.Join("','", extra)}'");

        var rendered = new Dictionary<string, string>(declared.Count, StringComparer.Ordinal);
        foreach (var constant in stage.Constants)
            rendered.Add(constant.Token, Render(constant, values[constant.Token]));

        var module = new ShaderModule(stage.Id);
        foreach (var section in stage.Sections)
            module.Add(stage.Origin, section.Line, Substitute(stage.Id, section, rendered));

        return module;
    }

    private static string Substitute(string stageId, ShaderSourceSection section, Dictionary<string, string> rendered)
    {
        var text = section.Text;
        var builder = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            var start = text.IndexOf("__", index, StringComparison.Ordinal);
            if (start < 0) break;

            var end = text.IndexOf("__", start + 2, StringComparison.Ordinal);
            if (end < 0) break;

            var token = text.Substring(start + 2, end - start - 2);
            if (!rendered.TryGetValue(token, out var value))
            {
                builder.Append(text, index, end + 2 - index);
                index = end + 2;
                continue;
            }

            builder.Append(text, index, start - index).Append(value);
            index = end + 2;
        }

        builder.Append(text, index, text.Length - index);
        return builder.ToString();
    }

    private static string Render(ShaderSourceConstant constant, ShaderTokenValue value)
    {
        if (constant.Format == ShaderTokenFormat.Raw)
        {
            if (!value.IsRaw)
                throw new InvalidOperationException($"'{constant.Token}' 声明为 raw，运行期却给了数值");
            return value.Raw!;
        }

        if (value.IsRaw)
            throw new InvalidOperationException($"'{constant.Token}' 声明为数值格式，运行期却给了文本");
        if (!double.IsFinite(value.Number))
            throw new InvalidOperationException($"'{constant.Token}' 的值不是有限数");

        return constant.Format switch
        {
            ShaderTokenFormat.Fixed1 => value.Number.ToString("0.0", CultureInfo.InvariantCulture),
            ShaderTokenFormat.Fixed2 => value.Number.ToString("0.00", CultureInfo.InvariantCulture),
            ShaderTokenFormat.UInt => ((uint)Math.Round(value.Number, MidpointRounding.AwayFromZero))
                .ToString(CultureInfo.InvariantCulture) + "u",
            _ => throw new InvalidOperationException($"'{constant.Token}' 的注入格式未知：{constant.Format}"),
        };
    }

    private static int LineOf(ShaderSourceSection section, string token)
    {
        var marker = "__" + token + "__";
        var index = section.Text.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0) return section.Line;

        var line = section.Line;
        for (var i = 0; i < index; i++)
            if (section.Text[i] == '\n') line++;
        return line;
    }
}
