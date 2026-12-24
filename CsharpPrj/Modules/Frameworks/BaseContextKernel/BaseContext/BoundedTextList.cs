namespace Modules.Frameworks.BaseContextKernel;

/// <summary>有界唯一文本列表：Trim 后按 Ordinal 去重，同时约束单条长度与总条数。</summary>
public static class BoundedTextList
{
    public static bool AddUnique(List<string> list, string? value, int limit = 50, int maxLength = 500)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value!.Trim();
        if (text.Length > maxLength) text = text[..maxLength];
        if (list.Contains(text, StringComparer.Ordinal) || list.Count >= limit) return false;
        list.Add(text);
        return true;
    }
}
