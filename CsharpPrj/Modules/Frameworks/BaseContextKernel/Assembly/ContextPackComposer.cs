using System.Text;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>
/// 上下文包文本组合器：按顺序渲染单行/标题条目段/标记块，并在总字符预算内做确定性末尾截断。
/// 只负责文本拼装与截断，不解释条目语义；内容与顺序由调用方提供。
/// </summary>
public sealed class ContextPackComposer
{
    private readonly StringBuilder _builder = new();

    public int Length => _builder.Length;

    public ContextPackComposer AppendLine(string? line = null)
    {
        _builder.AppendLine(line ?? string.Empty);
        return this;
    }

    /// <summary>仅当条目序列非空时输出标题与逐条前缀行；limit 为最大输出条目数。</summary>
    public ContextPackComposer AppendSection(
        string header, IEnumerable<string>? items, int limit = int.MaxValue, string prefix = "- ")
    {
        ArgumentNullException.ThrowIfNull(header);
        if (items is null || limit <= 0) return this;
        var written = 0;
        foreach (var item in items)
        {
            if (written >= limit) break;
            if (written == 0) _builder.AppendLine(header);
            _builder.AppendLine((prefix ?? string.Empty) + (item ?? string.Empty));
            written++;
        }
        return this;
    }

    /// <summary>仅当块正文非空白时输出标题、开始标记、正文与结束标记。</summary>
    public ContextPackComposer AppendBlock(string header, string? body, string beginMarker, string endMarker)
    {
        if (string.IsNullOrWhiteSpace(body)) return this;
        _builder.AppendLine(header);
        _builder.AppendLine(beginMarker);
        _builder.AppendLine(body);
        _builder.AppendLine(endMarker);
        return this;
    }

    public string Build(int maxChars)
    {
        var text = _builder.ToString();
        if (text.Length > maxChars) return text[..maxChars];
        return text;
    }
}
