using System.Text;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// 运行备注构造器：<c>tag;key=value;key=value</c>（分号分隔、无首尾分号、保持加入顺序）。
/// <para>空值策略：<c>Add(key, null)</c> 输出 <c>key=</c>（键仍可见）；可选前缀 tag 经 <see cref="Tag"/> 或构造参数给出。</para>
/// </summary>
public sealed class NoteBuilder
{
    private readonly StringBuilder _sb = new();
    private bool _hasEntry;

    public NoteBuilder()
    {
    }

    public NoteBuilder(string? tag)
    {
        Tag(tag);
    }

    /// <summary>追加无 <c>=</c> 的前导段（如 <c>empty-entity</c>）；仅首次/显式调用时加入。</summary>
    public NoteBuilder Tag(string? tag)
    {
        if (string.IsNullOrEmpty(tag)) return this;
        AppendSeparator();
        _sb.Append(tag);
        return this;
    }

    public NoteBuilder Add(string key, string? value)
    {
        AppendSeparator();
        _sb.Append(key).Append('=').Append(value ?? string.Empty);
        return this;
    }

    public NoteBuilder Count(string key, long value) => Add(key, TextHelpers.Of(value));

    public override string ToString() => _sb.ToString();

    private void AppendSeparator()
    {
        if (_hasEntry) _sb.Append(';');
        _hasEntry = true;
    }
}
