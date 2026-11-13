using System.Text;

namespace Modules.Hardware.Shader;

/// <summary>
/// 有序着色器段集合。<b>每段一个归属者</b>，后段不覆盖前段；
/// <see cref="Emit"/> 输出确定性文本（相同输入逐字节相同），并可选注入 <c>#line</c> 来源标记。
/// </summary>
public sealed class ShaderModule
{
    private readonly List<ShaderSection> _sections = new();

    public ShaderModule(string name)
    {
        Name = name;
    }

    public string Name { get; }
    public IReadOnlyList<ShaderSection> Sections => _sections;

    public ShaderModule Add(string origin, int line, string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            _sections.Add(new ShaderSection(origin, line, text));
        return this;
    }

    /// <summary>
    /// 拼接全部段落。<paramref name="lineDirectives"/> 为 true 时每段前插入 <c>#line</c>，
    /// 编译错误的行号会指向段来源文件，而非生成文本自身。
    /// </summary>
    public string Emit(bool lineDirectives = true)
    {
        var sb = new StringBuilder();
        foreach (var section in _sections)
        {
            if (lineDirectives && section.Origin.Length > 0)
            {
                sb.Append("#line ").Append(section.Line).Append(" \"")
                  .Append(section.Origin.Replace("\\", "\\\\")).AppendLine("\"");
            }

            sb.Append(section.Text.Trim('\r', '\n')).Append('\n').Append('\n');
        }

        return sb.ToString();
    }
}
