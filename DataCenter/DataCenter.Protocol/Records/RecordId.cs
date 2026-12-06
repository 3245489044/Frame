using System;

namespace DataCenter.Protocol.Records;

/// <summary>
/// 记录唯一身份：域 + 真键。显示键只用于展示，不参与身份与写入。
/// 字符串形式沿用 RowSelection 的 U+001F 分隔约定，便于与现有 UI 选择集兼容。
/// </summary>
public readonly record struct RecordId
{
    public const char DomainSeparator = '\u001f';

    public string Domain { get; }
    public string Key { get; }

    public RecordId(string domain, string key)
    {
        Domain = domain?.Trim() ?? string.Empty;
        Key = key?.Trim() ?? string.Empty;
        if (Domain.Length == 0) throw new ArgumentException("Record domain is required.", nameof(domain));
        if (Key.Length == 0) throw new ArgumentException("Record key is required.", nameof(key));
    }

    public override string ToString() => Domain + DomainSeparator + Key;

    public static RecordId Parse(string? encoded, string fallbackDomain)
    {
        var text = encoded?.Trim() ?? string.Empty;
        if (text.Length == 0) throw new ArgumentException("Record identity is empty.", nameof(encoded));

        var separator = text.IndexOf(DomainSeparator);
        return separator < 0
            ? new RecordId(fallbackDomain, text)
            : new RecordId(text[..separator], text[(separator + 1)..]);
    }
}
