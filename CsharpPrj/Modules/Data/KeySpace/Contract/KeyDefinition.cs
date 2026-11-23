using System;
using System.Collections.Generic;

namespace Modules.KeySpace.Contract;

/// <summary>
/// 一条键定义：键 + 所属空间 + 唯一 Owner（文件:行或注册点名）+ 生效作用域。
/// <para>Owner 允许为空：空 Owner 是「声明缺主」的结构事实，由 R1 判出，不在构造期吞掉。</para>
/// </summary>
public sealed class KeyDefinition
{
    public KeyDefinition(KeySpaceId space, string key, string? owner = null, IReadOnlyList<string>? scopes = null)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("键不得为空白", nameof(key));
        }

        Space = space;
        Key = key.Trim();
        Owner = string.IsNullOrWhiteSpace(owner) ? string.Empty : owner.Trim();

        var copy = new List<string>();
        if (scopes != null)
        {
            foreach (var scope in scopes)
            {
                if (string.IsNullOrWhiteSpace(scope)) continue;
                copy.Add(scope.Trim());
            }
        }

        Scopes = copy.AsReadOnly();
    }

    public KeySpaceId Space { get; }

    public string Key { get; }

    public string Owner { get; }

    public IReadOnlyList<string> Scopes { get; }

    /// <summary>空间内身份（Ordinal；键已去首尾空白）。</summary>
    public string Identity => Space + "/" + Key;

    public override string ToString() => Identity;
}
